# Injection helpers — JavaScript Injector & File Transformation on Jellyfin 12

Sources (fetched via `gh api`, default branches unless noted):
- `n00bcodr/Jellyfin-JavaScript-Injector` (repo name ≠ plugin name; ships as
  **"Jellyfin Enhanced"**, catalog GUID `f69e946a-4b3c-4e9a-8f0a-8d7c1b2c4d9b`)
- `IAmParadox27/jellyfin-plugin-file-transformation` (branches `main`, `v12`,
  `feat/custom-registrations`)
- Issues: JSI #2/#4/#5/#11/#12/#13; FT #10/#12/#84/#85/#86/#91/#92/#93/#94
- Catalogs: `n00bcodr/jellyfin-plugins/manifest.json`,
  `https://www.iamparadox.dev/jellyfin/plugins/manifest.json`

## JavaScript Injector (JSI) — preferred injection channel

### Public interface (reflection target)

`Jellyfin.Plugin.JavaScriptInjector/PluginInterface.cs`:

```csharp
public static bool RegisterScript(JObject payload)
```

- Throws `InvalidOperationException` if `Plugin.Instance == null`; `ArgumentException` on
  missing/invalid fields. Designed to be called **via reflection** (same pattern as FT),
  because Watchwise cannot reference JSI directly (separate load contexts).
- Payload model `Model/JavaScriptRegistrationPayload.cs` (JsonPropertyName keys):
  `id`, `name`, `script` (inline JS), `src` (optional URL, used instead of `script`),
  `module` (bool → `type="module"`), `enabled` (default true),
  `requiresAuthentication` (default false), `pluginId`, `pluginName`, `pluginVersion`.

### Service interface (if ever referenced directly — don't)

`Services/IJavaScriptRegistrationService.cs`: `bool RegisterScript(payload)`,
`bool UnregisterScript(string scriptId)`, plus unregister-by-plugin-id (returns count).

### How injection actually happens (v4.x)

`Services/ScriptInjectionStartupFilter.cs` — an ASP.NET Core `IStartupFilter`-registered
middleware that rewrites the **response body** of jellyfin-web's `index.html` at request
time. Explicitly documented in-source as replacing the former File Transformation
dependency: "uses only standard ASP.NET Core hosting APIs, so it works unmodified on both
Jellyfin 10.11 and Jellyfin 12, and never writes to the web folder on disk — avoiding the
permission issues that plagued the old on-disk index.html rewrite on Docker installs."
Behavior: only touches web index.html; idempotent (no-op if loader block already present,
e.g. legacy on-disk write); defensive (errors logged, original content served).

`Helpers/TransformationPatches.cs` + `Helpers/JavascriptHelper.cs`:
- Injection block wrapped in `<!-- BEGIN/END JavaScript Injector Plugin -->` comments,
  inserted before `</body>` (string replace; if no `</body>`, content unchanged).
- Block contains: `<script defer src="../JavaScriptInjector/public.js?v={ticks}">`
  (cache-busted) + an inline poller (300 ms interval) that waits for
  `window.ApiClient.getCurrentUserId()` then fetches
  `JavaScriptInjector/private.js` via `ApiClient.fetch` (authenticated) and appends it
  as a script element. **Public scripts run pre-auth (login page); private scripts run
  post-auth** — Watchwise rows belong in the *private* channel (`requiresAuthentication: true`).

`Services/StartupService.cs`: on startup, removes any legacy on-disk injection block
(regex between the BEGIN/END comments) from index.html; historically also had
`RegisterFileTransformation()` via `AssemblyLoadContext` matching `.FileTransformation`
(legacy path, now superseded by the middleware).

### Build/compat facts

- csproj dual-targets: `net10.0` + `JellyfinVersion 12.0.0-rc5` **and** `net9.0` +
  `JellyfinVersion 10.11.0` (MSBuild conditionals). Manifest publishes alternating
  `targetAbi` entries `12.0.0.0` / `10.11.0.0`. Latest release `4.2.0.0` (2026-12-06).
- Runtime detection of "is JSI installed": scan loaded assemblies for
  `Jellyfin.Plugin.JavaScriptInjector` (namespace is stable) rather than plugin GUID.

## File Transformation (FT) — fallback channel

### Public interface (reflection target)

`src/Jellyfin.Plugin.FileTransformation/PluginInterface.cs`:

```csharp
public static void RegisterTransformation(JObject payload)
```

- Payload (`Models/TransformationRegistrationPayload.cs`, per README example):
  `id` (Guid string), `fileNamePattern` (**regex** matched against web file paths),
  `callbackAssembly` (`GetType().Assembly.FullName`), `callbackClass`, `callbackMethod`.
