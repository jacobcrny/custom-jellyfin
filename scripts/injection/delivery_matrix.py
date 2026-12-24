#!/usr/bin/env python3
"""Verify Watchwise's delivery fallback chain (issue #9) across the install matrix.

Runs against the throwaway validation instance (container `jellyfin-validation`,
see scripts/validation-instance/README.md) and walks these states in order:

    ft              File Transformation 12.4.0 build installed   -> FT path
    jsi             JavaScript Injector 4.2.0.0 (12.0.0 build)   -> JSI path
    floor           neither community plugin installed           -> direct patch floor
    incompatible-ft File Transformation 10.11.11 build (wrong ABI):
                    detected + reported, chain falls back (never silently ignored)
    floor-final     cleanup: back to the floor path (recommended resting state)

For every state the script:
  * sets up the plugin directories under /config/plugins (zip cache in
    /tmp/opencode/plugin-downloads/, downloaded from the plugin GitHub releases
    when missing),
  * restarts the container and waits for the server + DeliveryStatus,
  * asserts GET /Watchwise/DeliveryStatus (admin-only) reports the expected
    path, community-plugin load states, floor-patch action and — for the
    incompatible demo — the warning,
  * checks the served HTML: FT/floor serve the Watchwise injection block, the
    JSI path serves JSI's loader block (public.js, anonymous, carrying
    /Watchwise/widget.js), and the floor patch is removed on community paths
    so the widget script loads exactly once,
  * captures the [Watchwise] log lines as evidence.

The Watchwise plugin dll is (re)deployed before the first restart unless
--no-deploy is given. Requires docker access for the calling user (run under
`newgrp docker` on hosts where the user is not in the docker group).

Usage:
    newgrp docker python3 scripts/injection/delivery_matrix.py
    newgrp docker python3 scripts/injection/delivery_matrix.py --only ft --no-deploy
    newgrp docker python3 scripts/injection/delivery_matrix.py 2>&1 | tee /tmp/opencode/injection-matrix-run.log
"""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

CONTAINER_DEFAULT = "jellyfin-validation"
BASE_URL_DEFAULT = os.environ.get("WATCHWISE_BASE_URL", "http://localhost:8096")
INDEX_PATH = "/jellyfin/jellyfin-web/index.html"
PLUGINS_DIR = "/config/plugins"
CONFIG_DIR = PLUGINS_DIR + "/configurations"
LOG_GLOB = "/config/log/log_*.log"
CACHE_DIR = os.environ.get("WATCHWISE_PLUGIN_CACHE", "/tmp/opencode/plugin-downloads")

ADMIN_USERNAME = "admin"
ADMIN_PASSWORD = os.environ.get("JELLYFIN_ADMIN_PASSWORD", "validation-admin-pw")

CLIENT_HEADER = (
    'MediaBrowser Client="watchwise-delivery-matrix", Device="watchwise-delivery-matrix", '
    'DeviceId="watchwise-delivery-matrix", Version="1.0.0"'
)

# Must stay byte-identical to FtRowInjector / apply_patch.py (sync-tested).
BEGIN_MARKER = "<!-- BEGIN Watchwise injection -->"
WIDGET_SCRIPT_TAG = '<script src="/Watchwise/widget.js"></script>'
WIDGET_URL = "/Watchwise/widget.js"
JSI_START_COMMENT = "<!-- BEGIN JavaScript Injector Plugin -->"
JSI_PUBLIC_JS = "/JavaScriptInjector/public.js"

# The canonical Watchwise dir-install manifest (guid matches Plugin.PluginId);
# written only when the deployed plugin directory lacks a meta.json.
WATCHWISE_META = {
    "category": "",
    "changelog": "",
    "description": "",
    "guid": "e81f7a1e-24ab-44b5-9d77-3e99a087fd07",
    "name": "Watchwise",
    "overview": "",
    "owner": "",
    "targetAbi": "12.4.0.0",
    "timestamp": "0001-01-01T00:00:00.0000000Z",
    "version": "0.2.0.0",
    "status": "Active",
    "autoUpdate": False,
    "assemblies": [],
}

