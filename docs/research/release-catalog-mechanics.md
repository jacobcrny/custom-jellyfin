# Release & catalog mechanics (ticket #12)

Learned while building the release workflow (mirroring jacobcrny/netflix-for-jellyfin v3's pattern).

## Release pipeline shape (v3 pattern, proven)

- Trigger: tag push `v*.*.*`; `permissions: contents: write`.
- `dotnet publish` the plugin csproj → `artifacts/publish`; the zip ships the
  **dll alone** — Web/widget.js and Configuration/configPage.html are
  EmbeddedResources served from the assembly (WidgetController), so nothing
  else is needed at runtime. v3's released zip (`netflix-categories_3.1.0.zip`)
  contains exactly one file at the zip root; ours matches
  (`watchwise_0.1.0.zip` → `Jellyfin.Plugin.Watchwise.dll`).
- Target ABI is derived, not hardcoded: a file-based .NET 10 app
  (`.github/scripts/derive_target_abi.cs`, run via `dotnet run file.cs -- args`)
  reads `obj/project.assets.json`, resolves Jellyfin.Controller's compile
  assembly, prints its assembly version. For our csproj: **12.4.0.0**.
- Manifest versions[] entry shape: `version` (four-part: tag `v0.1.0` →
  `0.1.0.0`), `changelog`, `targetAbi`, `sourceUrl`
  (`https://github.com/<repo>/releases/download/v<ver>/<zip>`), `checksum`
  (md5 of the zip), `timestamp` (ISO-8601 Z). `build.yaml`'s `targetAbi` is
  rewritten in the same step so the two metadata files cannot drift.
- The metadata commit carries the rewritten files across the branch switch to
  the default branch (save aside → `git checkout --` → fetch/checkout default
  → restore → commit → push); default branch here is **master**, `main` kept
  as fallback.

## Catalog reachability facts (2026-12-24)

- Owner catalog URL pattern = raw manifest on the default branch:
  `https://raw.githubusercontent.com/<owner>/<repo>/<branch>/manifest.json`.
  v3's (`.../netflix-for-jellyfin/main/manifest.json`) serves 200 anonymously —
  that repo is public.
- `jacobcrny/custom-jellyfin` is **private**: anonymous raw fetches 404 (not
  403) on every branch; token-authenticated fetches work. The catalog entry
  becomes anonymously reachable only when the repo is public (owner decision)
  AND a release's versions[] entry exists on the fetched branch.
- Remote `master` is stale (only GLOSSARY.md, README.md, assets, docs — no
  manifest.json/build.yaml); the project lives on `watchwise-v2`. The release
  workflow's first metadata commit will create manifest.json + build.yaml on
  master as new files (git add handles new files fine).
- raw.githubusercontent.com serves any branch/ref, not just the default one;
  unpushed branches 404.

## Actions runtimes (Node deprecation cleanup)

- `actions/checkout@v4`, `actions/setup-dotnet@v4`,
  `softprops/action-gh-release@v2` run on the deprecated Node.js 20 runtime.
- Node 24 majors: checkout v5+ (current v7), setup-dotnet v5+ (current v6),
  action-gh-release v3+ (current v3.1.0). Bumped build.yml + release.yml
  accordingly (release.yml uses action-gh-release@v3 — same inputs,
  `files` + `generate_release_notes`).

## C# gotcha

- CS0067 ("event is never used") is NOT silenced by an external `+=`
  subscription — the compiler only counts the event being raised in the
  declaring type (verified with a minimal file-based app). For interface-
  required events on a test fake, the fix is to mirror the real server's
  raise points: `BaseConfigurationManager.SaveConfiguration(key, obj)` fires
  `NamedConfigurationUpdating` before the write and `NamedConfigurationUpdated`
  after; the parameterless `SaveConfiguration()` fires `ConfigurationUpdated`.