- Callback contract: receives an object with `contents` (string), returns transformed
  string. Watchwise pattern: `fileNamePattern: "index\\.html"`, callback injects a
  `<script src="/Watchwise/rows.js">` (or inline bootstrap) before `</body>`.
- **Important in-source note**: `PluginInterface` resolves `IWebFileTransformationWriteService`,
  `ILogger`, `IServerApplicationHost` **eagerly at registration time** because the plugin's
  captured `ServiceProvider` is scoped and disposed after startup — lazy resolution inside
  the callback causes `ObjectDisposedException` on every subsequent request. Watchwise's
  FT callback must not resolve scoped services lazily either.

### Middleware

`Infrastructure/FileTransformationMiddleware.cs` rewrites matching web assets at request
time (same request-time model as JSI's filter). Known open issues that matter for
Watchwise:

- **FT #86**: custom rule ignored when another plugin's `index.html` pattern also matches
  the file — pattern collisions between plugins are real; use a narrow regex and check
  logs.
- **FT #91/#93/#94 (open)**: HEAD metadata, range handling, and cache validators do not
  describe transformed content — browsers may serve stale/cached index.html; mitigate
  with cache-busting query params on injected assets.
- **FT #10 (open)**: "Unable to start Jellyfin with plugin installed" — always test FT
  path on a throwaway instance.
- **FT #84/#85 (Jellyfin 12 install failures)**: manifest `targetAbi` mismatch made FT
  unavailable on Jellyfin 12.0 until fixed (#92 "Target ABI update to 12.2", closed).
  FT now ships per-ABI assets: `Release-10.11.11.zip`, `Release-12.0.0.zip` …
  `Release-12.4.0.zip` (release 3.0.3.0). `v12` branch csproj: `JellyfinVersion 12.0.0`,
  net10.0.

## The "10.11 FT blocks injection on 12" pitfall

Verified facts:
1. FT plugin builds are **ABI-specific**; a manifest entry targeting `10.11.x` will not
   install on Jellyfin 12 (FT #85, closed; fix = per-ABI manifest entries + `v12` branch).
2. JSI **dropped** its FT dependency entirely (in-source comment in
   `ScriptInjectionStartupFilter.cs`) due to Docker permission failures from on-disk
   index.html rewrites and cross-version breakage.
3. JSI issue **#13** (closed): on 10.11.8, FT registration *succeeded* ("Successfully
   registered JavaScript Injector with the File Transformation plugin") but no script tag
   was injected — silent no-op failure mode when the loader chain breaks.
4. JSI issues #4/#12: "Non-functional on 10.11.0-RC5" / "Injection not working on
   10.11.6" (closed) — historical instability of the FT-based path on 10.11 pre-releases.

Confidence on the precise mechanism of #13 (cache vs middleware ordering): **medium** —
the issue thread shows registration success but no injection; treat "FT present ≠
injection works" as the operational lesson.

## Watchwise delivery fallback chain (custom-jellyfin ADR-0001)

1. **File Transformation** — register `index\.html` transformation; serves the bootstrap
   script.
2. **JavaScript Injector snippet service** — `PluginInterface.RegisterScript` via
   reflection; private/authenticated channel for row rendering.
3. **Direct index.html patch** — last resort: write/patch `index.html` on disk and
   re-apply on server start (mirrors JSI's legacy StartupService approach; has Docker
   permission pitfalls — only when 1 and 2 unavailable).

Detection order at runtime: probe loaded assemblies for
`Jellyfin.Plugin.FileTransformation` then `Jellyfin.Plugin.JavaScriptInjector`
(namespace match via `AppDomain.CurrentDomain.GetAssemblies()` /
`AssemblyLoadContext.All`), else fall through. Log which channel was used; if none,
expose status in the Watchwise settings page.

## JSI/FT payload assembly sketch (Watchwise side)

```csharp
// reflection: find assembly, invoke static RegisterScript(JObject)
var payload = new JObject {
  ["id"] = "watchwise-rows",
  ["name"] = "Watchwise Rows",
  ["src"] = "/web/configurationpage?..." /* or script inline */,
  ["module"] = false,
  ["enabled"] = true,
  ["requiresAuthentication"] = true,   // private channel: post-login
  ["pluginId"] = "<watchwise-guid>",
  ["pluginName"] = "Watchwise",
  ["pluginVersion"] = "2.0.0.0",
};
```

Note: `src` URLs are relative to the web root served by Jellyfin; a Watchwise-embedded
static asset (embedded resource route via controller) is the cleanest source.