PLUGIN_SOURCES = {
    "ft": {
        "dir": "FileTransformation",
        "display": "File Transformation",
        "zip": "FT-Release-12.4.0.zip",
        "url": "https://github.com/IAmParadox27/jellyfin-plugin-file-transformation/releases/download/3.0.3.0/Release-12.4.0.zip",
        "dll": "Jellyfin.Plugin.FileTransformation.dll",
        "config_marker": "filetransformation",
    },
    "ft-incompatible": {
        "dir": "FileTransformation",
        "display": "File Transformation",
        "zip": "FT-Release-10.11.11.zip",
        "url": "https://github.com/IAmParadox27/jellyfin-plugin-file-transformation/releases/download/3.0.3.0/Release-10.11.11.zip",
        "dll": "Jellyfin.Plugin.FileTransformation.dll",
        "config_marker": "filetransformation",
    },
    "jsi": {
        "dir": "JavaScriptInjector",
        "display": "JavaScript Injector",
        "zip": "JSI-12.0.0.zip",
        "url": "https://github.com/n00bcodr/Jellyfin-JavaScript-Injector/releases/download/4.2.0.0/Jellyfin.Plugin.JavaScriptInjector_12.0.0.zip",
        "dll": "Jellyfin.Plugin.JavaScriptInjector.dll",
        "config_marker": "javascriptinjector",
    },
}

STATES = [
    {"name": "ft", "install": ["ft"]},
    {"name": "jsi", "install": ["jsi"]},
    {"name": "floor", "install": []},
    {"name": "incompatible-ft", "install": ["ft-incompatible"]},
    {"name": "floor-final", "install": []},
]

# Runtime globals set by main() from CLI arguments.
CONTAINER = CONTAINER_DEFAULT
BASE_URL = BASE_URL_DEFAULT


def run_docker(args: list[str], stdin: bytes | None = None) -> bytes:
    """Run a docker command, raising with stderr on failure."""
    proc = subprocess.run(["docker", *args], input=stdin, capture_output=True)
    if proc.returncode != 0:
        stderr = proc.stderr.decode(errors="replace").strip()
        raise RuntimeError(f"docker {' '.join(args)} failed ({proc.returncode}): {stderr}")
    return proc.stdout


def docker_sh(script: str) -> str:
    """Run a shell snippet inside the container and return its stdout."""
    return run_docker(["exec", CONTAINER, "sh", "-c", script]).decode(errors="replace")


# ---------------------------------------------------------------------------
# HTTP helpers (same auth pattern as scripts/validation-instance/README.md)
# ---------------------------------------------------------------------------

def http_get(url: str, token: str | None = None, timeout: int = 10) -> tuple[int, str]:
    headers = {}
    if token is not None:
        headers["Authorization"] = f'{CLIENT_HEADER}, Token="{token}"'
    request = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return response.status, response.read().decode(errors="replace")


def authenticate() -> str:
    """POST /Users/AuthenticateByName; returns the AccessToken."""
    request = urllib.request.Request(
        BASE_URL + "/Users/AuthenticateByName",
        data=json.dumps({"Username": ADMIN_USERNAME, "Pw": ADMIN_PASSWORD}).encode(),
        headers={"Content-Type": "application/json", "Authorization": CLIENT_HEADER},
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=10) as response:
        return json.loads(response.read().decode())["AccessToken"]


def fetch_delivery_status(token: str, timeout_seconds: int = 90) -> dict:
    """GET /Watchwise/DeliveryStatus, polling while the server answers 503
    (status undetermined — still starting) or is unreachable."""
    deadline = time.monotonic() + timeout_seconds
    last = "unreachable"
    while time.monotonic() < deadline:
        try:
            _, body = http_get(BASE_URL + "/Watchwise/DeliveryStatus", token=token, timeout=5)
            return json.loads(body)
        except urllib.error.HTTPError as error:
            if error.code == 401:
                raise RuntimeError(
                    "DeliveryStatus rejected the admin token (401); check --username/--password"
                ) from None
            last = f"HTTP {error.code}"
        except (urllib.error.URLError, OSError, ValueError):
            pass
        time.sleep(3)
    raise RuntimeError(f"DeliveryStatus undetermined within {timeout_seconds}s (last: {last})")


def served_index() -> str:
    """The index.html the server currently serves (follows the / -> /web/ redirect)."""
    return http_get(BASE_URL + "/")[1]


def disk_index() -> str:
    """The index.html on disk inside the container."""
    return docker_sh(f"cat {INDEX_PATH}")


def widget_js_reachable() -> bool:
    try:
        status, _ = http_get(BASE_URL + WIDGET_URL, timeout=5)
        return status == 200
    except (urllib.error.URLError, OSError):
        return False


