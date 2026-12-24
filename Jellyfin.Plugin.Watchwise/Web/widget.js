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
 * Branding-CSS gating (issue #11): while the band renders at least one row,
 * the widget adds the class watchwise-rows-active to the sections container
 * and removes it whenever nothing renders (logged out, empty Rows, fetch
 * failure). The optional hide-stock-rows branding snippet scopes its hiding
 * rules under that class, so a cold start, a logged-out visitor, or a user
 * with both row toggles off never sees a blank home screen.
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
 */
(function () {
    "use strict";

    var ROW_CLASS = "watchwiseRow"; // marker class: idempotency + styling hook
    var ROWS_ACTIVE_CLASS = "watchwise-rows-active"; // container class while rows render (branding-CSS gating, issue #11)
    var STYLE_ID = "watchwise-widget-style";
    var ROWS_URL = "/Watchwise/Rows";
    var WATCHLIST_URL = "/Watchwise/Watchlist";
    var FOR_YOU_HEADING = "For You";
    var CREDENTIALS_KEY = "jellyfin_credentials";

    // ---- widget state ----
    // rows: parsed Rows array from the last successful fetch; null when there
    //   is nothing to render (logged out, fetch failed, or never fetched).
    // fetchedFingerprint: credential fingerprint the cached rows belong to;
    //   a change (login, logout, user switch) triggers a re-fetch.
    // watchlist: the current user's watchlist item ids (strings) — the hero
    //   button's state.
    var rows = null;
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

    // Ticket #18: stock portrait-card markup builder (pure function).
    // Emits the skeleton from /tmp/opencode/watchwise-v020-card-contract.md §1.1
    // (lines 56-84) for desktop web. The candidate carries Id, Kind ("Movie"|"Series"),
    // Name, and ServerId; Year/ParentTitle/Image are planned additions (§5.3).
    function stockCardMarkup(candidate, index) {
        var serverId = candidate.ServerId || "";
        var itemId = candidate.Id || "";
        var kind = candidate.Kind || "Movie";
        var name = candidate.Name || "";
        var prefix = (name.substring(0, 3)).toUpperCase();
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

        // Content anchor (§1.3, lines 136-141)
        html += '<a href="' + routeUrl + '"' +
            ' data-action="link"' +
            ' class="cardImageContainer coveredImage cardContent itemAction lazy"' +
            ' aria-label="' + escapedName + '"' +
            ' role="img">';
        html += '</a>';

        html += '</div>'; // cardScalable

        // Footer text lines (§1.4, lines 170-174)
        html += '<div class="cardFooter cardFooter-transparent">';
        html += "<div class='cardText cardTextCentered cardText-first'><bdi>" + escapedName + "</bdi></div>";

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
    // Signals (contract note §5.1 upgrade probe + §4 contract classes):
    // - itemsContainerUpgraded: createdCallback added the itemsContainer
    //   class to the is="emby-itemscontainer" probe element
    //   (emby-itemscontainer.js:270-272)
    // - cardBox / cardScalable / cardPadderPortrait: the stock card
    //   contract classes are styled by the stock stylesheet (§4).
    // Drift policy (ADR-0002 / ticket #19 AC): every signal present →
    // "stock"; any signal missing → "fallback" (built-in styling +
    // admin warning), so the home never shows unstyled tiles.
    function decideStockCardPath(probe) {
        if (!probe) {
            return "fallback";
        }
        var signals = ["itemsContainerUpgraded", "cardBox", "cardScalable", "cardPadderPortrait"];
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
        if (mode === "fallback") {
            // §5.1: plain div, no custom-element host attribute. The
            // ww-fallback marker scopes the Watchwise-owned CSS subset that
            // replaces the missing stock stylesheet (deliverable 3).
            return '<div class="itemsContainer ww-fallback">' + cardsHtml + "</div>";
        }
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
    // the stock home. Deliberately omitted: the overlay-container/FAB rows
    // (the current card markup emits no overlay — ticket #20 owns the play
    // overlay) and the show-focus rows (TV keyboard-nav states the desktop
    // band never emits).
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
            ".watchwiseRow .ww-fallback .card:hover>.cardBox{transform:scale(1.07)}"
        ].join("\n");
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

    // Fetches the rows for the signed-in user. A 401 means the token is no
    // longer valid (logged out elsewhere): treated as logged out — no band.
    function fetchRows(cred) {
        return fetch(ROWS_URL, { headers: { Authorization: authHeader(cred) } })
            .then(function (response) {
                if (response.status === 401) {
                    rows = null;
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
                rows = JSON.parse(text);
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

    // One rail card: poster tile with the item's Primary image over the
    // title-hashed gradient. If the image endpoint fails (locked-down
    // instances can require auth for images), the img is dropped on error
    // and the gradient tile remains — the tile never renders empty.
    function buildPosterCard(candidate) {
        var card = document.createElement("div");
        card.className = "ww-card";

        var poster = document.createElement("div");
        poster.className = "ww-poster";
        poster.style.background = gradientFor(hueFor(candidate.Name));

        var img = document.createElement("img");
        img.className = "ww-poster-img";
        img.alt = "";
        img.addEventListener("error", function () {
            img.remove();
        });
        img.src = itemImage(candidate.Id, "Primary");
        poster.appendChild(img);

        var title = document.createElement("span");
        title.className = "ww-poster-title";
        title.textContent = candidate.Name;
        poster.appendChild(title);

        card.appendChild(poster);
        card.addEventListener("click", function () {
            openDetail(candidate.Id);
        });
        return card;
    }

    // One compact rail: heading + horizontally scrolling poster cards. The
    // heading is rendered verbatim (textContent), so the engine's
    // "Because You Watched — {Seed title}" format (em dash U+2014) reaches
    // the screen untouched.
    function buildRail(headingText, candidates) {
        var rail = document.createElement("div");
        rail.className = "ww-rail";

        var heading = document.createElement("div");
        heading.className = "ww-rail-heading";
        heading.textContent = headingText;
        rail.appendChild(heading);

        var scroller = document.createElement("div");
        scroller.className = "ww-scroller";
        candidates.forEach(function (candidate) {
            scroller.appendChild(buildPosterCard(candidate));
        });
        rail.appendChild(scroller);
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
    function buildBand(rowsData) {
        var band = document.createElement("div");
        band.className = ROW_CLASS;

        var forYou = null;
        var otherRows = [];
        rowsData.forEach(function (row) {
            if (row.Heading === FOR_YOU_HEADING) {
                forYou = row;
            } else {
                otherRows.push(row);
            }
        });

        if (forYou && forYou.Candidates && forYou.Candidates.length > 0) {
            band.appendChild(buildHero(forYou.Candidates[0], readCredentials()));
            if (forYou.Candidates.length > 1) {
                band.appendChild(buildRail("More For You", forYou.Candidates.slice(1)));
            }
        }
        otherRows.forEach(function (row) {
            if (row.Candidates && row.Candidates.length > 0) {
                band.appendChild(buildRail(row.Heading, row.Candidates));
            }
        });
        return band;
    }

    // Widget styling, scoped under the marker class and prefixed ww- so it
    // never collides with jellyfin-web's own classes (the stock home units
    // own .section/.verticalSection). Mirrors prototype variant C.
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
            ".watchwiseRow .ww-scroller{display:flex;gap:10px;overflow-x:auto;scrollbar-width:none;padding:4px 2px}" +
            ".watchwiseRow .ww-scroller::-webkit-scrollbar{display:none}" +
            ".watchwiseRow .ww-card{flex:0 0 112px;width:112px;cursor:pointer}" +
            ".watchwiseRow .ww-poster{position:relative;aspect-ratio:2/3;border-radius:6px;overflow:hidden;display:flex;align-items:flex-end;padding:8px;transition:transform .12s ease,box-shadow .12s ease}" +
            ".watchwiseRow .ww-card:hover .ww-poster{transform:translateY(-3px);box-shadow:0 8px 18px rgba(0,0,0,.45)}" +
            ".watchwiseRow .ww-poster-img{position:absolute;inset:0;width:100%;height:100%;object-fit:cover}" +
            ".watchwiseRow .ww-poster-title{position:relative;font-size:.7rem;font-weight:600;line-height:1.2;text-shadow:0 1px 3px rgba(0,0,0,.7)}";
        document.head.appendChild(style);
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
        watchlist = [];
        removeBand();
        if (!cred) {
            return; // logged out: no band, nothing to fetch
        }
        Promise.all([fetchRows(cred), fetchWatchlist(cred)])
            .then(function () {
                tryInsert();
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
        // on every DOM change. The handler is a localStorage read plus two
        // querySelectors, cheap enough to keep for the page lifetime.
        new MutationObserver(function () {
            refreshFromAuthState();
            tryInsert();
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
            stockCardMarkup: stockCardMarkup,
            decideStockCardPath: decideStockCardPath,
            rowContainerMarkup: rowContainerMarkup,
            fallbackCardCss: fallbackCardCss,
            fallbackWarning: fallbackWarning,
        };
    }
})();