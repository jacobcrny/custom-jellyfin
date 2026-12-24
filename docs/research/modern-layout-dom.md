# jellyfin-web v12.4 Modern Layout — home-screen DOM & injection anchors

Sources (fetched via `gh api` at tag `v12.4` unless noted):
- `src/apps/modern/routes/home.tsx`
- `src/apps/legacy/controllers/hometab.js`
- `src/components/homesections/homesections.js`
- `src/components/homesections/sections/nextUp.ts`
- `src/constants/homeSectionType.ts`
- `src/apps/modern/routes/asyncRoutes/user.ts`, `src/apps/modern/routes/routes.tsx`
- Comparison: `v10.11.11` `src/controllers/home.html`, `src/components/homesections/homesections.js`

## Architecture: Modern is a hybrid, not a rewrite

Jellyfin 12's "Modern" app (React, `src/apps/modern`) does **not** re-render the home
screen in React. Flow:

1. `src/apps/modern/routes/asyncRoutes/user.ts` maps route `home` → `AppType.Modern`
   (alongside `homevideos`, `livetv`, `movies`, `music`, `books`, `boxsets`, `playlists`,
   `mixed`, `search`, …).
2. `src/apps/modern/routes/home.tsx` (React `Home` component) renders a shell containing
   `.sections` divs and **delegates to the legacy `hometab` controller** for actual
   section rendering.
3. `src/apps/legacy/controllers/hometab.js` finds `view.querySelector('.sections')` and
   calls `homeSections.loadSections(...)`.
4. `src/components/homesections/homesections.js` builds the DOM by **string
   concatenation** and assigns via `innerHTML`.

Implication for Watchwise: the injection target DOM is the same vanilla-DOM structure in
10.11 and 12.4 — one set of selectors works for both. Confidence: **high** (verified in
both trees; file lists identical for homesections).

## Concrete DOM structure (v12.4)

### Page shell (`src/controllers/home.html`, unchanged 10.11→12.4)

```html
<div id="indexPage" ... class="page homePage libraryPage allLibraryPage backdropPage pageWithAbsoluteTabs withTabs">
  <div class="tabContent pageTabContent" id="homeTab" data-index="0">
    <div class="sections"></div>          <!-- home tab -->
  </div>
  <div class="tabContent pageTabContent" id="favoritesTab" data-index="1">
    <div class="sections"></div>          <!-- favorites tab -->
  </div>
</div>
```

### Sections container (`homesections.js`, `loadSections`)

- Container element gets class **`homeSectionsContainer`** (added via
  `elem.classList.add('homeSectionsContainer')`, line ~75).
- Inside, one div per section slot:
  `<div class="verticalSection section{i}"></div>` where `i` = 0..9
  (`MAX_SECTIONS = 10`; TV layout gets `MAX_SECTIONS_TV = 11`).
- Each section loader targets its slot via `page.querySelector('.section' + index)`
  (`loadSection`, line ~142) and fills `elem.innerHTML`.
- No-library state: `<div class="centerMessage padded-left padded-right">…</div>`.

### Section slot semantics (`src/constants/homeSectionType.ts`)

`HomeSectionType` enum: `none | smalllibrarytiles | librarybuttons | activerecordings |
resume | resumeaudio | latestmedia | nextup | livetv | resumebook`.
Server defaults (`DEFAULT_SECTIONS`, mirrors
`Jellyfin.Api/Controllers/DisplayPreferencesController.cs`): smalllibrarytiles, resume,
resumeaudio, resumebook, livetv, nextup, latestmedia, none×3.
User overrides stored per `homesection{i}` in user display preferences
(`userSettings.get('homesection' + i)`).

### Row/card markup inside a section (`sections/nextUp.ts` example)

- Title block: `<div class="sectionTitleContainer sectionTitleContainer-cards padded-left">`
  with `<h2 class="sectionTitle sectionTitle-cards">` and optional
  `<a is="emby-linkbutton" ... class="button-flat button-flat-mini sectionTitleTextButton">`.
- Cards: produced by shared `cardBuilder.getCardsHtml({ items, ..., context: 'home',
  showTitle, showParentTitle, overlayPlayButton, lazy, ... })` → standard
  `emby-itemscontainer` card markup (`.card` / `.cardContent` / `.cardText_*` classes —
  these are long-standing Jellyfin classes; **confidence medium**, verify against rendered
  DOM on a live 12.4 instance).
- Items are fetched client-side via ApiClient (`Items` query with `nextUpDateCutoff` etc.)
  — rows are hydrated asynchronously after initial render.

## Injection strategy for Watchwise rows

1. **Anchor**: after `homeSectionsContainer` exists, append a custom
   `<div class="verticalSection watchwiseRow">…</div>` — either at a chosen index or
   after a known section (e.g. after `.section1` ≈ Resume). Insertion via
   `container.insertBefore(node, referenceNode)` keeps layout classes intact.
2. **Hydration**: fetch Watchwise API (per-user scoped, see
   `jellyfin-12-plugin-api.md`) and render cards yourself, or reuse
   `cardBuilder.getCardsHtml` if reachable from injected script context (it is bundled —
   **confidence low** that globals are exposed; plan for self-rendered card HTML).
