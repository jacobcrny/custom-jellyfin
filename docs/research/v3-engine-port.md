# v3 Engine Port — netflix-for-jellyfin → Watchwise v2

Port source: `/home/condolences/.t3/projects/netflix-for-jellyfin/Jellyfin.Plugin.NetflixCategories/`
(v3, GUID `f5ea0a45-7a8b-4ec2-91d9-4b0ac1fb9656`, version 3.1.0.0, targetAbi `12.4.0.0`,
framework `net10.0`). Watchwise v2 = same recommendation engine, **no Collections**
(custom-jellyfin ADR-0001) — engine output becomes an API payload consumed by injected
home rows instead of Jellyfin Collection artifacts.

## What is portable nearly verbatim

The `Engine/` directory is Jellyfin-free (pure C# + domain types). Files:

| File | Role | Port note |
|---|---|---|
| `CategoryEngine.cs` | Top-level orchestration: seeds → plans | Rename to Watchwise naming; keep structure |
| `WatchedPolicy.cs` | "Counts as played" logic + timestamps | Port as-is; core correctness asset |
| `RecommendationPlanner.cs` | Seed selection → recommendation plans | Port as-is |
| `RecommendationSettings.cs` | Settings POCO | Port; add v2-only fields (row limits etc.) |
| `ConfigurationDefaults.cs` | Default constants | Port |
| `MemberCap.cs` | Cap math (Max=500) | Port |
| `ItemSnapshot.cs` | Domain projection of a Jellyfin item | Port; adapter maps Jellyfin DTO → snapshot |
| `CategoryRule.cs` | Rule evaluation (genre/person weights) | Port |
| `ManagedCollectionPlanner.cs` | **v3 artifact planner** | DO NOT PORT — this is the Collections layer v2 removes. Its *planning* logic (which plans get artifacts, empty-seed suppression) informs the API's plan-selection, not artifact creation |
| `ProvenanceRegistry*.cs` | Artifact provenance tracking | Drop (no artifacts in v2) |
| `SupersededArtifactPlanner.cs` | Cleanup of stale artifacts | Drop |

## Engine constants (verified in v3 source)

- Genre weight **3**, person weight **2** (`CategoryRule.cs`)
- `MinimumCommunityRating = 7.0f` — with per-user waiver when the candidate pool has
  nothing ≥ 7.0 (`RecommendationPlanner.cs`)
- `RecommendationMemberCap = 8`, `MemberCap.Max = 500` (`MemberCap.cs`)
- `DefaultMaxItemsPerCategory = 50`
- Seeds: `DefaultSeedCount = 5`, `MaxSeedCount = 50`; lookback: `DefaultLookbackDays = 30`,
  `MaxLookbackDays = 365`
- Plan name format: `{User} — Because You Watched {SeedTitle}` (em dash U+2014).
  v2: keep as row *title* text for injected sections.

## WatchedPolicy semantics (correctness-critical)

- Counts-as-played: `Played || PlayCount > 0 || PlaybackPositionTicks > 0`
- Episode→series rollup only applies to Series candidates
- Timestamps normalized to UTC: `Local` converted, `Unspecified` treated as UTC
- Two entry points: any-user `Compute` vs per-user `ComputePerUser` — **v2 must use the
  per-user variant** for household scoping (see custom-jellyfin ADR-0001: API queries
  library as requesting user).

## Adapter layer to rewrite (do not port)

`ScheduledTasks/BuildCategoriesTask.cs` (1091 lines) is the Jellyfin-coupled layer:
`FetchPlaybackFacts`, `CreateCollectionAsync`, task scheduling. In v2 this becomes:

1. A REST controller (or service) that takes a requesting user, fetches playback facts
   via `ILibraryManager` queries scoped to that user, runs the engine, returns JSON plans
   + member item ids for the injected row renderer.
2. Optionally still a scheduled task for precomputation/caching — see
   `jellyfin-12-plugin-api.md` for task discovery (auto via `IScheduledTask` exports;
   v3 relied on that with no explicit registration; task key was `NetflixCategoriesBuild`).

## Test inventory to port (shapes)

`/home/condolences/.t3/projects/netflix-for-jellyfin/Jellyfin.Plugin.NetflixCategories.Tests/`
— 15 test classes, xunit 2.9.3, `net10.0`, project-references the plugin csproj
(`Jellyfin.Plugin.NetflixCategories.Tests.csproj`; solution entry GUID
`{4D699C39-2A11-47B1-A1FB-65FBA4273268}`). Port all engine tests; delete/replace
artifact-planner tests (ManagedCollectionPlanner, ProvenanceRegistry,
SupersededArtifactPlanner) with API-shape tests.

## ADR carry / overturn status (v3 docs → v2)

Source: `/home/condolences/.t3/projects/netflix-for-jellyfin/docs/adr/0001..0004-*.md`

| ADR | v3 decision | v2 status |
|---|---|---|
| 0001 | Suppress empty Seed collections | **Spirit carried** — still suppress empty rows/plans, but at the API/plan level (planner-level logic preserved), no collection artifact exists to suppress |
| 0002 | Per-user playlists | **Artifact choice overturned** — v2 has no playlists either; per-user scoping survives via per-user API queries |
| 0003 | Genre Groups, container-agnostic | **Carried** — genre-based grouping logic unchanged; only the container (collection → injected row) changes |
| 0004 | Household BoxSets | **Overturned** — v2 (custom-jellyfin ADR-0001) removes Collections entirely; household behavior moves into API scoping + row rendering |

## Packaging patterns worth copying from v3

- `manifest.json` + `build.yaml` with derived `targetAbi` (see `jellyfin-12-plugin-api.md`)
- csproj: `Jellyfin.Controller`/`Jellyfin.Model` 12.4.0 `ExcludeAssets=runtime`,
  `WarningsAsErrors=CS8509`, configPage + assets embedded as resources
- Release artifact: zip named `netflix-categories_3.1.0.zip` (Watchwise: analogous naming)
- CI: `.github/workflows/build.yml` (restore/build/test on push/PR, dotnet 10.0.x) and
  `release.yml` (tag `v*.*.*`, publish, derive target ABI via `.github/scripts/derive_target_abi.cs`,
  rewrite manifest.json + build.yaml, commit metadata, attach zip)