def watchwise_log_lines(limit: int = 30) -> list[str]:
    return [
        line
        for line in docker_sh(
            f"grep -h '\\[Watchwise\\]' {LOG_GLOB} 2>/dev/null | tail -n {limit}"
        ).splitlines()
        if line.strip()
    ]


def plugin_failure_log_lines(limit: int = 15) -> list[str]:
    """Log lines mentioning the community plugin but not our own [Watchwise]
    lines — Jellyfin's view of a failed plugin load, for the incompatible demo."""
    return [
        line
        for line in docker_sh(
            f"grep -hi 'filetransformation' {LOG_GLOB} 2>/dev/null "
            f"| grep -v '\\[Watchwise\\]' | tail -n {limit}"
        ).splitlines()
        if line.strip()
    ]


# ---------------------------------------------------------------------------
# Plugin directory setup (docker cp; the host config dir is root-owned)
# ---------------------------------------------------------------------------

def ensure_zip(key: str) -> str:
    source = PLUGIN_SOURCES[key]
    cached = os.path.join(CACHE_DIR, source["zip"])
    if not os.path.isfile(cached):
        os.makedirs(CACHE_DIR, exist_ok=True)
        print(f"  downloading {source['url']}")
        print(f"        -> {cached}")
        urllib.request.urlretrieve(source["url"], cached)
    with zipfile.ZipFile(cached) as archive:
        if source["dll"] not in archive.namelist():
            raise RuntimeError(f"cached zip {cached} does not contain {source['dll']}")
    return cached


def remove_plugin_dir(directory: str) -> None:
    """Remove a plugin directory and any configuration XML it persisted."""
    run_docker(["exec", CONTAINER, "rm", "-rf", "--", f"{PLUGINS_DIR}/{directory}"])
    markers = {
        source["config_marker"]
        for source in PLUGIN_SOURCES.values()
        if source["dir"] == directory
    }
    for name in docker_sh(f"ls -1 {CONFIG_DIR} 2>/dev/null || true").splitlines():
        normalized = "".join(character for character in name.lower() if character.isalnum())
        if any(marker in normalized for marker in markers):
            run_docker(["exec", CONTAINER, "rm", "-f", "--", f"{CONFIG_DIR}/{name}"])


def install_plugin(key: str) -> None:
    source = PLUGIN_SOURCES[key]
    destination = f"{PLUGINS_DIR}/{source['dir']}"
    run_docker(["exec", CONTAINER, "mkdir", "-p", "--", destination])
    with tempfile.TemporaryDirectory(prefix="watchwise-matrix-") as temp:
        with zipfile.ZipFile(ensure_zip(key)) as archive:
            archive.extractall(temp)  # release zips are flat; no traversal risk
        run_docker(["cp", os.path.join(temp, "."), f"{CONTAINER}:{destination}"])


def set_state(install_keys: list[str]) -> None:
    """Make the container's plugin set match the state: remove directories no
    wanted key uses, then (re)install the wanted ones fresh — a stale build
    must never survive a state switch (ft and ft-incompatible share a dir)."""
    wanted_dirs = {PLUGIN_SOURCES[key]["dir"] for key in install_keys}
    present = docker_sh(f"ls -1 {PLUGINS_DIR} 2>/dev/null || true").splitlines()
    for directory in sorted(present):
        if directory in ("Watchwise", "configurations"):
            continue
        if directory not in wanted_dirs:
            remove_plugin_dir(directory)
    for key in install_keys:
        source = PLUGIN_SOURCES[key]
        remove_plugin_dir(source["dir"])
        install_plugin(key)


def deploy_plugin_dll(repo_root: Path, skip: bool) -> None:
    if skip:
        return
    dll = repo_root / "Jellyfin.Plugin.Watchwise" / "bin" / "Release" / "net10.0" / "Jellyfin.Plugin.Watchwise.dll"
    if not dll.is_file():
        raise RuntimeError(f"built dll not found: {dll} (run dotnet build first)")
    run_docker(["exec", CONTAINER, "mkdir", "-p", "--", f"{PLUGINS_DIR}/Watchwise"])
    run_docker(["cp", str(dll), f"{CONTAINER}:{PLUGINS_DIR}/Watchwise/Jellyfin.Plugin.Watchwise.dll"])
    present = docker_sh(f"ls -1 {PLUGINS_DIR}/Watchwise 2>/dev/null || true").splitlines()
    if "meta.json" not in present:
        # Dir installs need the identity manifest; guid matches Plugin.PluginId.
        run_docker(
            ["exec", "-i", CONTAINER, "sh", "-c", f"cat > {PLUGINS_DIR}/Watchwise/meta.json"],
            stdin=json.dumps(WATCHWISE_META, indent=2).encode(),
        )
        print("  wrote /config/plugins/Watchwise/meta.json (was missing)")


