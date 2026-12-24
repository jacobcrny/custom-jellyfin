# Jellyfin 12 Plugin API — scaffolding facts for Watchwise v2

Target: Jellyfin **12.4** server plugin (`net10.0`). Reference patterns from
`/home/condolences/.t3/projects/netflix-for-jellyfin` (v3, builds against 12.4) and
`/home/condolences/jellyfin-categorizer` (older 10.11 pattern — listed only as contrast).

## Plugin class pattern (v3, use this)

From `Jellyfin.Plugin.NetflixCategories/Plugin.cs`:

- Inherit `BasePlugin<PluginConfiguration>` (v3) — the categorizer's older
  `BasePlugin` + `IHasPluginConfiguration` + manual XML load/save is legacy; do not copy.
- Implement `IHasWebPages` for the settings page; `PluginPageInfo` with
  `EmbeddedResourcePath = "{Namespace}.Configuration.configPage.html"`.
- Static `Instance` singleton pattern for global access (used by scheduled tasks/services).
- Scheduled tasks: implement `IScheduledTask`; discovered automatically from the plugin
  assembly — **no explicit registration needed**. Upstream proof:
  `Emby.Server.Implementations/ApplicationHost.cs` (jellyfin/jellyfin @ release-12.z)
  line ~424: `Resolve<ITaskManager>().AddTasks(GetExports<IScheduledTask>(false));`
  (`GetExports<T>` scans loaded plugin assemblies). v3 had no registration code and its
  task key `NetflixCategoriesBuild` worked.

## Configuration

- `PluginConfiguration` POCO + `Configuration/configPage.html` embedded resource
  (v3 pattern). Defaults live in engine `ConfigurationDefaults.cs`, not the POCO.
- Config page HTML pattern available in both reference repos
  (`Jellyfin.Plugin.NetflixCategories/Configuration/configPage.html`,
  `jellyfin-categorizer/src/Jellyfin.Categorizer/Configuration/configPage.html`).

## csproj / build facts (v3 verified)

- `TargetFramework net10.0`; `Jellyfin.Controller` + `Jellyfin.Model` **12.4.0** with
  `ExcludeAssets=runtime` (server supplies them).
- `WarningsAsErrors=CS8509` (nullable warnings are errors) — keep nullable annotations clean.
- Dual-target example from JS Injector for cross-version plugins:
  `<TargetFramework>net10.0</TargetFramework><JellyfinVersion>12.0.0-rc5</JellyfinVersion>`
  conditioned against `net9.0`/`10.11.0` (n00bcodr/Jellyfin-JavaScript-Injector csproj).
  Watchwise only needs the 12 branch.

## targetAbi — critical

- v3 hardcodes `targetAbi: "12.4.0.0"` in `manifest.json` and `build.yaml`, but the
  release workflow **derives** it from the built assembly at release time
  (`.github/scripts/derive_target_abi.cs`, invoked in `.github/workflows/release.yml`)
  and rewrites both files so they cannot drift.
- Lesson: the ABI string must match the running server's assembly version or the plugin
  is rejected/unavailable (FT issue #85 proved this the hard way: manifest `targetAbi`
  `10.11.10.0` made the plugin unavailable on Jellyfin 12.0 — closed after fix).
- Watchwise should copy the derive-at-release pattern rather than pin 12.4.0.0 forever.

## Release/CI pattern (v3, copy)

- `build.yml`: push/PR → checkout, setup-dotnet 10.0.x, restore, build, test (sln-level).
- `release.yml`: on tag `v*.*.*` → `dotnet publish` → derive ABI → update manifest.json
  (version/changelog/sourceUrl/checksum/timestamp) + build.yaml targetAbi → commit
  metadata → GitHub release with zip asset.
- Catalog registration: plugins appear in community catalogs
  (`n00bcodr/jellyfin-plugins/manifest.json`, `www.iamparadox.dev/jellyfin/plugins/manifest.json`).
  Catalog entries carry `guid`, `owner`, `versions[]` with per-ABI `sourceUrl` + checksum.

## Per-user API scoping (custom-jellyfin ADR-0001 requirement)

Watchwise's REST endpoints must query the library **as the requesting user** so library
access/parental controls apply. Facts from jellyfin/jellyfin @ release-12.z:

- `Jellyfin.Api/Helpers/RequestHelpers.cs`:
  - `GetUserId(ClaimsPrincipal, Guid? userId)` (line 67): falls back to authenticated
    user id; accessing another user's id requires Administrator role else
    `SecurityException("Forbidden")`. This is the standard pattern to copy into Watchwise
    controllers (it's `internal` — replicate the logic, don't reference it).
  - `ClaimsPrincipalExtensions.GetUserId()` + `UserRoles.Administrator` check.
- `Emby.Server.Implementations/Library/LibraryManager.cs` (line ~1806): queries accept a
  `User?` and apply user filtering when non-null (`InternalItemsQuery(user)`,
  `AddUserToQuery`). Passing the requesting user through `InternalItemsQuery` is how
  library access is enforced server-side.
- There is **no `IUserBase`-style attribute** in jellyfin 12 (searched; hits were
  unrelated repos). Per-user scoping = resolve user from claims + pass `User` into queries.
  Confidence: high (verified via code search on release-12.z).

## Similar-items / recommendation surface (summary — detail in similarity-pipeline.md)

`ISimilarItemsManager` is injectable (registered in `ApplicationHost.cs`, populated via
`ProviderManager.AddParts`); `RecommendationType` enum in `MediaBrowser.Model.Dto`.

## Older pattern contrast (categorizer, 10.11) — do NOT copy

- `BasePlugin` + `IHasPluginConfiguration` with manual XML persistence.
- REST controller in `Api/CategoriesController.cs` + `PluginServiceRegistrator.cs`
  manual service registration. v3/Jellyfin 12 prefers source-generated or attribute-based
  controllers; check `Jellyfin.Controller`'s `[ApiController]`-style base
  (`Controller` attribute) when implementing Watchwise endpoints.
