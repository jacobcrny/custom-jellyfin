<img src="assets/icon.svg" width="64" height="64" alt="">

# Watchwise

Personalized per-user rows on the Jellyfin 12 home screen: a **For You** row ranked by your Taste profile, plus **Because You Watched** rows anchored to recent viewing. Computed server-side by a self-contained plugin, rendered for web-family clients (browser, PWA, official Android/iOS apps). No Jellyfin Collections — real items, real posters, real detail pages.

Replaces `netflix-for-jellyfin` v3 (fresh plugin GUID, clean config slate). Library-only v1: no external metadata services, no request flow.

- Vocabulary: [GLOSSARY.md](GLOSSARY.md)
- Architecture decision: [ADR-0001 — replace collection-based recommendations with a server API and injected rows](docs/adr/0001-replace-collections-with-api-and-injected-rows.md)
- Spec: tracked in this repo's issues (`ready-for-agent`)

## Branding: hide the stock home sections

Jellyfin's stock home sections can clash with the Watchwise rows. The plugin
offers an opt-in toggle — **Hide Jellyfin's stock home sections while the
Watchwise band renders rows** — on its dashboard config page (default: off).
Saving the page applies a marker-delimited snippet to the server's branding
CSS (Dashboard → General → Branding, "Custom CSS"); turning the toggle off
removes only that snippet, and your own CSS outside the markers is never
touched. The snippet hides the stock sections only while the widget renders at
least one row, so an empty or logged-out home never goes blank. Prefer to
manage it by hand? The same snippet is served at
`GET /Watchwise/BrandingSnippet.css` for manual copying.

> Status: implementation complete on the watchwise-v2 branch; pending release tag cut.
