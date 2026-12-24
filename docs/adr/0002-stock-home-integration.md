# Integrate with the stock home screen: hide by heading match, reuse stock card markup

v0.2.0 asks for two stock-home changes: drop the "My Media" stock section (the top tabs already reach those items), and make Watchwise **Cards** visually indistinguishable from stock cards. jellyfin-web v12.4 facts that shape the decision: home-section slots are generic (`verticalSection section0..9`, user-reorderable) — the only stable identity is the rendered heading text; stock card styling and click/play handling live in jellyfin-web's own classes and its per-`emby-itemscontainer` click delegation, not in global handlers.

Decision — three parts:

1. **Selective hiding by heading match.** The widget watches the home sections container and hides any stock section whose heading text matches an admin-configured list (default `["My Media"]`), re-applying after Jellyfin re-renders (MutationObserver). The list ships to the widget with the Rows payload. Precedence: the list applies unconditionally — the existing `HideStockHomeRows` all-hide toggle does not gate it; when the toggle is on, its branding CSS (`display:none !important` on every stock section while the band is active) wins visually, but the list still hides its matches, including on cold start before the band renders.
2. **Card parity by markup reuse.** Watchwise rows render cards with jellyfin-web's own card markup (`cardBox > cardScalable > cardPadder-{shape}` + `cardContent`, `<a href>` with stock `data-action`/`data-*` attributes) inside an `<emby-itemscontainer>`, so stock CSS and the native delegated click/play handling apply: portrait cards for movies/series (the Recently Added movie/TV treatment — title + year, parent title for series, play overlay), movies play directly, series play their next episode. The widget's own handlers (body click → detail page via hash navigation) remain as a fallback.
3. **Drift policy — feature-detect.** At runtime the widget probes for the known stock card classes; if they are absent (a future jellyfin-web renamed or removed them), it falls back to the widget's built-in card styling and logs a warning for the admin, so the home never degrades to unstyled tiles.

## Considered Options

- CSS-only selective hiding via section-slot selectors: rejected — slots are generic and user-reorderable; there is no stable selector, so hiding would be order-dependent and break on reordering.
- Built-in per-user home-section picker (set the My Media slot to `none`): rejected as the mechanism — it is per-user opt-in (new users still see My Media) and outside our control; it remains available as a user-level complement.
- Replicating stock card geometry in widget CSS: rejected — custom geometry drifts every time jellyfin-web restyles cards; markup reuse inherits Jellyfin's own changes instead (owner's explicit preference).
- No drift fallback (purest coupling): rejected — a jellyfin-web upgrade would leave the home with unstyled tiles until the plugin ships an update.

## Consequences

- Heading matching is locale-sensitive: it matches rendered heading text, so a non-en-US server needs the localized strings in the configured list (the configurable list is the escape hatch).
- The widget now depends on jellyfin-web's card internals (classes, `data-*` attribute contract, `emby-itemscontainer` registration). Feature detection plus the built-in fallback bounds the blast radius; the dependency is still the accepted cost of parity (same fragility class ADR-0001 already accepts).
- Hiding must be re-applied after every Jellyfin re-render of the home sections; a one-shot pass would leave My Media visible after client-side navigation.
- Play semantics become stock's (direct play for movies, next-episode for series) — a behavior change from v0.1.0, where every card only opened the detail page.
- The hide list travels with the Rows payload; no new endpoint, no extra round trip for the widget.
