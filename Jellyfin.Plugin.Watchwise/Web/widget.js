/*
 * Watchwise tracer widget (ticket #4 / issue #4).
 *
 * Renders ONE hardcoded "For You" Row above Jellyfin's stock home sections on
 * the 12 Modern layout. The plugin serves this file itself at
 * /Watchwise/widget.js (embedded resource, see Web/WidgetController.cs); the
 * direct index.html patch (scripts/injection/apply_patch.py) loads it with a
 * script tag. No community-plugin dependency for this path.
 *
 * Deliberately thin:
 * - Data comes from the plugin's stub endpoint /Watchwise/StubRows: a single
 *   hardcoded Row of placeholder items. Wiring the real /Watchwise/Rows API
 *   and the Engine into this widget is ticket #8.
 * - Placeholder tiles are text-only; real poster cards are ticket #8.
 *
 * DOM facts this relies on, verified against the jellyfin-web 12.4 bundles in
 * the validation container (see research notes modern-layout-dom.md):
 * - The Modern layout is a hybrid: the React shell (#reactRoot -> #indexPage)
 *   renders #homeTab > .sections (home-tsx chunk) and delegates to the legacy
 *   hometab controller, which calls homeSections.loadSections.
 * - loadSections fills .sections with ten <div class="verticalSection
 *   section{i}"> slots and adds the homeSectionsContainer class (chunk 65126).
 * - destroySections wipes the container's innerHTML on navigation, so the
 *   widget re-inserts idempotently via a MutationObserver on document.body.
 */
(function () {
    "use strict";

    var ROW_CLASS = "watchwiseRow"; // marker class: idempotency + styling hook
    var STUB_URL = "/Watchwise/StubRows"; // tracer data source (ticket #8: real API)
    var STYLE_ID = "watchwise-widget-style";

    // Fetched stub rows; null until the fetch resolves. tryInsert waits for it.
    var rows = null;

    // Minimal styling for the placeholder tiles only (ticket #4 has no
    // branding-CSS feature; real card styling arrives with ticket #8).
    function ensureStyle() {
        if (document.getElementById(STYLE_ID)) {
            return;
        }
        var style = document.createElement("style");
        style.id = STYLE_ID;
        style.textContent =
            ".watchwiseItems{display:flex;gap:10px;overflow-x:auto;padding:8px 10px}" +
            ".watchwiseTile{flex:0 0 120px;display:flex;align-items:flex-end;padding:8px;" +
            "border:1px solid rgba(255,255,255,.15);border-radius:4px;background:rgba(255,255,255,.05);" +
            "color:rgba(255,255,255,.7);font-size:.8em;min-height:120px}";
        document.head.appendChild(style);
    }

    // One placeholder tile per candidate name.
    function buildTile(name) {
        var tile = document.createElement("div");
        tile.className = "watchwiseTile";
        tile.textContent = name;
        return tile;
    }

    // Builds one Row as a native-looking verticalSection: the stock title
    // markup (sectionTitleContainer/sectionTitle classes, chunk 65126) with a
    // Watchwise items strip below it.
    function buildRow(row) {
        var section = document.createElement("div");
        section.className = "verticalSection " + ROW_CLASS;

        var titleContainer = document.createElement("div");
        titleContainer.className = "sectionTitleContainer sectionTitleContainer-cards padded-left";
        var title = document.createElement("h2");
        title.className = "sectionTitle sectionTitle-cards";
        title.textContent = row.Heading;
        titleContainer.appendChild(title);
        section.appendChild(titleContainer);

        var items = document.createElement("div");
        items.className = "watchwiseItems";
        (row.Candidates || []).forEach(function (candidate) {
            items.appendChild(buildTile(candidate.Name));
        });
        section.appendChild(items);
        return section;
    }

    // Idempotent insert: adds the Row(s) as the first children of the home
    // tab's sections container, above the stock .verticalSection slots.
    // Returns true once the Row is present (or data is still pending).
    function tryInsert() {
        if (rows === null) {
            return false;
        }
        var container = document.querySelector("#homeTab .sections.homeSectionsContainer");
        if (!container) {
            return false;
        }
        if (container.querySelector("." + ROW_CLASS)) {
            return true; // already inserted for this render pass
        }
        if (!container.querySelector(".verticalSection")) {
            return false; // stock sections not rendered yet; wait for a mutation
        }
        ensureStyle();
        rows.forEach(function (row) {
            container.insertBefore(buildRow(row), container.firstChild);
        });
        return true;
    }

    fetch(STUB_URL)
        .then(function (response) {
            if (!response.ok) {
                throw new Error("stub endpoint returned " + response.status);
            }
            return response.json();
        })
        .then(function (data) {
            rows = data;
            tryInsert();
        })
        .catch(function (error) {
            console.error("Watchwise widget: could not load " + STUB_URL, error);
        });

    // SPA navigation re-renders (or wipes) the sections container; re-insert
    // on every DOM change. The handler is two querySelectors, so the observer
    // is cheap enough to keep for the page lifetime.
    new MutationObserver(tryInsert).observe(document.body, { childList: true, subtree: true });
})();
