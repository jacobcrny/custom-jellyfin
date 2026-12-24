#!/usr/bin/env python3
"""Idempotently seed the throwaway Jellyfin 12.4 validation instance
(Watchwise ticket #2 / issue #2).

Runs against a running jellyfin-validation container (default
http://localhost:8096):

  1. wait for the server; complete the startup wizard if needed
  2. ensure admin/alice/bob exist (alice+bob unhidden)
  3. create Movies + TV Shows libraries if missing
  4. rescan until every planned item is resolved (re-refresh on shortfall:
     the first scan after library creation can miss TV shows)
  5. verify NFO metadata landed (genres/rating/year via GET /Items/{id};
     list queries can race the scan and report Genres=null)
  6. seed alice/bob watch histories with backdated datePlayed, clearing any
     out-of-plan played items first (fully idempotent)
  7. verify and print health, library, and per-account history summaries

Auth quirk: Jellyfin 12 requires the standard
``Authorization: MediaBrowser Client=..., Device=..., DeviceId=..., Version=...``
header (X-Emby-* headers need EnableLegacyAuthorization).  Re-login
invalidates the previous token, so every run authenticates fresh.

Usage:
    python3 seed_instance.py [--base-url URL] [--dry-run]
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_media  # library plan lives there  # noqa: E402

DEFAULT_BASE_URL = "http://localhost:8096"
CLIENT_HEADER = (
    'MediaBrowser Client="WatchwiseSeed", Device="watchwise-seed", '
    'DeviceId="watchwise-seed-script", Version="1.0.0"'
)

ADMIN_USER = "admin"
ADMIN_PASSWORD = os.environ.get("JELLYFIN_ADMIN_PASSWORD", "validation-admin-pw")
SERVER_NAME = os.environ.get("JELLYFIN_SERVER_NAME", "Watchwise Validation")
TEST_USERS = {
    "alice": os.environ.get("JELLYFIN_ALICE_PASSWORD", "alice-pass"),
    "bob": os.environ.get("JELLYFIN_BOB_PASSWORD", "bob-pass"),
}

LIBRARIES = [
    ("Movies", "movies", "/media/movies"),
    ("TV Shows", "tvshows", "/media/tvshows"),
]

# Watch history plan.  Entries: ("movie", title, days_ago, hour, minute) or
# ("episode", (show, season, number), days_ago, hour, minute).  Timestamps
# are UTC on the calendar day (today - days_ago).  alice = horror binge over
# the last 3-4 days plus two recent cross-genre watches (The Wedding
# Rehearsal 1d, Neon Horizon 5d) so her seed walk reaches the 3-row cap;
# bob = comedy/sci-fi/action spread 2-12 days back, with Red Planet Station
# deliberately left unfinished (S01E01-02 only).  The Action watch (The Last
# Round) gives the seed walk a third genre so bob's home shows all three
# Because You Watched rows.
HISTORY_PLAN = {
    "alice": [
        ("movie", "The Wedding Rehearsal", 1, 21, 0),
        ("movie", "The Crawling Dark", 4, 19, 30),
        ("movie", "Fright Feed", 4, 21, 45),
        ("episode", ("Asylum Shadows", 1, 1), 4, 22, 30),
        ("episode", ("Asylum Shadows", 1, 2), 3, 20, 45),
        ("episode", ("Asylum Shadows", 1, 3), 3, 21, 30),
        ("episode", ("Asylum Shadows", 1, 4), 3, 22, 15),
        ("movie", "Midnight Hollow", 3, 23, 0),
        ("movie", "Neon Horizon", 5, 19, 30),
    ],
    "bob": [
        ("movie", "The Last Round", 2, 20, 0),
        ("movie", "Office Fools", 12, 20, 10),
        ("movie", "Laughing Loudly", 11, 21, 0),
        ("episode", ("Punchline City", 1, 1), 10, 22, 15),
        ("episode", ("Punchline City", 1, 2), 9, 20, 30),
        ("episode", ("Punchline City", 1, 3), 8, 21, 45),
        ("movie", "Orbital Drift", 7, 19, 50),
        ("episode", ("Red Planet Station", 1, 1), 6, 21, 10),
        ("episode", ("Red Planet Station", 1, 2), 6, 21, 55),
        ("movie", "Neon Horizon", 5, 22, 20),
        ("movie", "Gravity's Children", 4, 20, 5),
    ],
}

RATING_BAR = 7.0


# ---------------------------------------------------------------------------
# Minimal HTTP client (stdlib only).
# ---------------------------------------------------------------------------

class ApiError(RuntimeError):
    def __init__(self, status: int, method: str, path: str, body):
        text = body.decode("utf-8", "replace")[:300] if isinstance(body, bytes) else str(body)[:300]
        super().__init__(f"{method} {path} -> HTTP {status}: {text}")
        self.status = status


class Api:
    def __init__(self, base_url: str):
        self.base_url = base_url.rstrip("/")

    def request(self, method: str, path: str, token: str | None = None,
                body=None, query=None, expect=(200, 201, 204)):
        url = self.base_url + path
        if query:
            url += "?" + urllib.parse.urlencode(query, doseq=True)
        headers = {"Authorization": CLIENT_HEADER}
        if token:
            headers["Authorization"] += f', Token="{token}"'
        data = None
        if body is not None:
            data = json.dumps(body).encode()
            headers["Content-Type"] = "application/json"
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                status, raw = resp.status, resp.read()
        except urllib.error.HTTPError as exc:
            status, raw = exc.code, exc.read()
        except OSError as exc:  # URLError, connection resets, timeouts
            raise ApiError(0, method, path, str(exc)) from exc
        if status not in expect:
            raise ApiError(status, method, path, raw)
        return json.loads(raw) if raw else None


# ---------------------------------------------------------------------------
# Setup steps (all idempotent)
# ---------------------------------------------------------------------------

def wait_for_server(api: Api, timeout: float = 180.0) -> dict:
    deadline = time.monotonic() + timeout
    last = None
    while time.monotonic() < deadline:
        try:
            info = api.request("GET", "/System/Info/Public")
            if info and info.get("Version"):
                return info
        except ApiError as exc:
            last = exc
        time.sleep(2)
    raise SystemExit(
        f"error: server not reachable at {api.base_url} ({last}); "
        "start it with: docker compose -f scripts/validation-instance/docker-compose.yml up -d")


def ensure_wizard(api: Api) -> None:
    info = api.request("GET", "/System/Info/Public")
    if info.get("StartupWizardCompleted"):
        print("[wizard] already completed")
        return
    print("[wizard] running startup wizard")
    # /System/Info/Public answers a few seconds before the wizard endpoints
    # are live (observed on 12.4); wait for the configuration endpoint.
    for _ in range(30):
        try:
            config = api.request("GET", "/Startup/Configuration")
            break
        except ApiError:
            time.sleep(2)
    else:
        raise SystemExit("error: startup wizard endpoints did not come up")
    # Jellyfin 12.x wizard, mirroring the web UI's requests exactly
    # (start.*.chunk.js / user.*.chunk.js):
    #  - Configuration: GET the server defaults, edit a couple of fields,
    #    POST the whole object back — the pre-12.x partial
    #    {MetadataCountryCode, MetadataLanguage} body is not what the 12.x
    #    state machine expects.
    #  - User: GET /Startup/User before posting — the web UI's prefill GET
    #    initialises the user step; posting without it answers 404 (and the
    #    404 persists post-startup, so it is the GET, not timing).
    config["ServerName"] = SERVER_NAME
    api.request("POST", "/Startup/Configuration", body=config)
    api.request("GET", "/Startup/User")
    api.request("POST", "/Startup/User",
                body={"Name": ADMIN_USER, "Password": ADMIN_PASSWORD})
    api.request("POST", "/Startup/RemoteAccess", body={"EnableRemoteAccess": False})
    api.request("POST", "/Startup/Complete")
    for _ in range(30):
        info = api.request("GET", "/System/Info/Public")
        if info.get("StartupWizardCompleted"):
            return
        time.sleep(1)
    raise SystemExit("error: startup wizard did not complete")


def login(api: Api, username: str, password: str) -> tuple[str, str]:
    """Returns (access_token, user_id).  Fresh login each call: re-login
    invalidates the previous token for that user."""
    result = api.request("POST", "/Users/AuthenticateByName",
                         body={"Username": username, "Pw": password})
    token = result.get("AccessToken")
    user_id = (result.get("User") or {}).get("Id")
    if not token or not user_id:
        raise SystemExit(f"error: authentication failed for {username!r}")
    return token, user_id


def ensure_users(api: Api, admin_token: str) -> dict[str, str]:
    def fetch_users():
        return {u["Name"]: u for u in (api.request("GET", "/Users", token=admin_token) or [])}

    by_name = fetch_users()
    if ADMIN_USER not in by_name:
        raise SystemExit("error: admin user missing (wizard incomplete?)")
    ids = {ADMIN_USER: by_name[ADMIN_USER]["Id"]}

    for name, password in TEST_USERS.items():
        if name not in by_name:
            api.request("POST", "/Users/New", token=admin_token,
                        body={"Name": name, "Password": password})
            print(f"[users] created {name}")
            by_name = fetch_users()
        user = by_name[name]
        policy = dict(user.get("Policy") or {})
        changed = False
        if policy.get("IsHidden"):
            policy["IsHidden"] = False
            changed = True
        if policy.get("IsDisabled"):
            policy["IsDisabled"] = False
            changed = True
        if changed:
            # POST /Users/{id}/Policy replaces the whole policy: round-trip.
            api.request("POST", f"/Users/{user['Id']}/Policy", token=admin_token, body=policy)
            print(f"[users] {name}: policy updated (unhidden/enabled)")
        ids[name] = user["Id"]
    return ids


def ensure_libraries(api: Api, admin_token: str) -> None:
    folders = api.request("GET", "/Library/VirtualFolders", token=admin_token) or []
    existing = {f["Name"] for f in folders}
    for name, collection_type, path in LIBRARIES:
        if name in existing:
            print(f"[libraries] {name!r} exists")
            continue
        api.request("POST", "/Library/VirtualFolders", token=admin_token, body={},
                    query={"name": name, "collectionType": collection_type,
                           "paths": path, "refreshLibrary": "true"})
        print(f"[libraries] created {name!r} -> {path}")


# ---------------------------------------------------------------------------
# Scan + metadata verification
# ---------------------------------------------------------------------------

def expected_names() -> tuple[set[str], set[str], set[str], set[str]]:
    movies = {m["title"] for m in make_media.MOVIES}
    series = {s["title"] for s in make_media.SERIES}
    episodes = {ep["title"] for s in make_media.SERIES for season in s["seasons"]
                for ep in season["episodes"]}
    seasons = {f"Season {season['number']}" for s in make_media.SERIES
               for season in s["seasons"]}
    return movies, series, episodes, seasons


def wait_for_library(api: Api, admin_token: str, admin_id: str,
                     timeout: float = 180.0) -> None:
    """Poll until every planned item is resolved.  The first scan after
    library creation can miss TV shows, so re-refresh on shortfall."""
    want_movies, want_series, want_episodes, want_seasons = expected_names()
    deadline = time.monotonic() + timeout
    attempt = 0
    while True:
        items = api.request("GET", f"/Users/{admin_id}/Items", token=admin_token,
                            query={"Recursive": "true", "EnableUserData": "false",
                                   "IncludeItemTypes": "Movie,Series,Season,Episode"}) or {}
        got = {"Movie": [], "Series": [], "Season": [], "Episode": []}
        for item in items.get("Items", []):
            got.setdefault(item.get("Type"), []).append(item.get("Name"))
        got_sets = {k: set(v) for k, v in got.items()}
        missing = (want_movies - got_sets["Movie"], want_series - got_sets["Series"],
                   want_seasons - got_sets["Season"], want_episodes - got_sets["Episode"])
        if not any(missing):
            print(f"[scan] all items resolved: {len(got['Movie'])} movies, "
                  f"{len(got['Series'])} series, {len(got['Season'])} seasons, "
                  f"{len(got['Episode'])} episodes")
            return
        attempt += 1
        if time.monotonic() >= deadline:
            raise SystemExit(
                "error: library scan incomplete after "
                f"{timeout:.0f}s; missing movies={sorted(missing[0])} "
                f"series={sorted(missing[1])} seasons={sorted(missing[2])} "
                f"episodes={sorted(missing[3])}")
        print(f"[scan] attempt {attempt}: waiting for "
              f"{sum(len(m) for m in missing)} item(s); re-refreshing")
        api.request("POST", "/Library/Refresh", token=admin_token)
        time.sleep(4)


def item_by_name(api: Api, admin_token: str, admin_id: str, name: str,
                 item_type: str) -> dict:
    items = api.request("GET", f"/Users/{admin_id}/Items", token=admin_token,
                        query={"Recursive": "true", "IncludeItemTypes": item_type}) or {}
    for item in items.get("Items", []):
        if item.get("Name") == name:
            return item
    raise SystemExit(f"error: item not found: {item_type} {name!r}")


def wait_for_metadata(api: Api, admin_token: str, admin_id: str,
                      timeout: float = 180.0) -> None:
    """NFO metadata is applied during/after the scan; poll until every
    planned movie/series shows the expected genres, rating, and year.
    Uses direct GET /Items/{id}: list queries can race the scan and report
    Genres=null even when the item has genres."""
    wanted = [(m["title"], "Movie", m) for m in make_media.MOVIES] + \
             [(s["title"], "Series", s) for s in make_media.SERIES]
    ids: dict[str, str] = {}
    deadline = time.monotonic() + timeout
    while True:
        problems = []
        for name, item_type, plan in wanted:
            if name not in ids:
                ids[name] = item_by_name(api, admin_token, admin_id, name, item_type)["Id"]
            item = api.request("GET", f"/Items/{ids[name]}", token=admin_token)
            genres = set(item.get("Genres") or [])
            if not set(plan["genres"]) <= genres:
                problems.append(f"{name}: genres {sorted(genres)} != {plan['genres']}")
            if item.get("CommunityRating") != plan["rating"]:
                problems.append(f"{name}: rating {item.get('CommunityRating')} != {plan['rating']}")
            if item.get("ProductionYear") != plan["year"]:
                problems.append(f"{name}: year {item.get('ProductionYear')} != {plan['year']}")
        if not problems:
            print("[metadata] NFO genres/ratings/years verified on all movies + series")
            return
        if time.monotonic() >= deadline:
            raise SystemExit("error: metadata incomplete: " + "; ".join(problems))
        time.sleep(3)


# ---------------------------------------------------------------------------
# Watch history seeding
# ---------------------------------------------------------------------------

def resolve_user_items(api: Api, token: str, user_id: str):
    """Returns (movie_ids {title: id}, episode_ids {(show, season, num): id})."""
    movies = api.request("GET", f"/Users/{user_id}/Items", token=token,
                         query={"Recursive": "true", "IncludeItemTypes": "Movie"}) or {}
    movie_ids = {i["Name"]: i["Id"] for i in movies.get("Items", [])}

    series_list = api.request("GET", f"/Users/{user_id}/Items", token=token,
                              query={"Recursive": "true", "IncludeItemTypes": "Series"}) or {}
    episode_ids = {}
    for show in series_list.get("Items", []):
        # Episodes queried under the series carry SeriesName + ParentIndexNumber
        # (season) + IndexNumber (episode); Season items themselves report
        # ParentIndexNumber=null, so go straight to the episodes.
        eps = api.request("GET", f"/Users/{user_id}/Items", token=token,
                          query={"Recursive": "true", "IncludeItemTypes": "Episode",
                                 "ParentId": show["Id"]}) or {}
        for ep in eps.get("Items", []):
            episode_ids[(ep.get("SeriesName"), ep.get("ParentIndexNumber"),
                         ep.get("IndexNumber"))] = ep["Id"]
    return movie_ids, episode_ids


def seed_history(api: Api, username: str, token: str, user_id: str) -> list[tuple[str, str, datetime]]:
    """Mark the planned items played for `username` with backdated UTC
    timestamps; clear any out-of-plan played items first (idempotent).
    Returns [(item_id, display_name, datetime)]."""
    movie_ids, episode_ids = resolve_user_items(api, token, user_id)
    planned_ids: set[str] = set()
    dated: list[tuple[str, str, datetime]] = []
    for entry in HISTORY_PLAN[username]:
        kind, ref, days_ago, hour, minute = entry
        if kind == "movie":
            item_id, name = movie_ids.get(ref), ref
        else:
            item_id = episode_ids.get(tuple(ref))
            name = f"{ref[0]} S{ref[1]:02d}E{ref[2]:02d}"
        if not item_id:
            raise SystemExit(f"error: cannot resolve {username} plan item {entry!r}")
        planned_ids.add(item_id)
        day = (datetime.now(timezone.utc) - timedelta(days=days_ago)).date()
        dated.append((item_id, name, datetime(day.year, day.month, day.day,
                                              hour, minute, tzinfo=timezone.utc)))

    # Clear out-of-plan played items (idempotency).  Scoped to Movie/Episode:
    # Jellyfin rolls "played" up to fully-watched seasons/series, which are
    # derived state, not part of the plan.
    played = api.request("GET", f"/Users/{user_id}/Items", token=token,
                         query={"Recursive": "true", "EnableUserData": "true",
                                "Filters": "IsPlayed",
                                "IncludeItemTypes": "Movie,Episode"}) or {}
    for item in played.get("Items", []):
        if item["Id"] not in planned_ids:
            api.request("DELETE", f"/UserPlayedItems/{item['Id']}", token=token)
            print(f"[history] {username}: cleared out-of-plan {item.get('Name')!r}")

    for item_id, _name, dt in dated:
        # Reset before marking so repeated seeding keeps PlayCount at 1
        # (re-marking an already-played item would increment it).
        api.request("DELETE", f"/UserPlayedItems/{item_id}", token=token)
        api.request("POST", f"/UserPlayedItems/{item_id}", token=token,
                    query={"datePlayed": dt.strftime("%Y-%m-%dT%H:%M:%SZ")})
    print(f"[history] {username}: {len(dated)} item(s) marked played "
          f"({dated[0][2]:%Y-%m-%d} .. {dated[-1][2]:%Y-%m-%d})")
    return dated


def verify_history(api: Api, username: str, token: str, user_id: str,
                   dated: list[tuple[str, str, datetime]]) -> None:
    played = api.request("GET", f"/Users/{user_id}/Items", token=token,
                         query={"Recursive": "true", "EnableUserData": "true",
                                "Filters": "IsPlayed",
                                "IncludeItemTypes": "Movie,Episode"}) or {}
    items = {i["Id"]: i for i in played.get("Items", [])}
    expected = {item_id for item_id, _n, _dt in dated}
    if set(items) != expected:
        raise SystemExit(f"error: {username} played set mismatch: "
                         f"got {sorted(items)} expected {sorted(expected)}")
    for item_id, name, dt in dated:
        ud = items[item_id].get("UserData") or {}
        if not ud.get("Played"):
            raise SystemExit(f"error: {username}/{name!r} not marked played")
        if ud.get("PlayCount") != 1:
            raise SystemExit(f"error: {username}/{name!r} PlayCount={ud.get('PlayCount')} != 1")
        last = ud.get("LastPlayedDate")
        if last and not str(last).startswith(dt.strftime("%Y-%m-%d")):
            print(f"[verify] note: {username}/{name} LastPlayedDate {last} "
                  f"!= seeded {dt.isoformat()}")
    # Spot-check the single-item playback-state endpoint.
    item_id, name, dt = dated[0]
    ud = api.request("GET", f"/UserItems/{item_id}/UserData", token=token,
                     query={"userId": user_id})
    if not (ud or {}).get("Played"):
        raise SystemExit(f"error: UserData endpoint says {username}/{name!r} unplayed")
    print(f"[verify] {username}: {len(dated)} played item(s) confirmed "
          f"(list query + UserData endpoint)")


# ---------------------------------------------------------------------------
# Summaries
# ---------------------------------------------------------------------------

def library_summary(api: Api, admin_token: str, admin_id: str) -> None:
    genre_counts: dict[str, int] = {}
    ratings: list[float] = []
    names = [(m["title"], "Movie") for m in make_media.MOVIES] + \
            [(s["title"], "Series") for s in make_media.SERIES]
    for name, item_type in names:
        item = api.request("GET", f"/Items/{item_by_name(api, admin_token, admin_id, name, item_type)['Id']}",
                           token=admin_token)
        for genre in item.get("Genres") or []:
            genre_counts[genre] = genre_counts.get(genre, 0) + 1
        if item.get("CommunityRating") is not None:
            ratings.append(item["CommunityRating"])
    print("[library] items per genre: " +
          ", ".join(f"{g}={c}" for g, c in sorted(genre_counts.items())))
    above = sum(1 for r in ratings if r >= RATING_BAR)
    print(f"[library] CommunityRating: n={len(ratings)} min={min(ratings)} max={max(ratings)} "
          f"| >= {RATING_BAR}: {above}, < {RATING_BAR}: {len(ratings) - above}")


# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

def main() -> int:
    parser = argparse.ArgumentParser(description="Seed the throwaway Jellyfin validation instance.")
    parser.add_argument("--base-url", default=DEFAULT_BASE_URL)
    parser.add_argument("--dry-run", action="store_true",
                        help="print the plan without touching the server")
    args = parser.parse_args()
    api = Api(args.base_url)

    if args.dry_run:
        print("[dry-run] plan:")
        print(f"  users     : {ADMIN_USER} (admin), {', '.join(TEST_USERS)}")
        print(f"  libraries : {', '.join(n for n, _t, _p in LIBRARIES)}")
        for username, plan in HISTORY_PLAN.items():
            print(f"  history   : {username} -> {len(plan)} item(s):")
            for entry in plan:
                print(f"      {entry}")
        return 0

    info = wait_for_server(api)
    version = str(info.get("Version", "?"))
    print(f"[health] server up: {info.get('ProductName')} {version} @ {api.base_url}")
    if not version.startswith("12.4"):
        print(f"[health] WARNING: expected Jellyfin 12.4.x, got {version}")

    ensure_wizard(api)
    admin_token, admin_id = login(api, ADMIN_USER, ADMIN_PASSWORD)
    print(f"[health] authenticated as {ADMIN_USER}")
    ensure_users(api, admin_token)
    for name in TEST_USERS:
        login(api, name, TEST_USERS[name])
        print(f"[health] {name} can authenticate")
    ensure_libraries(api, admin_token)
    wait_for_library(api, admin_token, admin_id)
    wait_for_metadata(api, admin_token, admin_id)

    dated: dict[str, list] = {}
    for username in TEST_USERS:
        token, user_id = login(api, username, TEST_USERS[username])
        dated[username] = seed_history(api, username, token, user_id)

    for username in TEST_USERS:
        token, user_id = login(api, username, TEST_USERS[username])
        verify_history(api, username, token, user_id, dated[username])

    library_summary(api, admin_token, admin_id)
    print("[done] instance seeded and verified")
    return 0


if __name__ == "__main__":
    sys.exit(main())


