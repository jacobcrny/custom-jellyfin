/*
 * Watchwise home-screen widget (ticket #8 / issue #8).
 *
 * Renders the Watchwise band above Jellyfin's stock home sections on the
 * 12 Modern layout, following the home prototype's variant C
 * (prototype/home-layout branch): a hero banner for the #1 For You pick
 * with Play/Watchlist actions, plus compact rails for the remaining For
 * You candidates and for every Because You Watched Row.
 *
 * Delivery: the plugin serves this file at /Watchwise/widget.js (embedded
 * resource, see Web/WidgetController.cs); the File Transformation,
 * JavaScript Injector, and direct index.html patch paths all load this one
 * byte-identical file, so behavior is the same on every path.
 *
 * Auth: jellyfin-web persists credentials in localStorage under
 * "jellyfin_credentials" ({Servers:[{Id,UserId,AccessToken,
 * DateLastAccessed,...}]}). The widget picks the most recently accessed
 * entry carrying both a UserId and an AccessToken and fetches
 * /Watchwise/Rows with the MediaBrowser auth header (Token=<AccessToken>).
 * Logged out (no usable entry) or a 401 from Rows: render no band and no
 * marker element — the stock home stays untouched. A changed credential
 * fingerprint (login, logout, user switch) re-fetches.
 *
 * Navigation: cards and the hero's Open button navigate to the item's detail
 * page via location.hash "#/details?id={itemId}&serverId={serverId}" —
 * jellyfin-web's getRouteUrl routes Movie and Series alike through that
 * route. There is no inline playback: jellyfin-web exposes no global
 * player API, so the button lands on the detail page where playback starts
 * from there. Candidates are series-level, so a Series card opens the
 * series detail page, never an episode.
 *
 * Watchlist (v1): the hero button toggles the pick through the plugin's
 * /Watchwise/Watchlist endpoints (GET list, POST add, DELETE remove — all
 * per-user and idempotent). v1 renders no watchlist row; the toggle is
 * the whole feature.
 *
 * Card rendering (ticket #19 / ADR-0002): row cards render through the
 * stock portrait-card markup builder (stockCardMarkup, ticket #18) inside
 * the stock row container (<div is="emby-itemscontainer" class="itemsContainer
 * …">, contract note §3.3/§2.1), so cards inherit stock sizing, shape,
 * margins, radius, and hover. A runtime feature-detect probes the known
 * stock signals (the emby-itemscontainer definition is present in the
 * synchronous custom-element registry, OQ-1; the cardBox/cardScalable/
 * cardPadder-portrait classes are styled by the stock stylesheet, §4). If
 * the probe fails — a jellyfin-web upgrade changed the card contract — the
 * widget falls back to its built-in card styling (a §4-derived CSS subset)
 * and logs a warning for the admin, so the home never shows unstyled tiles.
 *
 * Click and play delegation (ticket #20): every card carries the play
 * overlay button (§1.6 mobile variant) plus the full delegation attribute
 * set (§5.2). On the stock path, clicks run through jellyfin-web's own
 * per-container delegation (contract note §2): the content anchor
 * navigates to the detail page and the play button starts playback
 * natively — movies directly, series through PlaybackManager's next-up
 * resolution (playbackmanager.js:1997-2023) — with no Watchwise playback
 * code. On the fallback path the widget owns the click:
 * resolveCardAction clones shortcuts.onClick (§2.2) and play/resume
 * degrades to detail-page navigation — no stock playback API is reachable
 * from the injected scope (OQ-2/§5.5), and the detail page is where
 * playback starts. data-action="none" controls never navigate
 * (shortcuts.js:415-418); unresolved clicks keep the body-click behavior
 * (any click on a card opens its detail page), so no dead clicks.
 *
 * Branding-CSS gating (issue #11): while the band renders at least one row,
 * the widget adds the class watchwise-rows-active to the sections container
 * and removes it whenever nothing renders (logged out, empty Rows, fetch
 * failure). The optional hide-stock-rows branding snippet scopes its hiding
 * rules under that class, so a cold start, a logged-out visitor, or a user
 * with both row toggles off never sees a blank home screen.
 *
 * Heading-match hiding (issue #17 / ADR-0002): stock sections whose rendered
 * heading matches the admin's hide list are hidden via a widget-owned class
 * (watchwise-section-hidden). The hide list rides with the Rows envelope
 * (HiddenHeadings), so hiding is not gated on rows being active — a cold
 * start still hides. Matching is heading-based (order-independent: slots are
 * generic and user-reorderable), normalised (trim, case-insensitive exact
 * match), and re-applied after Jellyfin re-renders via the same
 * MutationObserver. The hide-all toggle (HideStockHomeRows branding CSS)
 * wins visually when on.
 *
 * DOM facts this relies on, verified against the jellyfin-web 12.4 bundles
 * in the validation container (see docs/research/modern-layout-dom.md):
 * - The Modern layout is a hybrid: the React shell (#reactRoot -> #indexPage)
 *   renders #homeTab > .sections (home-tsx chunk) and delegates to the legacy
 *   hometab controller, which calls homeSections.loadSections.
 * - loadSections fills .sections with ten <div class="verticalSection
 *   section{i}"> slots and adds the homeSectionsContainer class (chunk 65126).
 * - destroySections wipes the container's innerHTML on navigation, so the
 *   widget re-inserts idempotently via a MutationObserver on document.body.
 * - Stock section headings render as .sectionTitle elements inside the slots
 *   (My Media: h2.sectionTitle; Recently Added: wrapped in a
 *   sectionTitleContainer) — the rendered heading is the only stable section
 *   identity, so heading-match hiding reads these elements (ADR-0002).
 */
