# Replace collection-based recommendations with a server API and injected rows

v1–v3 of `netflix-for-jellyfin` expressed per-user recommendations as Jellyfin **Collection** (BoxSet) items — "{User} — Because You Watched {SeedTitle}" collections plus rule-based category collections. That forced a provenance registry, poster materialization, and cleanup machinery to manage artifacts that should not exist, polluted library views (N users × M seeds = collection explosion), expanded series into every episode inside collections, and could not carry real row semantics (heading, ordering, per-user visibility). v2 decides: recommendations are computed server-side by the plugin and exposed through its own REST API; a widget injected into the web client renders them as ordinary home **Rows** of real items. Jellyfin's Collection feature is not used at all.

## Considered Options

- Keep Collections/BoxSets: rejected — library pollution, artifact-management overhead, and row semantics limited to collection naming.
- Pure client-side computation (no server plugin, JS in the browser against the Jellyfin API): rejected — per-device scoring cost, no caching or scheduled refresh, weak on large libraries.
- Fully custom client: rejected — unnecessary for the agreed web-family-only scope; injection reaches browsers, the PWA, and the official mobile apps.

## Consequences

- The widget depends on jellyfin-web's DOM (the Jellyfin 12 "Modern" layout); a web-client update can break row rendering until the plugin adapts. This fragility is the accepted cost of staying on a stock image.
- Widget delivery uses a fallback chain: File Transformation (if installed) → JavaScript Injector's snippet-registration service (if installed) → direct `index.html` patching re-applied on every server start.
- The plugin's API must query the library **as the requesting user**, so library access and parental controls apply for free; recommendations are strictly per-user (no household blending in v1).
- Series render as themselves in Rows; episode-level grouping was a v1 artifact and is not carried over.