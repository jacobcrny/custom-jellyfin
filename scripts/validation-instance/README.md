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
| `alice` | `alice-pass` | viewer; horror-binge history |
| `bob` | `bob-pass` | viewer; comedy/sci-fi history |

Override via `JELLYFIN_ADMIN_PASSWORD` / `JELLYFIN_ALICE_PASSWORD` /
`JELLYFIN_BOB_PASSWORD` env vars when seeding.

## Library (10 movies, 3 series / 12 episodes, 5 genres)

Movies — ratings straddle Watchwise's 7.0 bar (8 >= 7.0, 5 < 7.0):

| title | genres | rating | year |
| --- | --- | --- | --- |
| Midnight Hollow | Horror | 8.2 | 2023 |
| The Crawling Dark | Horror | 6.4 | 2021 |
| Fright Feed | Horror | 5.5 | 2020 |
| Laughing Loudly | Comedy | 7.8 | 2024 |
| Office Fools | Comedy | 5.9 | 2019 |
| Neon Horizon | Sci-Fi | 8.9 | 2025 |
| Orbital Drift | Sci-Fi | 6.8 | 2022 |
| Gravity's Children | Sci-Fi/Drama | 8.0 | 2024 |
| Paper Planes | Drama | 7.4 | 2021 |
| The Last Round | Action | 7.1 | 2023 |

Series:

| title | genres | rating | seasons/eps |
| --- | --- | --- | --- |
| Asylum Shadows | Horror | 8.5 | S1: 4 |
| Punchline City | Comedy | 6.2 | S1: 3 |
| Red Planet Station | Sci-Fi | 7.9 | S1: 3, S2: 2 |

Genre spread: Horror 4 items, Sci-Fi 4, Comedy 3, Drama 2, Action 1.

## Watch histories (seeded via `POST /UserPlayedItems/{id}?datePlayed=`)

- **alice** (horror binge, last 3–4 days): The Crawling Dark, Fright Feed,
  Asylum Shadows S01E01–E04 (all), Midnight Hollow — 7 items.
- **bob** (comedy/sci-fi, 4–12 days back): Office Fools, Laughing Loudly,
  Punchline City S01E01–E03 (all), Orbital Drift, Red Planet Station
  S01E01–E02 only (deliberately unfinished), Neon Horizon, Gravity's
  Children — 10 items.

Timestamps are backdated relative to the seed run (UTC calendar days).
Note: Jellyfin rolls "played" up to fully-watched seasons/series (derived
state); the seeder/verifier scope to Movie+Episode.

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
