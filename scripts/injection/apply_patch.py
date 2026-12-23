#!/usr/bin/env python3
"""Apply or remove the Watchwise direct index.html patch on a Jellyfin container.

Ticket #4 (tracer bullet) / issue #4: the Watchwise widget JavaScript is
delivered by the plugin itself (embedded resource, served at
/Watchwise/widget.js) and loaded by patching jellyfin-web's index.html
inside the container — the most self-contained injection path, with no
community-plugin dependency (see /tmp/opencode/watchwise-research/
injection-helpers.md: JSI and File Transformation are fallback-chain
options for later tickets; this direct patch is ticket #9's floor).

Since issue #9 the plugin also manages this patch itself at startup: when
the delivery chain lands on the direct-patch floor it inserts the canonical
block, and when a community plugin (File Transformation / JavaScript
Injector) delivers it removes a leftover patch so the widget script loads
exactly once. The plugin reports which path is active at
GET /Watchwise/DeliveryStatus (admin-only). This script stays useful for
fresh containers (patch before/while the plugin loads) and for manual
unapply; by default it asks DeliveryStatus first and skips patching when a
community path is active (use --force to patch regardless).

The patch is idempotent (marker comments). Run it after `docker compose up`
or `docker restart` — see scripts/validation-instance/README.md. The
container filesystem survives `docker restart`, but a container recreation
(compose down/up, image update) resets /jellyfin/jellyfin-web to the
image's pristine copy, so the patch must be re-applied.

Usage:
    python3 scripts/injection/apply_patch.py
    python3 scripts/injection/apply_patch.py --unapply
    python3 scripts/injection/apply_patch.py --container jellyfin-validation \
        --index-path /jellyfin/jellyfin-web/index.html --no-verify
    python3 scripts/injection/apply_patch.py --force

Requires docker access for the calling user (docker group, or run the whole
session under `newgrp docker` as on the validation host).
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import time
import urllib.error
import urllib.request

BEGIN_MARKER = "<!-- BEGIN Watchwise injection -->"
END_MARKER = "<!-- END Watchwise injection -->"
WIDGET_SCRIPT_TAG = '<script src="/Watchwise/widget.js"></script>'
CLOSE_BODY = "</body>"

# Jellyfin client header required by the authentication endpoints; the same
# pattern scripts/validation-instance/README.md and /tmp/opencode/jf.sh use.
CLIENT_HEADER = (
    'MediaBrowser Client="watchwise-apply-patch", Device="watchwise-apply-patch", '
    'DeviceId="watchwise-apply-patch", Version="1.0.0"'
)


def run_docker(args: list[str], stdin: bytes | None = None) -> subprocess.CompletedProcess[bytes]:
    """Run a docker command, raising with stderr on failure."""
    proc = subprocess.run(
        ["docker", *args],
        input=stdin,
        capture_output=True,
    )
    if proc.returncode != 0:
        stderr = proc.stderr.decode(errors="replace").strip()
        raise RuntimeError(f"docker {' '.join(args)} failed ({proc.returncode}): {stderr}")
    return proc


def container_running(container: str) -> bool:
    proc = run_docker(["inspect", "-f", "{{.State.Running}}", container])
    return proc.stdout.decode().strip() == "true"


def read_index(container: str, index_path: str) -> str:
    proc = run_docker(["exec", container, "cat", index_path])
    return proc.stdout.decode()


def write_index(container: str, index_path: str, content: str) -> None:
    # The container runs as root and the web root is writable; write through
    # the container so host-side ownership/permissions never matter.
    run_docker(["exec", "-i", container, "sh", "-c", f"cat > {index_path}"], stdin=content.encode())


def patch_content(content: str) -> tuple[str, bool]:
    """Insert the widget script tag before </body>. Returns (content, changed)."""
    if BEGIN_MARKER in content:
        return content, False
    if CLOSE_BODY not in content:
        raise RuntimeError(f"index.html has no {CLOSE_BODY!r}; cannot place the widget script tag")
    block = f"\n{BEGIN_MARKER}\n{WIDGET_SCRIPT_TAG}\n{END_MARKER}\n"
    return content.replace(CLOSE_BODY, block + CLOSE_BODY, 1), True


def unpatch_content(content: str) -> tuple[str, bool]:
    """Remove the widget injection block (or a bare widget tag line).

    Returns (content, changed). Mirrors the plugin's startup removal so
    manual unapply and the plugin agree on what 'removed' means.
    """
    block = f"\n{BEGIN_MARKER}\n{WIDGET_SCRIPT_TAG}\n{END_MARKER}\n"
    if block in content:
        return content.replace(block, "", 1), True
    if WIDGET_SCRIPT_TAG in content:
        # A bare tag without markers (hand-edited): drop its whole line.
        lines = content.split("\n")
        cleaned = [line for line in lines if WIDGET_SCRIPT_TAG not in line]
        return "\n".join(cleaned), True
    return content, False


def authenticate(base_url: str, username: str, password: str) -> str | None:
    """POST /Users/AuthenticateByName; return the AccessToken or None."""
    request = urllib.request.Request(
        base_url + "/Users/AuthenticateByName",
        data=json.dumps({"Username": username, "Pw": password}).encode(),
        headers={"Content-Type": "application/json", "Authorization": CLIENT_HEADER},
        method="POST",
    )
    try:
        with urllib.request.urlopen(request, timeout=5) as response:
            return json.loads(response.read().decode())["AccessToken"]
    except (urllib.error.URLError, OSError, KeyError, ValueError):
        return None


def delivery_status(base_url: str, token: str) -> dict | None:
    """GET /Watchwise/DeliveryStatus (admin-only).

    Returns the parsed status dict, or None when the endpoint answers
    401/503 or is unreachable — callers treat None as 'undetermined' and
    proceed with patching (preserves fresh-container behavior).
    """
    request = urllib.request.Request(
        base_url + "/Watchwise/DeliveryStatus",
        headers={"Authorization": f"{CLIENT_HEADER}, Token=\"{token}\""},
    )
    try:
        with urllib.request.urlopen(request, timeout=5) as response:
            return json.loads(response.read().decode())
    except urllib.error.HTTPError as error:
        print(
            f"warning: DeliveryStatus answered HTTP {error.code}"
            + (" (not an administrator? pass --username/--password)" if error.code in (401, 403) else "")
            + "; patching anyway (use --force to skip this check)",
            file=sys.stderr,
        )
    except (urllib.error.URLError, OSError, ValueError):
        print("warning: could not reach DeliveryStatus (server still starting?); patching anyway", file=sys.stderr)
    return None


def widget_js_reachable(base_url: str, attempts: int = 5, delay_seconds: float = 2.0) -> bool:
    """True when /Watchwise/widget.js is served (the community paths load it)."""
    for attempt in range(attempts):
        try:
            with urllib.request.urlopen(base_url + "/Watchwise/widget.js", timeout=5) as response:
                return response.status == 200
        except (urllib.error.URLError, OSError):
            if attempt == attempts - 1:
                return False
            time.sleep(delay_seconds)
    return False


def served_index_has_marker(base_url: str, attempts: int = 10, delay_seconds: float = 2.0) -> bool:
    """True when the server currently serves an index.html carrying the marker."""
    for attempt in range(attempts):
        try:
            with urllib.request.urlopen(base_url + "/", timeout=5) as response:
                body = response.read().decode(errors="replace")
            return BEGIN_MARKER in body
        except (urllib.error.URLError, OSError):
            if attempt == attempts - 1:
                raise
            time.sleep(delay_seconds)
    return False


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--container", default="jellyfin-validation", help="container name (default: jellyfin-validation)")
    parser.add_argument("--index-path", default="/jellyfin/jellyfin-web/index.html", help="index.html path inside the container")
    parser.add_argument("--base-url", default="http://localhost:8096", help="server URL used for verification (ignored with --no-verify)")
    parser.add_argument("--no-verify", action="store_true", help="skip the post-change verification step")
    parser.add_argument("--unapply", action="store_true", help="remove the patch instead of applying it")
    parser.add_argument("--force", action="store_true", help="skip the DeliveryStatus check and patch/unapply regardless")
    parser.add_argument("--username", default="admin", help="admin username for the DeliveryStatus check (default: admin)")
    parser.add_argument(
        "--password",
        default=os.environ.get("JELLYFIN_ADMIN_PASSWORD", "validation-admin-pw"),
        help="admin password for the DeliveryStatus check (default: $JELLYFIN_ADMIN_PASSWORD or the throwaway validation password)",
    )
    args = parser.parse_args()

    if not container_running(args.container):
        print(f"error: container {args.container!r} is not running; start it first "
              "(scripts/validation-instance/start_and_patch.sh does compose up + patch).", file=sys.stderr)
        return 1

    content = read_index(args.container, args.index_path)

    if args.unapply:
        cleaned, changed = unpatch_content(content)
        if changed:
            write_index(args.container, args.index_path, cleaned)
            print(f"unapplied {args.index_path} in {args.container}: widget injection block removed")
        else:
            print(f"{args.index_path} in {args.container} carries no Watchwise injection block; nothing to do")
        if args.no_verify:
            return 0
        disk_content = read_index(args.container, args.index_path)
        if BEGIN_MARKER in disk_content or WIDGET_SCRIPT_TAG in disk_content:
            print(f"warning: {args.index_path} still carries a Watchwise marker after unapply", file=sys.stderr)
            return 1
        print(f"verified: {args.index_path} on disk is clean")
        return 0

    # Apply path: ask the plugin which delivery path is active first, unless
    # forced. A community path (File Transformation / JavaScript Injector)
    # means the direct patch must NOT be applied — the widget loads through
    # the community plugin instead, and a leftover floor patch would make the
    # script load twice.
    if not args.force:
        token = authenticate(args.base_url, args.username, args.password)
        if token is None:
            print("warning: could not authenticate for DeliveryStatus; patching anyway "
                  "(pass --username/--password or --force)", file=sys.stderr)
        else:
            status = delivery_status(args.base_url, token)
            if status is not None:
                # The endpoint serializes PascalCase (Jellyfin default); accept
                # either casing so the check works across serializer policies.
                path = status.get("path") or status.get("Path")
                if path is not None and path != "DirectPatch":
                    print(f"community delivery path active: {path} — skipping the direct patch")
                    print(f"reason: {status.get('reason') or status.get('Reason')}")
                    if BEGIN_MARKER in content or WIDGET_SCRIPT_TAG in content:
                        cleaned, changed = unpatch_content(content)
                        if changed:
                            write_index(args.container, args.index_path, cleaned)
                            print("removed a leftover direct patch from disk so the widget loads exactly once")
                    if not args.no_verify and widget_js_reachable(args.base_url):
                        print(f"verified: {args.base_url}/Watchwise/widget.js is served")
                        return 0
                    if not args.no_verify:
                        print(f"warning: {args.base_url}/Watchwise/widget.js is not reachable yet — the server may be starting", file=sys.stderr)
                        return 1
                    return 0

    patched, changed = patch_content(content)
    if changed:
        write_index(args.container, args.index_path, patched)
        print(f"patched {args.index_path} in {args.container}: widget script tag inserted before </body>")
    else:
        print(f"{args.index_path} in {args.container} already carries the Watchwise marker; nothing to do")

    if args.no_verify:
        return 0

    try:
        if served_index_has_marker(args.base_url):
            print(f"verified: {args.base_url}/ serves the patched index.html")
            return 0
        print(f"warning: {args.base_url}/ does not serve the marker yet — the server may be "
              "caching index.html or still starting; restart it or re-check.", file=sys.stderr)
        return 1
    except (urllib.error.URLError, OSError) as error:
        print(f"warning: could not reach {args.base_url}/ for verification: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())