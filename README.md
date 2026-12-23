<img src="assets/icon.svg" width="64" height="64" alt="">

# Watchwise

Personalized per-user rows on the Jellyfin 12 home screen: a **For You** row ranked by your taste profile, plus **Because You Watched** rows anchored to recent viewing. Computed server-side by a self-contained plugin, rendered for web-family clients (browser, PWA, official Android/iOS apps). No Jellyfin Collections — real items, real posters, real detail pages.

Replaces `netflix-for-jellyfin` v3 (fresh plugin GUID, clean config slate). Library-only v1: no external metadata services, no request flow.

- Vocabulary: [GLOSSARY.md](GLOSSARY.md)
- Architecture decision: [ADR-0001 — replace collection-based recommendations with a server API and injected rows](docs/adr/0001-replace-collections-with-api-and-injected-rows.md)
- Spec: tracked in this repo's issues (`ready-for-agent`)

> Status: design locked via grilling + UI prototype; implementation not started.