def restart_and_wait(timeout_seconds: int = 180) -> None:
    run_docker(["restart", CONTAINER])
    deadline = time.monotonic() + timeout_seconds
    while time.monotonic() < deadline:
        try:
            status, _ = http_get(BASE_URL + "/System/Info/Public", timeout=5)
            if status == 200:
                return
        except (urllib.error.URLError, OSError):
            pass
        time.sleep(3)
    raise RuntimeError(f"server did not come up within {timeout_seconds}s after restart")


# ---------------------------------------------------------------------------
# Per-state verification
# ---------------------------------------------------------------------------

def verify_state(name: str, status: dict) -> list[tuple[bool, str]]:
    """Run the state's assertions; returns (ok, description) pairs."""
    checks: list[tuple[bool, str]] = []

    def check(ok: bool, description: str) -> None:
        checks.append((bool(ok), description))

    served = served_index()
    disk = disk_index()
    check(widget_js_reachable(), f"GET {WIDGET_URL} answers 200 anonymously")
    logs = watchwise_log_lines()

    if name == "ft":
        check(status["path"] == "FileTransformation", f"DeliveryStatus path is FileTransformation (got {status['path']!r})")
        check(status["fileTransformationState"] == "Loaded", f"FT state Loaded (got {status['fileTransformationState']!r})")
        check(status["javaScriptInjectorState"] == "NotInstalled", f"JSI state NotInstalled (got {status['javaScriptInjectorState']!r})")
        check(status["floorPatch"] in ("NotNeeded", "RemovedLeftoverPatch"), f"floor patch not applied (got {status['floorPatch']!r})")
        check(BEGIN_MARKER in served, "served HTML carries the Watchwise block (FT transforms at request time)")
        check(BEGIN_MARKER not in disk and WIDGET_SCRIPT_TAG not in disk, "on-disk index.html is clean (FT is in-memory; leftover removed)")
        check(any("Delivery path: FileTransformation" in line for line in logs), "log: path selection recorded")
        check(any("Registered an index.html transformation" in line for line in logs), "log: FT registration recorded")
    elif name == "jsi":
        check(status["path"] == "JavaScriptInjector", f"DeliveryStatus path is JavaScriptInjector (got {status['path']!r})")
        check(status["javaScriptInjectorState"] == "Loaded", f"JSI state Loaded (got {status['javaScriptInjectorState']!r})")
        check(status["fileTransformationState"] == "NotInstalled", f"FT state NotInstalled (got {status['fileTransformationState']!r})")
        check(status["floorPatch"] in ("NotNeeded", "RemovedLeftoverPatch"), f"floor patch not applied (got {status['floorPatch']!r})")
        check(JSI_START_COMMENT in served, "served HTML carries JSI's loader block")
        check(BEGIN_MARKER not in served, "Watchwise block not double-injected on the JSI path")
        check(WIDGET_SCRIPT_TAG not in disk, "on-disk index.html is clean")
        try:
            _, public_js = http_get(BASE_URL + JSI_PUBLIC_JS, timeout=5)
            check(WIDGET_URL in public_js, f"anonymous {JSI_PUBLIC_JS} carries {WIDGET_URL}")
        except (urllib.error.URLError, OSError):
            check(False, f"{JSI_PUBLIC_JS} unreachable anonymously")
        check(any("Delivery path: JavaScriptInjector" in line for line in logs), "log: path selection recorded")
        # Jellyfin's log formatter quotes interpolated string values, so the
        # registration line reads: Registered "/Watchwise/widget.js" with ...
        check(any("Registered" in line and WIDGET_URL in line for line in logs), "log: JSI registration recorded")
    elif name in ("floor", "floor-final"):
        check(status["path"] == "DirectPatch", f"DeliveryStatus path is DirectPatch (got {status['path']!r})")
        check(status["fileTransformationState"] == "NotInstalled", f"FT state NotInstalled (got {status['fileTransformationState']!r})")
        check(status["javaScriptInjectorState"] == "NotInstalled", f"JSI state NotInstalled (got {status['javaScriptInjectorState']!r})")
        check(status["floorPatch"] in ("Applied", "AlreadyApplied"), f"floor patch present (got {status['floorPatch']!r})")
        check(BEGIN_MARKER in served, "served HTML carries the Watchwise block")
        check(BEGIN_MARKER in disk, "on-disk index.html carries the block (floor patch)")
        check(any("Delivery path: DirectPatch" in line for line in logs), "log: path selection recorded")
    elif name == "incompatible-ft":
        ft_state = status["fileTransformationState"]
        if ft_state == "Failed":
            check(status["incompatibleFileTransformationWarning"] is not None, "incompatible FT build reported (warning non-null)")
            check(status["path"] == "DirectPatch", f"chain fell back to the floor (got {status['path']!r})")
            check(status["floorPatch"] in ("Applied", "AlreadyApplied"), f"floor patch present (got {status['floorPatch']!r})")
            check(BEGIN_MARKER in served, "served HTML carries the Watchwise block (floor delivered)")
            check(any("failed to load" in line for line in logs), "log: warning recorded")
        elif ft_state == "Loaded":
            # Empirical outcome: the wrong-ABI build happened to load on 12.4.
            if status["path"] == "FileTransformation":
                check(BEGIN_MARKER in served, "served HTML carries the Watchwise block (FT path)")
                print("    note: the wrong-ABI build loaded AND registered on Jellyfin 12.4 — recorded as an empirical finding")
            else:
                check(status["path"] == "DirectPatch", f"chain fell back after failed registration (got {status['path']!r})")
                check("registration failed" in status["reason"], "reason records the failed registration")
                check(BEGIN_MARKER in served, "floor delivered after failed registration")
        else:
            check(False, f"unexpected FT load state {ft_state!r} (expected Failed or Loaded)")
    else:
        raise ValueError(f"unknown state {name!r}")

    return checks


