# Jellyfin 12 branding subsystem — how CustomCss travels from config to page (ticket #11 research)

Sources: jellyfin/jellyfin master (read via `gh api` / raw on 2026-12-24), plus
empirical checks on the throwaway 12.4.0 instance (`jellyfin-validation`).

## The pieces

| Piece | Where | Fact |
|---|---|---|
| `BrandingOptions` | `MediaBrowser.Model/Branding/BrandingOptions.cs` | Public, in **Jellyfin.Model 12.4.0** (reachable from a plugin reference — verified by reflection probe): `LoginDisclaimer`, `CustomCss`, `SplashscreenEnabled`, `SplashscreenLocation` (all get/set). |
| Config factory | `Emby.Server.Implementations/Branding/BrandingConfigurationFactory.cs` | Registers `ConfigurationStore { Key = "branding", ConfigurationType = typeof(BrandingOptions) }` — so the key "branding" is a first-class named config. |
| Read endpoint | `Jellyfin.Api/Controllers/BrandingController.cs` | `GET /Branding/Css` (anonymous) returns `options.CustomCss ?? ""` (200, empty body when unset — verified: 200 + 0 bytes). `GET /Branding/Configuration` returns the DTO (minus SplashscreenLocation). |
| Write endpoint | `Jellyfin.Api/Controllers/ConfigurationController.cs` | `POST /System/Configuration/Branding` (elevated) is itself a **read-modify-write**: `GetConfiguration<BrandingOptions>("branding")` → copy the three DTO fields onto the loaded instance → `SaveConfiguration("branding", currentBranding)`. Comment in source: "Get the current branding configuration to preserve SplashscreenLocation". |
| Persistence | `Emby.Server.Implementations/AppBase/BaseConfigurationManager.cs` | `GetConfiguration(key)` resolves the store, loads `{ConfigurationDirectoryPath}/{key}.xml` (verified: `/config/config/branding.xml`), caches the instance; `SaveConfiguration(key, obj)` type-checks against the store, fires `NamedConfigurationUpdating`, replaces the cache entry, serializes to the xml file, fires `NamedConfigurationUpdated`. Unknown key → `ResourceNotFoundException` / `InvalidOperationException` (so a plugin must never assume the key exists). |
| Web injection | jellyfin-web 12.4 bundles | `BrandingApi.getBrandingCss` fetches `/Branding/Css`; the client injects it as a `<style>` on page load (verified empirically by ticket #11: a `:root { --ww-css-probe: active; }` POST produced `getComputedStyle(documentElement).getPropertyValue("--ww-css-probe") === "active"` and a matching `<style>` element). Dashboard UI lives at route `branding` (`src/apps/dashboard/routes/branding/index.tsx`, dashboard `_asyncRoutes.ts`). |

## Plugin-side access path (what ticket #11 uses)

- `IServerConfigurationManager` (MediaBrowser.Controller.Configuration) implements
  `IConfigurationManager` (MediaBrowser.Common.Configuration) and is resolvable from
  plugin DI (same root container the server registers core services in).
- Read: `ConfigurationManagerExtensions.GetConfiguration<BrandingOptions>("branding")`
  (extension in MediaBrowser.Common). Write: `SaveConfiguration("branding", options)`.
- **Rule (from the server's own endpoint + PR #13756): always read-modify-write and
  mutate only the field you own.** `SaveConfiguration` replaces the whole cached
  object, so building a fresh `BrandingOptions` clobbers `SplashscreenLocation` (and
  anything else not carried over).

## Plugin config-save hook (how a plugin learns an admin saved its page)

- `POST /Plugins/{pluginId}/Configuration` (`Jellyfin.Api/Controllers/PluginsController.cs`)
  deserializes the body into `ConfigurationType` and calls
  `configPlugin.UpdateConfiguration(configuration)`.
- `BasePlugin<T>.UpdateConfiguration` (MediaBrowser.Common/Plugins/BasePluginOfT.cs) is
  **virtual**: sets `Configuration`, serializes to
  `{PluginConfigurationsPath}/{AssemblyFileName}.xml`, then invokes the
  `ConfigurationChanged` property (single-cast; only MusicBrainz's plugin sets it —
  the server never assigns it). Overriding it in the plugin class is the clean hook;
  Watchwise raises its own static event from the override so the branding sync service
  can subscribe without the plugin holding DI references.
- Plugin config XML lands in `{config}/plugins/configurations/` (not under config/).

## Empirical notes (2026-12-24, throwaway instance)

- `GET /Branding/Css` on a clean instance: HTTP 200, empty body (not 204, despite the
  ProducesAttribute suggesting otherwise — the action returns `Ok(string.Empty)`).
- `/config/config/branding.xml` after the parent session's probe POST contained
  `<CustomCss />` + `<SplashscreenEnabled>false</SplashscreenEnabled>` (null
  LoginDisclaimer/SplashscreenLocation are not serialized).
- `BrandingOptions` type reachable from the plugin's Jellyfin.Model 12.4.0 reference:
  verified with a reflection probe over the NuGet package assemblies
  (public class, public get/set on all four properties).
- `GetConfiguration<T>(key)` when `{key}.xml` does not exist: the base manager returns
  `Activator.CreateInstance<T>()` (fresh defaults), **never null** — verified in
  `BaseConfigurationManager` source. A plugin can therefore call
  `GetConfiguration<BrandingOptions>("branding")` unconditionally and treat the result
  as a valid instance; only a *corrupt* file can make the read throw.

## Ticket #11 verification evidence (Seam B, throwaway instance, 2026-12-24)

Toggle ON (`POST /Plugins/{id}/Configuration` with `HideStockHomeRows=true` → 204):
- `GET /Branding/Css` returned the full marker block; `branding.xml` persisted it
  (`>` XML-escaped as `&gt;` inside `<CustomCss>`); `SplashscreenEnabled=false`
  preserved across the read-modify-write.
- Log: `[Watchwise] plugin configuration update: hide-stock-rows enabled in the
  branding CSS (471 bytes total).`
- Restart: block survived (persisted config, served again); startup convergence was a
  strict no-op (already in sync → `branding.xml` mtime unchanged, no rewrite).
- Toggle OFF: CSS empty, `branding.xml` `<CustomCss />`, served config back to all
  defaults; log line "...removed in the branding CSS (0 bytes total)."
- `GET /Watchwise/BrandingSnippet.css` serves the canonical block byte-identically
  (anonymous, `text/css`); `GET /Watchwise/widget.js` carries the
  `watchwise-rows-active` class toggling.
- `scripts/injection/delivery_matrix.py --only floor --no-deploy`: PASS after the
  branding work — injection chain untouched (DirectPatch floor, block present in
  served and on-disk `index.html`).

## Deploy lesson: never `cp` over a mapped plugin dll in place

Overwriting `/config/plugins/Watchwise/Jellyfin.Plugin.Watchwise.dll` with `cp` while
the server process has it mapped made the OLD process throw a harmless
`BadImageFormatException: Bad IL range` during its `StopAsync` shutdown (the mapped
image changed underneath it). The new process started fine. Fix: `rm` the old dll,
then `cp` the new one, then restart — the mapped old file stays valid until the
process exits.