(function () {
    "use strict";

    var ROW_CLASS = "watchwiseRow"; // marker class: idempotency + styling hook
    var ROWS_ACTIVE_CLASS = "watchwise-rows-active"; // container class while rows render (branding-CSS gating, issue #11)
    var HIDDEN_SECTION_CLASS = "watchwise-section-hidden"; // stock sections hidden by heading match (issue #17)
    var STYLE_ID = "watchwise-widget-style";
    var ROWS_URL = "/Watchwise/Rows";
    var WATCHLIST_URL = "/Watchwise/Watchlist";
    var FOR_YOU_HEADING = "For You";
    var CREDENTIALS_KEY = "jellyfin_credentials";

    // ---- widget state ----
    // rows: parsed Rows array from the last successful fetch; null when there
    //   is nothing to render (logged out, fetch failed, or never fetched).
    // hiddenHeadings: stock-section headings to hide from the last successful
    //   envelope; null while unknown (logged out, fetch failed, never fetched).
    //   The hide list rides with the envelope even when Rows is empty, so
    //   heading hiding is not gated on rows being active (issue #17).
    // fetchedFingerprint: credential fingerprint the cached rows belong to;
    //   a change (login, logout, user switch) triggers a re-fetch.
    // watchlist: the current user's watchlist item ids (strings) — the hero
    //   button's state.
    var rows = null;
    var hiddenHeadings = null;
    var fetchedFingerprint = null;
    var watchlist = [];

    // Reads the signed-in user's credentials from jellyfin-web's localStorage
    // persistence. Picks the most recently accessed server entry that carries
    // both a UserId and an AccessToken; null when logged out or the payload
    // is unreadable.
    function readCredentials() {
        var raw;
        try {
            raw = window.localStorage.getItem(CREDENTIALS_KEY);
        } catch (error) {
            return null;
        }
        if (!raw) {
            return null;
        }
        try {
            var servers = JSON.parse(raw).Servers;
            if (!Array.isArray(servers)) {
                return null;
            }
            var best = null;
            var bestAccessed = -1;
            servers.forEach(function (server) {
                if (!server || !server.UserId || !server.AccessToken) {
                    return;
                }
                var accessed = Date.parse(server.DateLastAccessed) || 0;
                if (accessed >= bestAccessed) {
                    bestAccessed = accessed;
                    best = server;
                }
            });
            return best;
        } catch (error) {
            return null;
        }
    }

    // Fingerprint of the current auth state: drives the re-fetch on login,
    // logout, and user switch. The token prefix keeps it short.
    function credentialFingerprint(cred) {
        if (!cred) {
            return null;
        }
        return cred.Id + "|" + cred.UserId + "|" + String(cred.AccessToken).slice(0, 8);
    }

    // The MediaBrowser auth header jellyfin-web's apiclient sends.
    function authHeader(cred) {
        return 'MediaBrowser Client="Watchwise Widget", Device="Watchwise Widget", DeviceId="watchwise-widget", Version="1.0.0.0", Token="' + cred.AccessToken + '"';
    }

    // The signed-in server's id, or "" when no credentials are readable.
    // Ticket #21 demo finding (AC-d): the Rows envelope's CandidateDto has
    // no ServerId, and the stock play branch bails silently on an empty
    // data-serverid (verified live: patching the attribute to the real id
    // made the band play click start playback). Contract §5.3 sources
    // ServerId "from the active server" — the credentials the widget
    // already reads are that source (openDetail uses the same cred.Id).
    function activeServerId() {
        var cred = readCredentials();
        return (cred && cred.Id) || "";
    }

    // Deterministic hue per title for the gradient fallback tiles (the
    // prototype's bg() helper): the same title always gets the same hue, and
    // different titles rarely collide.
    function hueFor(name) {
        var hash = 0;
        for (var i = 0; i < name.length; i++) {
            hash = (hash * 31 + name.charCodeAt(i)) % 360;
        }
        return hash;
    }

    function gradientFor(hue) {
        return "linear-gradient(160deg,hsl(" + hue + ",46%,32%),hsl(" + hue + ",52%,15%))";
    }

    // Parses the Rows endpoint's envelope (ticket #16/#17): the PascalCase
    // wire keys "Rows" and "HiddenHeadings" are pinned by RowsControllerTests.
    // Pure so the node harness (seam A2) can pin it; the fetch path treats a
    // throw as a load failure (no band, no hiding).
    function parseRowsEnvelope(text) {
        var data = JSON.parse(text);
        if (!data || typeof data !== "object" || !Array.isArray(data.Rows) || !Array.isArray(data.HiddenHeadings)) {
            throw new Error("Rows endpoint did not return the rows envelope");
        }
        return { rows: data.Rows, hiddenHeadings: data.HiddenHeadings };
    }

    // Normalises a heading for comparison (ticket #17): trim whitespace on
    // both sides, case-insensitive.
    function normalizeHeading(text) {
        return String(text == null ? "" : text).trim().toLowerCase();
    }

    // Pure heading-match logic (ticket #17 / ADR-0002): a stock section is
    // hidden when its rendered heading matches an entry on the admin's hide
    // list. Heading text is the only stable section identity — slots are
    // generic and user-reorderable — so matching is exact (never substring
    // or slot-position based), normalised case-insensitively.
    function headingMatches(hiddenHeadings, headingText) {
        var normalized = normalizeHeading(headingText);
        for (var i = 0; i < hiddenHeadings.length; i++) {
            if (normalizeHeading(hiddenHeadings[i]) === normalized) {
                return true;
            }
        }
        return false;
    }

    // Escape HTML special characters per jellyfin-web's escape-html set (§1.8):
    // " ' & < >
    function escapeHtml(text) {
        return String(text)
            .replace(/&/g, '&amp;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;');
    }

    // Ticket #18: stock portrait-card markup builder (pure apart from the
    // serverId fallback below). Emits the skeleton from
    // /tmp/opencode/watchwise-v020-card-contract.md §1.1 (lines 56-84) for
    // desktop web. The candidate carries Id, Kind ("Movie"|"Series"), Name,
    // and ServerId; the wire also carries Year and SortName (SPEC-F1
    // pipeline: CandidateDto via RowDtoMapper, nulls omitted). ParentTitle/
    // Image remain planned additions (§5.3).
    // Ticket #21 demo finding (AC-d): the envelope does not actually carry
    // ServerId — fall back to the signed-in server's id (activeServerId) so
    // data-serverid and the route href are never empty: an empty serverid
    // makes the stock play branch bail silently and breaks the detail route.
    function stockCardMarkup(candidate, index) {
        var serverId = candidate.ServerId || activeServerId();
        var itemId = candidate.Id || "";
        var kind = candidate.Kind || "Movie";
        var name = candidate.Name || "";
        // Contract §1.1 (cardBuilder.js:942-948, 988): the prefix is the
        // first 3 chars of SortName || Name, uppercased — SortName when the
        // wire carries it, Name otherwise.
        var prefix = ((candidate.SortName || name).substring(0, 3)).toUpperCase();
        var routeUrl = "#/details?id=" + escapeHtml(itemId) + "&amp;serverId=" + escapeHtml(serverId);
        var escapedName = escapeHtml(name);
        var escapedPrefix = escapeHtml(prefix);

        var html = '<div data-index="' + index + '"' +
            ' data-isfolder="false"' +
            ' data-serverid="' + escapeHtml(serverId) + '"' +
            ' data-id="' + escapeHtml(itemId) + '"' +
            ' data-type="' + escapeHtml(kind) + '"' +
            ' data-mediatype="Video"' +
            ' data-prefix="' + escapedPrefix + '"' +
            ' class="card portraitCard card-hoverable card-withuserdata">';

        html += '<div class="cardBox cardBox-bottompadded">';
        html += '<div class="cardScalable">';
        html += '<div class="cardPadder cardPadder-portrait"></div>';

        // Content anchor (§1.3, lines 136-141). The stock lazy-image contract
        // is `lazy` + data-src (cardBuilder.js:873); ticket #21 demo finding:
        // without data-src the post-insert hydrator below has nothing to load
        // and the poster area stays blank. The URL is the same endpoint the
        // hero backdrop path uses and the server serves without auth on open
        // instances (locked-down instances degrade via the error path in
        // fillLazyImageElement).
        html += '<a href="' + routeUrl + '"' +
            ' data-action="link"' +
            ' class="cardImageContainer coveredImage cardContent itemAction lazy"' +
            ' data-src="' + escapeHtml(itemImage(itemId, "Primary")) + '"' +
            ' aria-label="' + escapedName + '"' +
            ' role="img">';
        html += '</a>';

        // Play overlay button — ticket #20 deliverable 1, §1.6 mobile variant
        // (cardBuilder.js:828-843). Variant decision: stock home sections
        // pass overlayPlayButton:true for the movies/tvshows sections
        // (recentlyAdded.ts:92), and on mobile layouts that emits exactly this
        // button for Video items; the desktop hover-menu variant is rejected
        // because it requires playbackManager.canPlay() and UserData fields
        // the injected scope cannot reach or compute (§5.1, §5.2) and its
        // opacity-0-until-hover CSS is dead on touch. This button's CSS is
        // layout-independent (card.scss:458-466), and data-action="play"
        // resolves identically through the per-container delegation on both
        // layouts (§2.2): movies play directly, series resolve their next-up
        // episode natively via PlaybackManager (§2.3, playbackmanager.js:
        // 1997-2023) — no Watchwise playback code. Placement (§1.6, line 264):
        // inside cardScalable, after the anchor (cardBuilder.js:988 order).
        // Candidates are always Movie/Series Video items (never placeholder,
        // Virtual, or Person), so the stock emission gate (cardBuilder.js:841)
        // is always satisfied — the button is emitted unconditionally.
        html += '<button is="paper-icon-button-light"' +
            ' class="cardOverlayButton cardOverlayButton-br itemAction"' +
            ' data-action="play"' +
            ' title="Play">' +
            '<span class="material-icons cardOverlayButtonIcon play_arrow" aria-hidden="true"></span>' +
            '</button>';

        html += '</div>'; // cardScalable

        // Footer text lines (§1.4, lines 170-174)
        html += '<div class="cardFooter cardFooter-transparent">';

        // Title line — always a link via the stock textActionButton anchor
        // (§1.4.1, cardBuilder.js:617-634 + shortcuts.js:465-474): the same
        // identity attributes as the card root, class "itemAction
        // textActionButton", escaped title + body, data-action="link",
        // bdi-wrapped like the stock line renderer (cardBuilder.js:288-290).
        // Stock-path clicks delegate natively through the container; on the
        // fallback path resolveCardAction resolves the anchor (itemAction
        // self-check). Deliberate attribute decisions (§1.4.1 artifact
        // note): data-mediatype is "Video" — candidates are Movie/Series
        // Video items — and data-channelid is OMITTED: stock interpolates
        // item.ChannelId unconditionally and emits the literal "undefined"
        // for items without a channel (shortcuts.js:466); only Photo/
        // Program delegation reads it, so the clean omission wins.
        html += "<div class='cardText cardTextCentered cardText-first'><bdi>" +
            '<a href="' + routeUrl + '"' +
            ' data-id="' + escapeHtml(itemId) + '"' +
            ' data-serverid="' + escapeHtml(serverId) + '"' +
            ' data-type="' + escapeHtml(kind) + '"' +
            ' data-mediatype="Video"' +
            ' data-isfolder="false"' +
            ' class="itemAction textActionButton"' +
            ' title="' + escapedName + '"' +
            ' data-action="link">' + escapedName + '</a>' +
            '</bdi></div>';

        // Watchwise extension (§1.4.2, lines 196-204): Series cards emit parent-title line.
        // Stock emits NO parent-title line for Series items (only Episode/Season cards
        // have SeriesName). This is an intentional Watchwise addition using the
        // cardText-secondary pattern per ticket #18 AC.
        if (kind === "Series" && candidate.ParentTitle) {
            html += "<div class='cardText cardTextCentered cardText-secondary'><bdi>" + escapeHtml(candidate.ParentTitle) + "</bdi></div>";
        }

        // Year line (§1.4.3, lines 205-210): emit year when present.
        // Contract §5.3 (line 550): Year maps to ProductionYear.
        // Note: Complex cases (Status==='Continuing' → "{0} - Present", EndDate → "start - end")
        // require additional fields not yet in CandidateDto; this emits the simple case.
        if (candidate.Year) {
            html += "<div class='cardText cardTextCentered cardText-secondary'><bdi>" + escapeHtml(candidate.Year) + "</bdi></div>";
        }

        html += '</div>'; // cardFooter

        html += '</div>'; // cardBox
        html += '</div>'; // outer div

        return html;
    }

    // Ticket #19: feature-detect decision (pure function). The DOM-side
    // probe (probeStockCardSignals) collects the known stock signals as
    // data; this predicate decides the render path from that data alone,
    // so the node:test harness can exercise it without a DOM.
    // Signals (contract note §5.4 checklist + §4 contract classes):
    // - itemsContainerRegistered: the emby-itemscontainer definition is
    //   present in the synchronous custom-element registry (probe-side
    //   detail and the OQ-1 note on why not a DOM probe: see
    //   probeStockCardSignals)
    // - cardBox / cardScalable / cardPadderPortrait: the stock card
    //   contract classes are styled by the stock stylesheet (§4).
    // Drift policy (ADR-0002 / ticket #19 AC): every signal present →
    // "stock"; any signal missing → "fallback" (built-in styling +
    // admin warning), so the home never shows unstyled tiles.
    function decideStockCardPath(probe) {
        if (!probe) {
            return "fallback";
        }
        // S4: this list mirrors probeStockCardSignals' signal object — the
        // duplication is deliberate (cheaper than deriving the list from
        // the probe); rename both together.
        var signals = ["itemsContainerRegistered", "cardBox", "cardScalable", "cardPadderPortrait"];
        for (var i = 0; i < signals.length; i++) {
            if (probe[signals[i]] !== true) {
                return "fallback";
            }
        }
        return "stock";
    }

    // Ticket #19: the row container markup (pure function). Contract note
    // §3.3 (libraryTiles.ts:21-22): stock horizontal rows wrap their cards in
    // an emby-itemscontainer; §2.1: the stock usage is
    // <div is="emby-itemscontainer" class="itemsContainer …"> and the click
    // delegation listener attaches to that container element itself
    // (attachedCallback), so Watchwise cards inherit stock delegation and
    // styling by rendering inside it. The emby-scroller parent of the stock
    // overflow variant is intentionally omitted: the delegation host and the
    // card geometry live on the itemsContainer; horizontal scrolling is the
    // widget band's own CSS.
    function rowContainerMarkup(mode, cardsHtml) {
        if (mode === "stock") {
            return '<div is="emby-itemscontainer" class="itemsContainer scrollSlider focuscontainer-x">' +
                cardsHtml +
                "</div>";
        }
        // S8: any non-"stock" mode degrades to the fallback container.
        // decideStockCardPath only returns "stock"/"fallback" today, but
        // undefined markup must never reach innerHTML, and the fallback is
        // the safe side: Watchwise-owned styling, no stock dependency.
        // §5.1: plain div, no custom-element host attribute. The
        // ww-fallback marker scopes the Watchwise-owned CSS subset that
        // replaces the missing stock stylesheet (deliverable 3).
        return '<div class="itemsContainer ww-fallback">' + cardsHtml + "</div>";
    }

    // Ticket #19 deliverable 3: the drift path's admin warning (user story 7:
    // the admin learns a jellyfin-web upgrade changed the card contract).
    // console.warn carries this with the "Watchwise" prefix so it is findable
    // in the browser console.
    var fallbackWarning = "Watchwise: jellyfin-web stock card classes not found — rendering built-in card styling instead (the stock card contract may have changed in a jellyfin-web upgrade).";

    // Ticket #19 deliverable 3: the Watchwise-owned CSS subset that replaces
    // the stock stylesheet when the probe fails (drift policy: the home never
    // shows unstyled tiles). Every value is derived from contract note §4's
    // table (lines 473-488, cross-checked against the compiled v12.4 bundle):
    // .6em card margin, 150% portrait padder, .2em image/content radius,
    // .3em .3em .5em .3em footer padding, .06em 2px text padding, scale(1.07)
    // hover approximation, 33.33%/25%/20%/16.67% portrait widths. Every rule
    // is scoped under the .watchwiseRow band marker so it cannot leak into
    // the stock home. Ticket #20 adds the play-overlay button rules (the
    // button is emitted in both render modes, §1.6 mobile variant); review
    // SPEC-F2 adds the footer-title anchor chrome (§1.4.1, emitted in both
    // render modes too). Still omitted: the hover-menu/FAB rows (Watchwise
    // never emits the desktop hover-menu variant — §1.6 decision) and the
    // show-focus rows (TV keyboard-nav states the desktop band never emits).
    function fallbackCardCss() {
        return [
            // Row layout (§4 "Row layout"): the fallback container is a plain
            // flex row like the stock .itemsContainer.
            ".watchwiseRow .ww-fallback{display:flex}",
            // Band scroll chrome for both render modes: the stock overflow
            // variant scrolls inside its emby-scroller parent (§3.3), which
            // the band omits, so the row container scrolls itself.
            ".watchwiseRow .itemsContainer{overflow-x:auto;scrollbar-width:none}",
            ".watchwiseRow .itemsContainer::-webkit-scrollbar{display:none}",
            // Card base (§4 "Card base").
            ".watchwiseRow .ww-fallback .card{display:block;cursor:pointer;flex-shrink:0;contain:layout style}",
            // Card margin (§4 "Card margin").
            ".watchwiseRow .ww-fallback .cardBox{margin:.6em}",
            // Bottom padding under the text footer (§4 "Bottom padding").
            ".watchwiseRow .ww-fallback .cardBox-bottompadded{margin-bottom:1.8em}",
            // Scalable container (§4, compiled bundle).
            ".watchwiseRow .ww-fallback .cardScalable{contain:layout style;position:relative}",
            // Portrait aspect (§4 "Portrait aspect": padding-bottom:150%).
            ".watchwiseRow .ww-fallback .cardPadder-portrait{contain:strict;padding-bottom:150%}",
            // Image radius + cover sizing (§4 "Image radius").
            ".watchwiseRow .ww-fallback .cardImageContainer{border-radius:.2em;background-size:cover}",
            // Content anchor: absolute over the padder (§4 "Image radius").
            ".watchwiseRow .ww-fallback .cardContent{border-radius:.2em;position:absolute;top:0;right:0;bottom:0;left:0}",
            // Footer padding (§4 "Footer padding").
            ".watchwiseRow .ww-fallback .cardFooter{padding:.3em .3em .5em .3em;position:relative}",
            // Text lines (§4 "Text lines") + first/secondary variants
            // (compiled bundle).
            ".watchwiseRow .ww-fallback .cardText{padding:.06em 2px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}",
            ".watchwiseRow .ww-fallback .cardText-first{padding-top:.24em}",
            ".watchwiseRow .ww-fallback .cardText-secondary{font-size:86%}",
            ".watchwiseRow .ww-fallback .cardTextCentered{text-align:center!important}",
            // Footer-title anchor chrome (review SPEC-F2, §1.4.1): the anchor
            // is emitted in both render modes, so the drift path resets its
            // UA chrome with the compiled v12.4 .textActionButton values
            // (inherited colour/font, transparent background, no border/
            // padding/outline, pointer cursor, vertical-align middle) plus
            // the stock hover underline. Line overflow/ellipsis stay on the
            // .cardText rules above (the anchor is inline in the centred
            // line div).
            ".watchwiseRow .ww-fallback .textActionButton{color:inherit;font-family:inherit;font-size:inherit;background:transparent;border:0;padding:0;cursor:pointer;outline:none;text-decoration:none;vertical-align:middle}",
            ".watchwiseRow .ww-fallback .textActionButton:hover{text-decoration:underline}",
            // Portrait widths (§4 "Portrait widths": base + breakpoints).
            ".watchwiseRow .ww-fallback .portraitCard{width:33.33%}",
            "@media(max-width:50em){.watchwiseRow .ww-fallback .cardBox-bottompadded{margin-bottom:1.2em}}",
            "@media(min-width:43.75em){.watchwiseRow .ww-fallback .portraitCard{width:25%}}",
            "@media(min-width:50em){.watchwiseRow .ww-fallback .portraitCard{width:20%}}",
            "@media(min-width:75em){.watchwiseRow .ww-fallback .portraitCard{width:16.67%}}",
            // Hover approximation of the stock scale (§4 "Hover/focus
            // scale": scale(1.07), 200ms ease-out transition). Stock applies
            // it on :focus with show-animation; the desktop fallback
            // approximates it on :hover.
            ".watchwiseRow .ww-fallback .card>.cardBox{transition:transform .2s ease-out}",
            ".watchwiseRow .ww-fallback .card:hover>.cardBox{transform:scale(1.07)}",
            // Play overlay button (ticket #20, §1.6 mobile variant — emitted
            // in both render modes). Values from §4 / the compiled v12.4
            // bundle: button base colour + padding + z-index
            // (card.scss:445-456), absolute bottom-right position
            // (card.scss:458-466), dark icon circle (card.scss:471-481).
            // The chrome reset (border/background/cursor) stands in for the
            // paper-icon-button-light element styles the drift path cannot
            // reach (compiled bundle: background:transparent;border:0;
            // cursor:pointer) — without it the UA default button chrome
            // shows. The glyph rules (font-family + ligatures) come from the
            // .material-icons chunk rule (stock-1133.css); declaring them
            // here keeps the play_arrow glyph correct even if that chunk
            // drifts too (if the font itself is absent, the literal text
            // "play_arrow" degrades gracefully).
            ".watchwiseRow .ww-fallback .cardOverlayButton{color:rgba(255,255,255,.76);margin:0;padding:.75em;z-index:1;font-size:88%;border:0;background:transparent;cursor:pointer}",
            ".watchwiseRow .ww-fallback .cardOverlayButton-br{position:absolute;bottom:0;right:0}",
            ".watchwiseRow .ww-fallback .cardOverlayButtonIcon{background-color:rgba(0,0,0,.7);border-radius:100em;width:1.5em;height:1.5em;display:flex;align-items:center;justify-content:center;font-size:1.6695652174em;font-family:Material Icons;line-height:1;white-space:nowrap;font-feature-settings:'liga';-webkit-font-feature-settings:'liga'}"
        ].join("\n");
    }

    // ---- click resolution clone (ticket #20, contract note §2) ----
    //
    // The fallback path (the probe failed — stock delegation unavailable,
    // §2.1/§5.1) owns card click handling. These are faithful clones of the
    // stock helpers so resolution behaves identically to the native path:
    // parentWithClass/parentWithAttribute mirror dom.js:69-82/13-23 (self
    // checked first, walk up parentNode, null at the root), and
    // resolveCardAction mirrors itemShortcuts.onClick (shortcuts.js:404-426)
    // plus executeAction's identity read (shortcuts.js:222-226). One
    // deliberate deviation: an unresolvable identity yields itemId null
    // instead of throwing — stock dereferences parentWithAttribute's null
    // at shortcuts.js:224-225.

    // S5: the optional value parameter mirrors the stock helper's dual mode
    // (dom.js parentWithAttribute: exact-value match when a value is passed,
    // presence-only when omitted) — signature-faithful clone per contract
    // §5.1. Watchwise's two call sites below use presence mode (data-action,
    // data-id); the parameter stays so any value-mode caller matches stock
    // semantics exactly.
    function parentWithAttribute(elem, name, value) {
        while (value ? elem.getAttribute(name) !== value : !elem.getAttribute(name)) {
            elem = elem.parentNode;
            if (!elem || typeof elem.getAttribute !== "function") {
                return null;
            }
        }
        return elem;
    }

    function parentWithClass(elem, classNames) {
        // accept both string and array passed in
        if (!Array.isArray(classNames)) {
            classNames = [classNames];
        }
        while (!elem.classList || !containsAnyClass(elem.classList, classNames)) {
            elem = elem.parentNode;
            if (!elem) {
                return null;
            }
        }
        return elem;
    }

    function containsAnyClass(classList, classNames) {
        for (var i = 0; i < classNames.length; i++) {
            if (classList.contains(classNames[i])) {
                return true;
            }
        }
        return false;
    }

    // Resolves a click target to {itemId, action} per the §2.2 flow: the
    // itemAction ancestor (null when absent — the handler's body-click
    // path), the data-action on that element (walked up when missing,
    // shortcuts.js:410-412), and the identity from the itemAction element's
    // data-id (walked up when missing, shortcuts.js:222-226 — Watchwise
    // identity lives on the card root, §5.2). The action is returned as-is,
    // including "none" (ItemAction.None, src_constants_itemAction.ts:16):
    // the filter lives in the handler, mirroring shortcuts.js:418.
    function resolveCardAction(target) {
        var card = parentWithClass(target, "itemAction");
        if (!card) {
            return null;
        }
        var action = card.getAttribute("data-action");
        if (!action) {
            var withAction = parentWithAttribute(card, "data-action");
            if (withAction) {
                action = withAction.getAttribute("data-action");
            }
        }
        var itemId = card.getAttribute("data-id");
        if (!itemId) {
            var withId = parentWithAttribute(card, "data-id");
            itemId = withId ? withId.getAttribute("data-id") : null;
        }
        return { itemId: itemId, action: action || null };
    }

    // A plugin-served image endpoint (the server also serves images without
    // auth on open instances; locked-down instances degrade to the gradient).
    function itemImage(itemId, imageType) {
        return "/Items/" + itemId + "/Images/" + imageType;
    }

    // Hero synopsis, data-driven from the candidate itself. The prototype's
    // "a heavy stretch of it lately" is mock flavor and is not reproduced.
    function heroSynopsis(candidate) {
        var genres = candidate.Genres || [];
        var persons = candidate.Persons || [];
        var parts = [];
        if (genres.length > 0) {
            parts.push("Matches your taste for " + genres.join(" & ").toLowerCase());
        } else if (persons.length > 0) {
            parts.push("Featuring " + persons.slice(0, 3).join(", "));
        } else {
            parts.push("A Watchwise pick for you");
        }
        if (typeof candidate.CommunityRating === "number" && candidate.CommunityRating > 0) {
            parts.push("rated " + candidate.CommunityRating.toFixed(1));
        }
        return parts.join(" · ");
    }

    // Navigates to an item's detail page. jellyfin-web's getRouteUrl routes
    // every item kind through #/details?id={itemId}; the signed-in server's
    // id rides along when known. Candidates are series-level, so a Series
    // card opens the series detail page — never an episode.
    function openDetail(itemId) {
        var cred = readCredentials();
        var hash = "#/details?id=" + itemId;
        if (cred && cred.Id) {
            hash += "&serverId=" + cred.Id;
        }
        window.location.hash = hash;
    }

    // Reflects the watchlist state on the hero button.
    function updateWatchlistButton(button, itemId) {
        var listed = watchlist.indexOf(itemId) !== -1;
        button.textContent = listed ? "\u2713 In Watchlist" : "\uff0b Watchlist";
        button.setAttribute("aria-pressed", listed ? "true" : "false");
    }

    // Toggles the pick in the user's watchlist. POST adds, DELETE removes;
    // both endpoints are idempotent, and the button label only updates after
    // the server confirms.
    function toggleWatchlist(cred, itemId, button) {
        var listed = watchlist.indexOf(itemId) !== -1;
        fetch(WATCHLIST_URL + "/" + itemId, {
            method: listed ? "DELETE" : "POST",
            headers: { Authorization: authHeader(cred) },
        })
            .then(function (response) {
                if (!response.ok) {
                    throw new Error("watchlist endpoint returned " + response.status);
                }
                if (listed) {
                    watchlist = watchlist.filter(function (id) {
                        return id !== itemId;
                    });
                } else {
                    watchlist = watchlist.concat([itemId]);
                }
                updateWatchlistButton(button, itemId);
            })
            .catch(function (error) {
                console.error("Watchwise widget: watchlist toggle failed", error);
            });
    }

    // Fetches the rows envelope for the signed-in user (ticket #16/#17): the
    // response carries the user's rows plus the admin's hide list. A 401 means
    // the token is no longer valid (logged out elsewhere): treated as logged
    // out — no band, no hiding.
    function fetchRows(cred) {
        return fetch(ROWS_URL, { headers: { Authorization: authHeader(cred) } })
            .then(function (response) {
                if (response.status === 401) {
                    rows = null;
                    hiddenHeadings = null;
                    return;
                }
                if (!response.ok) {
                    throw new Error("rows endpoint returned " + response.status);
                }
                return response.text();
            })
            .then(function (text) {
                if (text === undefined) {
                    return;
                }
                var envelope = parseRowsEnvelope(text);
                rows = envelope.rows;
                hiddenHeadings = envelope.hiddenHeadings;
            });
    }

    // Fetches the user's watchlist ids. Failure is non-fatal: the hero still
    // renders and the toggle button falls back to "＋ Watchlist".
    function fetchWatchlist(cred) {
        return fetch(WATCHLIST_URL, { headers: { Authorization: authHeader(cred) } })
            .then(function (response) {
                if (!response.ok) {
                    throw new Error("watchlist endpoint returned " + response.status);
                }
                return response.json();
            })
            .then(function (ids) {
                watchlist = Array.isArray(ids) ? ids.map(String) : [];
            })
            .catch(function (error) {
                watchlist = [];
                console.error("Watchwise widget: could not load the watchlist", error);
            });
    }

    // Ticket #19: DOM-side feature-detect probe. Collects the known stock
    // signals as plain data; the stock-vs-fallback decision is the pure
    // decideStockCardPath's job, so the harness can pin it without a DOM.
    // Signals (contract note §5.4 checklist):
    // - itemsContainerRegistered (OQ-1): the emby-itemscontainer definition
    //   is present in the synchronous custom-element registry — stock rows
    //   are built via innerHTML with is="emby-itemscontainer"
    //   (libraryTiles.ts:22), so a missing registration means the stock
    //   element never upgrades. (The contract note §5.1 DOM-probe form —
    //   append a probe element and read classList — is rejected by the
    //   OQ-1 note below; the registry answers the same question
    //   synchronously, with no DOM mutation and no tick dependency.)
    // - cardBox / cardScalable / cardPadderPortrait (§4): the stock card
    //   contract classes are styled by the stock stylesheet; probed by
    //   comparing a scratch element against an unclassed control.
    // Ticket #19 / OQ-1: the itemsContainer signal is a synchronous registry
    // check, not a DOM probe. Live verification against the 12.4 instance
    // showed the contract note §5.1 probe — append a
    // <div is="emby-itemscontainer"> and read classList synchronously — is
    // always false on a healthy instance: the shipped webcomponents polyfill
    // upgrades custom elements only from its MutationObserver callback
    // (createdCallback runs inside upgradeWithDefinition, one tick later),
    // so the class lands asynchronously. The polyfill's synchronous registry
    // read answers the same question — is the stock element definition
    // present — with no DOM mutation and no tick dependency. (The §4 CSS
    // probes below still need attached scratch elements; they mutate body,
    // which is why buildBand validates its payload before probing.)
    function probeStockCardSignals() {
        // S4: mirrors decideStockCardPath's signal list — rename together.
        var signals = {
            itemsContainerRegistered: false,
            cardBox: false,
            cardScalable: false,
            cardPadderPortrait: false
        };

        var ce = window.CustomElements;
        signals.itemsContainerRegistered = !!(ce &&
            typeof ce.getRegisteredDefinition === "function" &&
            ce.getRegisteredDefinition("emby-itemscontainer"));

        if (!document.body) {
            return signals;
        }
        signals.cardBox = cssClassIsStyled("cardBox", "margin");
        signals.cardScalable = cssClassIsStyled("cardScalable", "position");
        signals.cardPadderPortrait = cssClassIsStyled("cardPadder-portrait", "padding-bottom");
        return signals;
    }

    // §4 probe helper: compares the computed style of a scratch element
    // carrying className against an unclassed control; a difference means
    // the stock stylesheet styles the class (the class names are the stable
    // contract, the values are version-specific — §4).
    function cssClassIsStyled(className, property) {
        var styled = document.createElement("div");
        var control = document.createElement("div");
        styled.className = className;
        document.body.appendChild(styled);
        document.body.appendChild(control);
        var value = window.getComputedStyle(styled).getPropertyValue(property);
        var controlValue = window.getComputedStyle(control).getPropertyValue(property);
        styled.remove();
        control.remove();
        return value !== controlValue;
    }

    // One compact rail: heading + a row of stock portrait cards. The heading
    // is rendered verbatim (textContent), so the engine's
    // "Because You Watched — {Seed title}" format (em dash U+2014) reaches
    // the screen untouched.
    //
    // Ticket #19 deliverable 1: the cards render through the stock markup
    // builder (stockCardMarkup, ticket #18) inside the stock row container
    // (§3.3 overflow variant minus the emby-scroller parent, §2.1), so they
    // inherit stock sizing, shape, margins, radius, and hover. On the drift
    // path (§5.1) the same markup renders in a plain container styled by the
    // widget's own §4-derived CSS subset.
    function buildRail(headingText, candidates, renderMode) {
        var rail = document.createElement("div");
        rail.className = "ww-rail";

        var heading = document.createElement("div");
        heading.className = "ww-rail-heading";
        heading.textContent = headingText;
        rail.appendChild(heading);

        var cardsHtml = candidates.map(function (candidate, index) {
            return stockCardMarkup(candidate, index);
        }).join("");
        var containerHost = document.createElement("div");
        containerHost.innerHTML = rowContainerMarkup(renderMode, cardsHtml);
        var container = containerHost.firstChild;
        rail.appendChild(container);

        if (renderMode === "fallback") {
            // Ticket #20: on the drift path stock delegation is unavailable
            // (§2.1: the click listener lives on the upgraded
            // emby-itemscontainer only), so this container owns the click.
            // resolveCardAction clones shortcuts.onClick (§2.2); a resolved
            // action navigates through openDetail. Play/resume degrades to
            // detail-page navigation (OQ-2/§5.5: no stock playback API is
            // reachable from the injected scope, and the detail page is
            // where playback starts — the widget's standing
            // no-inline-playback position), not a no-op and no synthetic
            // click on a stock card (fragile, OQ-2). A "none"/missing
            // action does nothing, faithful to shortcuts.js:415-418. An
            // unresolved click (no itemAction ancestor) keeps #19's
            // body-click behavior: anywhere on a card opens its detail page
            // (user story 18: no dead zones). preventDefault keeps
            // openDetail the single navigation authority.
            container.addEventListener("click", function (event) {
                var resolved = resolveCardAction(event.target);
                if (resolved) {
                    if (resolved.action && resolved.action !== "none" && resolved.itemId) {
                        event.preventDefault();
                        event.stopPropagation();
                        openDetail(resolved.itemId);
                    }
                    return;
                }
                var card = parentWithClass(event.target, "card");
                if (!card) {
                    return;
                }
                var itemId = card.getAttribute("data-id");
                if (!itemId) {
                    return;
                }
                event.preventDefault();
                openDetail(itemId);
            });
        }
        return rail;
    }

    // The hero banner for the #1 For You pick: background image over the
    // gradient, veil, kicker/title/synopsis, and the Open / Watchlist
    // buttons. Background chain: Backdrop -> Primary -> gradient (the img
    // is dropped when every image source fails).
    function buildHero(candidate, cred) {
        var hero = document.createElement("div");
        hero.className = "ww-hero";
        hero.style.background = gradientFor(hueFor(candidate.Name));

        var img = document.createElement("img");
        img.className = "ww-hero-img";
        img.alt = "";
        img.addEventListener("error", function () {
            if (img.src.indexOf("/Images/Backdrop") !== -1) {
                img.src = itemImage(candidate.Id, "Primary");
            } else {
                img.remove(); // no image at all: the gradient stays visible
            }
        });
        img.src = itemImage(candidate.Id, "Backdrop");
        hero.appendChild(img);

        var veil = document.createElement("div");
        veil.className = "ww-veil";
        hero.appendChild(veil);

        var inner = document.createElement("div");
        inner.className = "ww-inner";

        var kicker = document.createElement("div");
        kicker.className = "ww-kicker";
        kicker.textContent = "Your top pick \u00b7 For You";
        inner.appendChild(kicker);

        var title = document.createElement("h1");
        title.textContent = candidate.Name;
        inner.appendChild(title);

        var synopsis = document.createElement("p");
        synopsis.textContent = heroSynopsis(candidate);
        inner.appendChild(synopsis);

        var btnrow = document.createElement("div");
        btnrow.className = "ww-btnrow";

        // Open navigates to the detail page: jellyfin-web exposes no global
        // player API, so there is no inline playback from the widget.
        var play = document.createElement("button");
        play.className = "ww-btn ww-btn-play";
        play.type = "button";
        play.textContent = "Open";
        play.addEventListener("click", function () {
            openDetail(candidate.Id);
        });
        btnrow.appendChild(play);

        var watchlistButton = document.createElement("button");
        watchlistButton.className = "ww-btn ww-btn-watchlist";
        watchlistButton.type = "button";
        watchlistButton.addEventListener("click", function () {
            toggleWatchlist(cred, candidate.Id, watchlistButton);
        });
        updateWatchlistButton(watchlistButton, candidate.Id);
        btnrow.appendChild(watchlistButton);

        inner.appendChild(btnrow);
        hero.appendChild(inner);
        return hero;
    }

    // Builds the band: hero for the #1 For You pick (when a For You Row with
    // candidates exists), a "More For You" rail for the remaining For You
    // candidates (only when at least one remains), and one rail per
    // Because You Watched Row with the engine's heading verbatim.
    //
    // Ticket #19: the card render path is decided once per band build from a
    // runtime probe of the known stock signals (contract note §5.4); on the
    // drift path the admin warning is logged (deliverable 3).
    function buildBand(rowsData) {
        var band = document.createElement("div");
        band.className = ROW_CLASS;

        // Split the rows before probing: the probe appends scratch elements
        // to document.body, and buildBand runs inside the widget's
        // MutationObserver callback (childList + subtree on body). A throw
        // after the probe's appends — e.g. a malformed rows payload — lets
        // the probe's own mutations re-trigger the observer, and every
        // re-trigger repeats the mutations: an endless callback cascade that
        // pins the main thread. Validating the payload first keeps the
        // failure mode to one logged error per mutation burst.
        var forYou = null;
        var otherRows = [];
        rowsData.forEach(function (row) {
            if (row.Heading === FOR_YOU_HEADING) {
                forYou = row;
            } else {
                otherRows.push(row);
            }
        });

        var renderMode = decideStockCardPath(probeStockCardSignals());
        if (renderMode === "fallback") {
            console.warn(fallbackWarning);
        }

        if (forYou && forYou.Candidates && forYou.Candidates.length > 0) {
            band.appendChild(buildHero(forYou.Candidates[0], readCredentials()));
            if (forYou.Candidates.length > 1) {
                band.appendChild(buildRail("More For You", forYou.Candidates.slice(1), renderMode));
            }
        }
        otherRows.forEach(function (row) {
            if (row.Candidates && row.Candidates.length > 0) {
                band.appendChild(buildRail(row.Heading, row.Candidates, renderMode));
            }
        });
        return band;
    }

    // Widget styling, scoped under the marker class and prefixed ww- so it
    // never collides with jellyfin-web's own classes (the stock home units
    // own .section/.verticalSection). Mirrors prototype variant C. The
    // ticket #19 drift subset (fallbackCardCss) rides along: its rules are
    // scoped under the fallback container marker, so they only engage when
    // the feature-detect probe failed and the stock stylesheet is absent.
    function ensureStyle() {
        if (document.getElementById(STYLE_ID)) {
            return;
        }
        var style = document.createElement("style");
        style.id = STYLE_ID;
        style.textContent =
            ".watchwiseRow{margin:-6px 0 8px}" +
            ".watchwiseRow .ww-hero{position:relative;border-radius:12px;overflow:hidden;min-height:340px;display:flex;align-items:flex-end;padding:28px;margin-bottom:26px}" +
            ".watchwiseRow .ww-hero-img{position:absolute;inset:0;width:100%;height:100%;object-fit:cover}" +
            ".watchwiseRow .ww-veil{position:absolute;inset:0;background:linear-gradient(12deg,rgba(10,12,16,.88) 8%,rgba(10,12,16,.25) 55%,transparent)}" +
            ".watchwiseRow .ww-inner{position:relative;max-width:560px}" +
            ".watchwiseRow .ww-kicker{font-size:.75rem;font-weight:700;letter-spacing:.8px;text-transform:uppercase;color:var(--accent2,#5aa7e0);margin-bottom:8px}" +
            ".watchwiseRow .ww-hero h1{font-size:2.3rem;line-height:1.1;margin:0 0 8px}" +
            ".watchwiseRow .ww-hero p{color:#c6ccd6;margin:0 0 16px}" +
            ".watchwiseRow .ww-btnrow{display:flex;gap:10px}" +
            ".watchwiseRow .ww-btn{border:0;border-radius:6px;padding:9px 20px;font-weight:600;font-size:.9rem;cursor:pointer}" +
            ".watchwiseRow .ww-btn-play{background:#fff;color:#111}" +
            ".watchwiseRow .ww-btn-watchlist{background:rgba(255,255,255,.14);color:#fff}" +
            ".watchwiseRow .ww-rail{margin:30px 0}" +
            ".watchwiseRow .ww-rail-heading{font-size:1.06rem;font-weight:600;margin:0 2px 10px}" +
            fallbackCardCss() + "\n" +
            // Heading-match hiding (issue #17): widget-owned class on stock
            // sections whose heading matched the hide list. display:none
            // beats jellyfin-web's own section styling; the hide-all toggle's
            // branding CSS (every stock section under .watchwise-rows-active,
            // display:none !important) still wins visually when on — see
            // applyHeadingHiding. The ww-scroller/ww-card/ww-poster rules the
            // pre-#19 band used are gone with buildPosterCard (ticket #19):
            // rows render through stock card markup now.
            ".watchwise-section-hidden{display:none!important}";
        document.head.appendChild(style);
    }

    // Ticket #21 (demo finding, AC-c): hydrate the stock lazy-image contract.
    // Stock sections call imageLoader.lazyChildren() after inserting cards
    // (emby-itemscontainer.js refreshItems), but an injected script cannot
    // reach the web client's ES-module imageLoader — the card contract (§1.3)
    // advises setting the background inline instead. fillLazyImageElement
    // mirrors imageLoader.fillImageElement (imageLoader.js:108-135): preload,
    // then inline background, drop data-src, fade in with the stock CSS
    // classes. The lazy elements are always the band's content anchors (the
    // hero uses a plain <img> with src), so the IMG branch of the stock
    // filler is unnecessary here.
    function fillLazyImageElement(elem, url) {
        var preloader = new Image();
        preloader.src = url;
        elem.classList.add("lazy-hidden");
        preloader.addEventListener("load", function () {
            requestAnimationFrame(function () {
                elem.style.backgroundImage = "url('" + url + "')";
                elem.removeAttribute("data-src");
                elem.classList.add("lazy-image-fadein");
                elem.classList.remove("lazy-hidden");
            });
        });
        // Stock has no error path; a locked-down instance (image endpoint
        // 401/404) would otherwise leave the card stuck at opacity 0 via
        // .lazy-hidden. Never strand it: drop the class and leave the poster
        // area blank instead.
        preloader.addEventListener("error", function () {
            elem.classList.remove("lazy-hidden");
        });
    }

    function hydrateLazyImages(container) {
        var lazyEls = container.querySelectorAll(".lazy[data-src]");
        var i;
        if (lazyEls.length === 0) {
            return;
        }
        if (typeof IntersectionObserver !== "function") {
            for (i = 0; i < lazyEls.length; i++) {
                fillLazyImageElement(lazyEls[i], lazyEls[i].getAttribute("data-src"));
            }
            return;
        }
        // 200px mirrors the stock lazy loader's preload margin
        // (lazyLoaderIntersectionObserver rootMargin:"200px").
        var observer = new IntersectionObserver(function (entries, obs) {
            var j;
            for (j = 0; j < entries.length; j++) {
                if (entries[j].isIntersecting) {
                    var src = entries[j].target.getAttribute("data-src");
                    if (src) {
                        fillLazyImageElement(entries[j].target, src);
                        obs.unobserve(entries[j].target);
                    }
                }
            }
        }, { rootMargin: "200px" });
        for (i = 0; i < lazyEls.length; i++) {
            observer.observe(lazyEls[i]);
        }
    }

    // Idempotent insert: adds the band as the first child of the home tab's
    // sections container, above the stock home units, and marks the container
    // with the rows-active class only while the band has visible content
    // (branding-CSS gating, issue #11). Returns true once the band is
    // present. Empty rows render nothing (no marker element, no class).
    function tryInsert() {
        if (rows === null || rows.length === 0) {
            return false;
        }
        var container = document.querySelector("#homeTab .sections.homeSectionsContainer");
        if (!container) {
            return false;
        }
        var existing = container.querySelector("." + ROW_CLASS);
        if (existing) {
            setRowsActiveClass(container, existing);
            return true; // already inserted for this render pass
        }
        if (!container.querySelector(".verticalSection")) {
            return false; // stock home units not rendered yet; wait for a mutation
        }
        var band = buildBand(rows);
        if (band.children.length === 0) {
            return false; // nothing visible to render: no band, no gating class
        }
        ensureStyle();
        container.insertBefore(band, container.firstChild);
        setRowsActiveClass(container, band);
        // Ticket #21: hydrate the band's lazy posters right after insert —
        // the stock post-insert hook (imageLoader.lazyChildren) never sees
        // this container, so the band would render blank posters otherwise.
        hydrateLazyImages(band);
        return true;
    }

    // Toggles the rows-active class on the sections container: present only
    // while the band has visible children. The optional hide-stock-rows
    // branding snippet scopes its hiding rules under this class, so the stock
    // home is hidden only while the Watchwise band actually renders rows.
    function setRowsActiveClass(container, band) {
        if (band.children.length > 0) {
            container.classList.add(ROWS_ACTIVE_CLASS);
        } else {
            container.classList.remove(ROWS_ACTIVE_CLASS);
        }
    }

    // Removes the band (and with it any marker element) when there is nothing
    // to render: logged out, or the Rows came back empty. Also clears the
    // rows-active gating class, so the stock home is never hidden while
    // nothing renders.
    function removeBand() {
        var existing = document.querySelector("." + ROW_CLASS);
        if (existing) {
            existing.remove();
        }
        var container = document.querySelector("#homeTab .sections.homeSectionsContainer");
        if (container) {
            container.classList.remove(ROWS_ACTIVE_CLASS);
        }
    }

    // Heading-match hiding (issue #17 / ADR-0002): hides stock sections whose
    // rendered heading matches the admin's hide list from the Rows envelope.
    // Heading text is the only stable section identity — slots are generic
    // and user-reorderable — so hiding is per heading, never per slot
    // position (order-independent). Not gated on rows being active: the hide
    // list rides with the envelope even when Rows is empty, so a cold start
    // still hides. Re-applied on every DOM mutation (and after each fetch)
    // so Jellyfin re-renders — navigation wipes the slots, reordering moves
    // them — never resurrect a hidden section. Precedence: when the hide-all
    // toggle (HideStockHomeRows) is on, its branding CSS hides every stock
    // section under .watchwise-rows-active with display:none !important, so
    // it wins visually; the widget does not need to know the toggle state.
    function applyHeadingHiding() {
        var container = document.querySelector("#homeTab .sections.homeSectionsContainer");
        if (!container) {
            return;
        }
        var sections = container.querySelectorAll(".verticalSection");
        var i;
        if (hiddenHeadings === null) {
            // No envelope (logged out, fetch failed, or mid user-switch):
            // nothing is known to hide — clear any residue so the stock home
            // is never hidden on a guess.
            for (i = 0; i < sections.length; i++) {
                sections[i].classList.remove(HIDDEN_SECTION_CLASS);
            }
            return;
        }
        var hiddenAny = false;
        for (i = 0; i < sections.length; i++) {
            var title = sections[i].querySelector(".sectionTitle");
            if (!title) {
                continue; // heading-less slot: nothing to match against
            }
            if (headingMatches(hiddenHeadings, title.textContent)) {
                sections[i].classList.add(HIDDEN_SECTION_CLASS);
                hiddenAny = true;
            } else {
                sections[i].classList.remove(HIDDEN_SECTION_CLASS);
            }
        }
        if (hiddenAny) {
            // The hiding rule lives in the widget style block; make sure it
            // is present even when no band renders (cold start).
            ensureStyle();
        }
    }

    // Auth-state sync: re-fetches when the credential fingerprint changes
    // (login, logout, user switch); otherwise the cached rows are reused and
    // tryInsert re-inserts the band if destroySections wiped it.
    function refreshFromAuthState() {
        var cred = readCredentials();
        var fingerprint = credentialFingerprint(cred);
        if (fingerprint === fetchedFingerprint) {
            return;
        }
        fetchedFingerprint = fingerprint;
        rows = null;
        hiddenHeadings = null;
        watchlist = [];
        removeBand();
        if (!cred) {
            return; // logged out: no band, nothing to fetch
        }
        Promise.all([fetchRows(cred), fetchWatchlist(cred)])
            .then(function () {
                tryInsert();
                applyHeadingHiding();
            })
            .catch(function (error) {
                console.error("Watchwise widget: could not load " + ROWS_URL, error);
                fetchedFingerprint = null; // retry on the next mutation
            });
    }

    // Boot gate: the widget's side effects (the initial fetch and the
    // MutationObserver) run only when a DOM is present. Requiring this file
    // from node (the seam A2 harness) finds no window/document, so the boot
    // is skipped and the require has no side effects; in the browser the
    // boot runs exactly as before.
    if (typeof window !== "undefined" && typeof document !== "undefined") {
        refreshFromAuthState();

        // SPA navigation re-renders (or wipes) the sections container; re-sync
        // on every DOM change. The handler is a localStorage read plus a few
        // querySelectors, cheap enough to keep for the page lifetime. It also
        // re-applies the heading-match hiding, so Jellyfin re-renders never
        // resurrect a hidden stock section (issue #17).
        new MutationObserver(function () {
            refreshFromAuthState();
            tryInsert();
            applyHeadingHiding();
        }).observe(document.body, { childList: true, subtree: true });
    }

    // UMD-style footer (ticket #15): when the file is required from CommonJS,
    // export the pure helpers so the node:test harness can pin them without a
    // DOM. In the browser `module` is undefined and the boot above has already
    // run, so in-browser behaviour is unchanged; the file stays byte-identical
    // across all three delivery paths (one file, three loaders).
    if (typeof module !== "undefined" && module && module.exports) {
        module.exports = {
            hueFor: hueFor,
            gradientFor: gradientFor,
            parseRowsEnvelope: parseRowsEnvelope,
            headingMatches: headingMatches,
            stockCardMarkup: stockCardMarkup,
            decideStockCardPath: decideStockCardPath,
            rowContainerMarkup: rowContainerMarkup,
            fallbackCardCss: fallbackCardCss,
            fallbackWarning: fallbackWarning,
            parentWithClass: parentWithClass,
            parentWithAttribute: parentWithAttribute,
            resolveCardAction: resolveCardAction,
        };
    }
})();