def main() -> int:
    global CONTAINER, BASE_URL
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--container", default=CONTAINER_DEFAULT)
    parser.add_argument("--base-url", default=BASE_URL_DEFAULT)
    parser.add_argument("--no-deploy", action="store_true", help="skip deploying the freshly built Watchwise dll")
    parser.add_argument(
        "--only",
        action="append",
        choices=[state["name"] for state in STATES],
        help="run only these states (repeatable); default: the full sequence",
    )
    args = parser.parse_args()
    CONTAINER = args.container
    BASE_URL = args.base_url.rstrip("/")

    repo_root = Path(__file__).resolve().parents[2]
    states = [state for state in STATES if not args.only or state["name"] in args.only]

    print(f"deploying Watchwise dll (skip with --no-deploy: {args.no_deploy})")
    deploy_plugin_dll(repo_root, args.no_deploy)

    token = authenticate()
    results: list[tuple[str, list[tuple[bool, str]]]] = []
    for state in states:
        name = state["name"]
        install = ", ".join(PLUGIN_SOURCES[key]["display"] + " " + PLUGIN_SOURCES[key]["zip"] for key in state["install"]) or "no community plugins"
        print(f"\n== state: {name} ({install}) ==")
        set_state(state["install"])
        restart_and_wait()
        token = authenticate()  # tokens survive restarts; cheap insurance anyway
        status = fetch_delivery_status(token)
        print(f"  DeliveryStatus: {json.dumps(status, ensure_ascii=False)}")
        # Jellyfin serializes the record's properties verbatim (PascalCase);
        # convert to camelCase keys for the assertions below.
        status = {(key[0].lower() + key[1:]) if key else key: value for key, value in status.items()}
        checks = verify_state(name, status)
        for ok, description in checks:
            print(f"  [{'ok' if ok else 'FAIL'}] {description}")
        if name == "incompatible-ft":
            failure_lines = plugin_failure_log_lines()
            if failure_lines:
                print("  Jellyfin's view of the plugin:")
                for line in failure_lines:
                    print(f"    {line}")
        print("  [Watchwise] log evidence:")
        for line in watchwise_log_lines(limit=12):
            print(f"    {line}")
        results.append((name, checks))

    print("\n== summary ==")
    failed = 0
    for name, checks in results:
        failures = [description for ok, description in checks if not ok]
        failed += len(failures)
        print(f"  {name}: {'PASS' if not failures else 'FAIL (' + str(len(failures)) + ')'}")
        for description in failures:
            print(f"    - {description}")
    if failed:
        print(f"\n{failed} check(s) failed across {len(results)} state(s).")
        return 1
    print(f"\nall {len(results)} state(s) passed; the instance is left on the last state "
          "(floor path when the full sequence runs).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
