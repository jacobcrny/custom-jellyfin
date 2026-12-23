#!/usr/bin/env python3
"""Re-apply the Watchwise direct index.html patch to a Jellyfin container.

Ticket #4 (tracer bullet) / issue #4: the Watchwise widget JavaScript is
delivered by the plugin itself (embedded resource, served at
/Watchwise/widget.js) and loaded by patching jellyfin-web's index.html
inside the container — the most self-contained injection path, with no
community-plugin dependency (see /tmp/opencode/watchwise-research/
injection-helpers.md: JSI and File Transformation are fallback-chain
options for later tickets; this direct patch is ticket #9's floor).

The patch is idempotent (marker comments) and is the "re-applied on start"
step: run it after `docker compose up` or `docker restart` — see
scripts/validation-instance/README.md. The container filesystem survives
`docker restart`, but a container recreation (compose down/up, image
update) resets /jellyfin/jellyfin-web to the image's pristine copy, so the
patch must be re-applied.

Usage:
    python3 scripts/injection/apply_patch.py
    python3 scripts/injection/apply_patch.py --container jellyfin-validation \
        --index-path /jellyfin/jellyfin-web/index.html --no-verify

Requires docker access for the calling user (docker group, or run the whole
session under `newgrp docker` as on the validation host).
"""

from __future__ import annotations

import argparse
import subprocess
import sys
import time
import urllib.error
import urllib.request

BEGIN_MARKER = "<!-- BEGIN Watchwise injection -->"
END_MARKER = "<!-- END Watchwise injection -->"
WIDGET_SCRIPT_TAG = '<script src="/Watchwise/widget.js"></script>'
CLOSE_BODY = "</body>"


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
    parser.add_argument("--base-url", default="http://localhost:8096", help="server URL used for the post-patch verification (ignored with --no-verify)")
    parser.add_argument("--no-verify", action="store_true", help="skip the served-HTML verification step")
    args = parser.parse_args()

    if not container_running(args.container):
        print(f"error: container {args.container!r} is not running; start it first "
              "(scripts/validation-instance/start_and_patch.sh does compose up + patch).", file=sys.stderr)
        return 1

    content = read_index(args.container, args.index_path)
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