3. **Re-scan triggers**: SPA navigation replaces `.sections` content; `hometab.onResume`
   re-runs `homeSections.resume` when sections were already rendered. Watch for:
   - `settingschange` event on `.sections` (hometab listens to it, line ~14)
   - router/navigation events (`appRouter` — internal module; prefer a `MutationObserver`
     on `#indexPage` or polling with idempotent insert)
   - `emby-tabs` tab switches (home vs favorites both have `.sections`)
   Confidence on exact event names for navigation: **medium** — empirical verification
   required (inspect `Events`/`appRouter` usage in a live session).
4. **TV layout**: 11 slots; a custom row shifts nothing if appended at the end, but
   inserting mid-list changes `section{i}` indices of later slots — loaders already
   captured their element references, so post-render insertion is safe; pre-render
   insertion is not.

## Version comparison 10.11 → 12.4

| Aspect | 10.11.11 | 12.4 | Same? |
|---|---|---|---|
| `home.html` shell (`.sections` divs) | yes | yes | ✅ identical |
| `homesections.js` string-concat rendering | yes | yes | ✅ same mechanism |
| `section{i}` / `verticalSection` classes | yes | yes | ✅ |
| Section loader modules (`sections/*.ts`) | same 8 modules | same 8 modules | ✅ |
| HomeSectionType constants location | `src/types/homeSectionType.ts` | `src/constants/homeSectionType.ts` | path moved (irrelevant to DOM) |
| React "Modern" layer | none | `src/apps/modern` shell wrapping legacy controllers | new, but doesn't change section DOM |

## Selector confidence table (verify empirically on live 12.4)

| Selector | Purpose | Confidence |
|---|---|---|
| `#homeTab .sections` | home tab sections container | high |
| `.homeSectionsContainer` | rendered sections wrapper | high |
| `.verticalSection.section0` … `.section9` | individual section slots | high |
| `.sectionTitle`, `.sectionTitleContainer-cards` | row title markup | high |
| `.card`, `.cardContent`, `.cardTitle` | card markup (via cardBuilder) | medium |
| `settingschange` event on `.sections` | re-render signal | medium |
| React app root / router events | SPA navigation hooks | low — prefer MutationObserver |

## Pitfalls

- `hometab` caches `sectionsRendered`; on resume it calls `homeSections.resume` which
  only refreshes sections that stored a `resume` callback — custom rows must implement
  their own refresh or be rebuilt.
- Favorites tab (`#favoritesTab`) has its own `.sections` — decide explicitly whether
  Watchwise rows appear there (default: no).
- Do not rely on `section{i}` index for identity across user preference changes
  (users reorder sections via display preferences; `homesection{i}` settings can remap).

## Empirical verification (ticket #4 tracer, 2026-12-24, live 12.4.0 container)

Verified against the actual jellyfin-web 12.4 bundles shipped in the validation
container (`/jellyfin/jellyfin-web/`), not just the v12.4 source tree:

| Fact | Evidence | Confidence |
|---|---|---|
| `index.html` is a minimal single-line React shell (`#reactRoot`), contains `</body>`, writable in-container | direct inspection | high |
| Default layout for browsers is **Modern** (`getDefaultLayout()` returns Modern unless NativeShell present) | bundle inspection | high |
| React shell renders `<div id="homeTab" class="tabContent pageTabContent" data-index="0"><div class="sections"></div></div>` (+ `#favoritesTab`) inside `#indexPage` | `home-tsx.25a4fd1c984aa5b76be0.chunk.js` | high |
| `loadSections` fills `.sections` with ten `<div class="verticalSection section{i}">` (desktop) and adds `homeSectionsContainer` | `65126.1932a6d52e2f813f2205.chunk.js` | high |
| hometab controller: `view.querySelector(".sections")`, `settingschange` → `onResume({refresh:true})`, `destroySections` wipes `innerHTML` | `hometab.0ec3d9a22cad691c217e.chunk.js` | high |
| Row title markup `sectionTitleContainer sectionTitleContainer-cards padded-left` + `h2.sectionTitle.sectionTitle-cards` | bundle inspection | high |

**Confirmed insertion point** (used by `Jellyfin.Plugin.Watchwise/Web/widget.js`):

```js
document.querySelector("#homeTab .sections.homeSectionsContainer")
// insert Row as first child → renders ABOVE stock .section0:
container.insertBefore(rowNode, container.firstChild);
```

Gates before inserting: container exists, it has at least one `.verticalSection`
child (stock sections rendered), and no `.watchwiseRow` marker present yet
(idempotency). Re-insertion trigger: `MutationObserver` on `document.body`
(`{childList, subtree}`) — necessary because `destroySections` wipes the
container's `innerHTML` on SPA navigation (verified in the hometab chunk).
The `settingschange` event path was NOT needed and remains unverified — the
observer covers it.

Implication for ticket #8: the structural anchors above are now empirically
confirmed (high confidence). Still unverified: `.card`/`cardBuilder` card
markup (medium) and exact navigation event names (low) — ticket #8 should keep
self-rendered tiles or verify cards empirically, and keep the MutationObserver
re-insert strategy.
