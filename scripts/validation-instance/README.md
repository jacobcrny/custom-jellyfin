# Throwaway Jellyfin 12.4 validation instance

Watchwise ticket #2 / issue #2 (`jacobcrny/custom-jellyfin`). A disposable
Jellyfin server used to validate the Watchwise plugin's row isolation and
"good rating" (>= 7.0 CommunityRating) logic. **All state is throwaway** and
may not survive a reboot; the steps below recreate it from scratch.

Do **not** run `scripts/verify_row_isolation.py` against this instance until
the Watchwise plugin is installed (ticket #4).

## Files

| file | purpose |
| --- | --- |
| `docker-compose.yml` | container definition (`jellyfin-validation`, port 8096) |
| `make_media.py` | synthesizes the test media library (ffmpeg clips + NFOs) |
| `seed_instance.py` | idempotent wizard/users/libraries/scan/history seeder + verifier |
| `start_and_patch.sh` | compose up + wait for health + re-apply the Watchwise index.html patch |

## Watchwise plugin + home widget (ticket #4)

The plugin is installed as a folder under the bind-mounted plugins dir, so it
survives container recreation (the container runs as root; write through the
container when the host user lacks permissions):

```bash
# install/update the plugin assembly (folder name is arbitrary; Jellyfin 12
# discovers plugins as directories under {config}/plugins, not loose DLLs)
newgrp docker <<'EOF'
docker exec jellyfin-validation mkdir -p /config/plugins/Watchwise
docker exec -i jellyfin-validation sh -c 'cat > /config/plugins/Watchwise/Jellyfin.Plugin.Watchwise.dll' \
  < Jellyfin.Plugin.Watchwise/bin/Release/net10.0/Jellyfin.Plugin.Watchwise.dll
docker restart jellyfin-validation
EOF
grep "Loaded plugin: \"Watchwise\"" /tmp/opencode/jellyfin-throwaway/config/log/log_*.log
```

The home widget loads via a direct index.html patch inside the container
(`scripts/injection/apply_patch.py`, idempotent, marker-delimited). Re-apply
it whenever the instance starts — `docker restart` keeps the container
filesystem (patch survives), but container recreation resets it:

```bash
scripts/validation-instance/start_and_patch.sh   # compose up + patch, idempotent
# or, against an already-running container:
python3 scripts/injection/apply_patch.py
```

## Widget delivery paths (ticket #9 / issue #9)

The plugin picks a delivery path at startup (logged, and observable at
`GET /Watchwise/DeliveryStatus` — admin-only, 503 while undetermined):

| path | chosen when | how the widget loads |
| --- | --- | --- |
| `FileTransformation` | File Transformation plugin is loaded | the plugin registers an index.html transformation via FT's `PluginInterface` (in-memory; disk untouched) |
| `JavaScriptInjector` | JSI is loaded (FT absent or failed) | the plugin registers `/Watchwise/widget.js` via JSI's `PluginInterface` (JSI injects its loader block at request time) |
| `DirectPatch` (floor) | neither community plugin can deliver | the plugin inserts the canonical marker block into the container's `index.html` at startup |

- The status response also reports the community plugins' load states, the
  floor-patch action, and a warning when an incompatible File Transformation
  build was detected (never silently ignored).
- A leftover floor patch is removed automatically when a community path is
  active, so the widget script loads exactly once — never double-injected.
- `scripts/injection/apply_patch.py` asks DeliveryStatus first and skips the
  direct patch when a community path is active (`--force` to override,
  `--unapply` to remove the patch by hand).
- Matrix verification against the throwaway instance (each state sets up the
  plugin directories, restarts, and asserts DeliveryStatus + served HTML +
  logs):

  ```bash
  newgrp docker python3 scripts/injection/delivery_matrix.py          # full sequence
  newgrp docker python3 scripts/injection/delivery_matrix.py --only ft  # single state
  ```

  States: `ft` (File Transformation 3.0.3.0, `Release-12.4.0.zip`),
  `jsi` (JavaScript Injector 4.2.0.0, `Jellyfin.Plugin.JavaScriptInjector_12.0.0.zip`),
  `floor` (neither installed), `incompatible-ft` (File Transformation
  `Release-10.11.11.zip` — wrong-ABI demo), `floor-final` (cleanup; the
  recommended resting state). Plugin zips are cached under
  `/tmp/opencode/plugin-downloads/` and downloaded from the plugins' GitHub
  releases when missing.

## Quick start (container already up)

```bash
docker compose -f scripts/validation-instance/docker-compose.yml up -d
python3 scripts/validation-instance/make_media.py
python3 scripts/validation-instance/seed_instance.py
scripts/validation-instance/start_and_patch.sh   # plugin widget injection
```

`seed_instance.py` is idempotent: safe to re-run after media changes; it
clears out-of-plan watch history and re-marks the plan. `--dry-run` prints
the plan without touching the server.

## Full rebuild (after reboot / wiped /tmp)

```bash
docker compose -f scripts/validation-instance/docker-compose.yml up -d
# wait for health:
curl -fsS http://localhost:8096/System/Info/Public | jq .Version   # -> 12.4.0
python3 scripts/validation-instance/make_media.py
python3 scripts/validation-instance/seed_instance.py
```

On a fresh config the startup wizard has **not** run; `seed_instance.py`
completes it automatically (`/Startup/*` endpoints) before creating users.
Media lives outside the container (`/tmp/opencode/jellyfin-throwaway/media`,
mounted read-only at `/media`), so `make_media.py` alone restores the library.

## Container

- name `jellyfin-validation`, image `jellyfin/jellyfin:12.4`
  (digest `sha256:fea863d0cd9ec445985d9c75fc6ed64e38a1d2766cf0c250a33d553f4fc1b771`)
- port `8096:8096`
- volumes (all under `/tmp/opencode/jellyfin-throwaway/`):
  `config/` -> `/config` (db + config + logs), `cache/` -> `/cache`,
  `media/` -> `/media:ro`

## Credentials (throwaway only — never reuse real passwords)

| user | password | notes |
| --- | --- | --- |
| `admin` | `validation-admin-pw` | hidden admin |
| `alice` | `alice-pass` | viewer; horror binge + recent mixed viewing |
| `bob` | `bob-pass` | viewer; comedy/sci-fi/action history |

Override via `JELLYFIN_ADMIN_PASSWORD` / `JELLYFIN_ALICE_PASSWORD` /
`JELLYFIN_BOB_PASSWORD` env vars when seeding.

## Library (41 movies, 3 series / 12 episodes, 5 genres)

Movies — ratings straddle Watchwise's 7.0 bar (38 >= 7.0 incl. series, 6 < 7.0):

| title | genres | rating | year |
| --- | --- | --- | --- |
| Midnight Hollow | Horror | 8.2 | 2023 |
| The Crawling Dark | Horror | 6.4 | 2021 |
| Fright Feed | Horror | 5.5 | 2020 |
| The Whispering Wing | Horror | 7.8 | 2024 |
| Cellar Door | Horror | 7.2 | 2023 |
| Vault of the Hollow | Horror | 8.3 | 2024 |
| Grandma's Clock | Horror | 8.0 | 2022 |
| The Tenant Below | Horror | 7.7 | 2023 |
| Bone Orchard | Horror | 7.5 | 2021 |
| The Quiet Floor | Horror | 7.4 | 2024 |
| Mirror Hours | Horror | 7.3 | 2022 |
| The Withering | Horror | 7.1 | 2020 |
| Campfire Tales | Horror | 7.0 | 2023 |
| Laughing Loudly | Comedy | 7.8 | 2024 |
| Office Fools | Comedy | 5.9 | 2019 |
| The Wedding Rehearsal | Comedy | 7.7 | 2024 |
| Bad Carpool | Comedy | 7.0 | 2022 |
| Seating Chart | Comedy | 7.9 | 2023 |
| The Understudy | Comedy | 7.4 | 2021 |
| Two Weeks' Notice | Comedy | 7.2 | 2024 |
| The Group Chat | Comedy | 7.1 | 2023 |
| Stand-Up Disaster | Comedy | 6.6 | 2020 |
| Neon Horizon | Sci-Fi | 8.9 | 2025 |
| Orbital Drift | Sci-Fi | 6.8 | 2022 |
| Gravity's Children | Sci-Fi/Drama | 8.0 | 2024 |
| Event Horizon Zero | Sci-Fi | 8.6 | 2024 |
| Solar Winds | Sci-Fi | 7.6 | 2023 |
| Quiet Orbit | Sci-Fi | 7.5 | 2023 |
| The Kepler Directive | Sci-Fi | 7.2 | 2022 |
| Mars Overdraft | Sci-Fi | 7.1 | 2021 |
| The Second Moon | Sci-Fi | 7.0 | 2020 |
| Letters from the Bay | Drama | 8.1 | 2021 |
| Tide Breakers | Drama | 7.9 | 2020 |
| The Long Weekend | Drama | 7.6 | 2022 |
| Paper Planes | Drama | 7.4 | 2021 |
| Winter in Aldergate | Drama | 7.3 | 2023 |
| Salt and Cedar | Drama | 7.2 | 2024 |
| The Last Round | Action | 7.1 | 2023 |
| Championship Rounds | Action | 7.0 | 2024 |
| Edge of the Map | Action | 7.8 | 2022 |
| Steel Season | Action | 7.3 | 2021 |

Series:

| title | genres | rating | seasons/eps |
| --- | --- | --- | --- |
| Asylum Shadows | Horror | 8.5 | S1: 4 |
| Punchline City | Comedy | 6.2 | S1: 3 |
| Red Planet Station | Sci-Fi | 7.9 | S1: 3, S2: 2 |

Genre spread: Horror 14 items, Sci-Fi 10, Comedy 10, Drama 7, Action 4
(Gravity's Children counts toward Sci-Fi and Drama).

Two enrichment batches (added 2026-12-24 for the owner demo) exist so both
demo accounts see a fully populated home: per-genre above-bar depth pushes
every seed genre's overflow past For You's 8-candidate cap, grounding all
three Because You Watched rows (bob: Action/Sci-Fi+Drama/Comedy; alice:
Comedy/Horror/Sci-Fi via her mixed history), and the horror depth fills
alice's For You row.

## Watch histories (seeded via `POST /UserPlayedItems/{id}?datePlayed=`)

- **alice** (horror binge + recent mixed viewing): The Wedding Rehearsal
  (1d), The Crawling Dark, Fright Feed, Asylum Shadows S01E01–E04 (all),
  Midnight Hollow (3–4d), Neon Horizon (5d) — 9 items. The two cross-genre
  watches give her seed walk Comedy and Sci-Fi seeds alongside Horror.
- **bob** (comedy/sci-fi/action, 2–12 days back): The Last Round, Office
  Fools, Laughing Loudly, Punchline City S01E01–E03 (all), Orbital Drift,
  Red Planet Station S01E01–E02 only (deliberately unfinished), Neon
  Horizon, Gravity's Children — 11 items.

Timestamps are backdated relative to the seed run (UTC calendar days).
Note: Jellyfin rolls "played" up to fully-watched seasons/series (derived
state); the seeder/verifier scope to Movie+Episode.

Note: Watchwise caches rows per user in memory (refreshed by a 3-hourly
task or the post-playback hook). After changing the library or histories,
`docker restart jellyfin-validation` to clear the cache — otherwise the
home page serves stale rows until the cache entry expires.

## Health checks

```bash
curl -fsS http://localhost:8096/System/Info/Public | jq '{Version, StartupWizardCompleted}'
# authenticate (Jellyfin 12 requires the MediaBrowser Authorization header):
AH='Authorization: MediaBrowser Client="Health", Device="CLI", DeviceId="health", Version="1.0"'
curl -fsS -X POST http://localhost:8096/Users/AuthenticateByName \
  -H 'Content-Type: application/json' -H "$AH" \
  -d '{"Username":"alice","Pw":"alice-pass"}' | jq '{token: .AccessToken}'
# playback state for an item (as that user):
curl -fsS "http://localhost:8096/UserItems/<itemId>/UserData?userId=<aliceId>" -H "$AH, Token=\"<token>\""
```

## Jellyfin 12.4 API quirks learned while building this

- Auth: `Authorization: MediaBrowser Client=..., Device=..., DeviceId=...,
  Version=...` header is required; `X-Emby-*` headers only work with
  `EnableLegacyAuthorization` (off by default -> 400/401). Token goes in the
  same header (`, Token="..."`) or `?ApiKey=`.
- Login: `POST /Users/AuthenticateByName` with `{"Username","Pw"}` ->
  top-level `AccessToken`. Re-login invalidates the previous token, so
  re-authenticate per run.
- `POST /Items/{itemId}` applies the full `BaseItemDto` unconditionally
  (partial DTOs wipe fields) — GET -> patch -> POST only. Not needed here
  because NFOs carry the metadata.
- NFO mappings (verified empirically): `<rating>` -> CommunityRating,
  `<genre>` -> Genres (one element per genre), `<year>` -> ProductionYear,
  `<plot>` -> Overview; episode `<title>` renames the episode.
- The first scan after library creation can miss TV shows — trigger
  `POST /Library/Refresh` again (the seeder polls and re-refreshes).
- Items *list* queries can race the scan and report `Genres: null`; verify
  genres via direct `GET /Items/{itemId}`.
- `POST /UserItems/{itemId}/Rating?likes=` is the like/dislike feature, NOT
  the 7.0 bar — that bar is CommunityRating.
