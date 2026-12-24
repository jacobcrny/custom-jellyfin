"use strict";

// Seam A2 (ticket #15): the widget's pure logic, requirable from node with
// no DOM and no boot side effects. Zero dependencies: node:test +
// node:assert only. Run from the repo root with `node --test`.

const test = require("node:test");
const assert = require("node:assert/strict");

const widget = require("../Jellyfin.Plugin.Watchwise/Web/widget.js");

test("hueFor is deterministic: the same title always maps to the same hue", () => {
    assert.strictEqual(widget.hueFor("Severance"), widget.hueFor("Severance"));
    assert.strictEqual(widget.hueFor("Severance"), widget.hueFor("Severance"), "stable across repeated calls");
});

test("gradientFor builds the expected CSS gradient shape for a hue", () => {
    // Expected literal written from the widget's documented tile gradient
    // (ticket #15 acceptance: pin the output shape), not recomputed via the
    // function under test.
    assert.strictEqual(
        widget.gradientFor(120),
        "linear-gradient(160deg,hsl(120,46%,32%),hsl(120,52%,15%))"
    );
});

test("parseRowsEnvelope reads the rows and the hide list from the Rows envelope", () => {
    // Envelope shape pinned by spec #14 / ticket #16: PascalCase wire keys
    // "Rows" and "HiddenHeadings" (RowsControllerTests pins the serialization);
    // the default hide list is ["My Media"] (spec #14). Expected values come
    // from the spec, not from the implementation.
    var envelope = JSON.stringify({
        Rows: [
            {
                Heading: "For You",
                Candidates: [
                    { Id: "b6e0d3f2-1a2c-4d5e-8f90-a1b2c3d4e5f6", Kind: "Movie", Name: "Neon Horizon" },
                ],
            },
        ],
        HiddenHeadings: ["My Media"],
    });
    var parsed = widget.parseRowsEnvelope(envelope);
    assert.deepStrictEqual(parsed.rows, [
        {
            Heading: "For You",
            Candidates: [
                { Id: "b6e0d3f2-1a2c-4d5e-8f90-a1b2c3d4e5f6", Kind: "Movie", Name: "Neon Horizon" },
            ],
        },
    ]);
    assert.deepStrictEqual(parsed.hiddenHeadings, ["My Media"]);

    // Cold start (spec #14 story 9): a zero-row envelope still carries the
    // hide list — hiding is not gated on rows being active.
    var cold = widget.parseRowsEnvelope(JSON.stringify({ Rows: [], HiddenHeadings: ["My Media"] }));
    assert.deepStrictEqual(cold.rows, []);
    assert.deepStrictEqual(cold.hiddenHeadings, ["My Media"]);
});

test("parseRowsEnvelope rejects a response that is not the envelope", () => {
    // The widget ships in lockstep with the plugin (spec #14: no compatibility
    // shim), so anything that is not the envelope is a load failure, not a
    // payload to half-render: the parse must throw so the fetch path can
    // treat it as one.
    assert.throws(() => widget.parseRowsEnvelope("not json"), SyntaxError);
    assert.throws(() => widget.parseRowsEnvelope("{}"));
    assert.throws(() => widget.parseRowsEnvelope(JSON.stringify({ Rows: "nope", HiddenHeadings: ["My Media"] })));
    assert.throws(() => widget.parseRowsEnvelope(JSON.stringify({ Rows: [], HiddenHeadings: "My Media" })));
});

test("headingMatches is a case-insensitive exact match", () => {
    // Matching contract from spec #14 / ADR-0002: heading text is the only
    // stable section identity, and matching is an exact match (never
    // substring or slot-position based), case-insensitive. Expected values
    // come from the spec's default hide list entry, not from the code.
    assert.strictEqual(widget.headingMatches(["My Media"], "My Media"), true);
    assert.strictEqual(widget.headingMatches(["My Media"], "my media"), true);
    assert.strictEqual(widget.headingMatches(["My Media"], "MY MEDIA"), true);
    assert.strictEqual(widget.headingMatches(["Next Up"], "Next Up"), true);
    // Exact match, not substring/prefix: a "My Movies" heading must not be
    // hidden by the "My Media" entry.
    assert.strictEqual(widget.headingMatches(["My Media"], "My Movies"), false);
    assert.strictEqual(widget.headingMatches(["My Media"], "Media"), false);
    assert.strictEqual(widget.headingMatches(["My Media"], "My"), false);
    // A heading off the hide list stays visible; an empty list hides nothing.
    assert.strictEqual(widget.headingMatches(["My Media"], "Next Up"), false);
    assert.strictEqual(widget.headingMatches([], "My Media"), false);
});

test("headingMatches trims whitespace on both sides", () => {
    // Normalisation contract from spec #14 / ADR-0002: trim whitespace on
    // both sides before comparing — the rendered heading may carry padding,
    // and so may the admin's hide-list entries.
    assert.strictEqual(widget.headingMatches(["My Media"], "  My Media  "), true);
    assert.strictEqual(widget.headingMatches(["My Media"], "\tMy Media\n"), true);
    assert.strictEqual(widget.headingMatches(["  My Media "], "My Media"), true);
    assert.strictEqual(widget.headingMatches(["My Media"], "My Media "), true);
    // Trimming must not loosen the match into a substring match.
    assert.strictEqual(widget.headingMatches(["My Media"], " My Movies "), false);
});

test("stockCardMarkup emits the skeleton structure for a movie card (contract §1.1)", () => {
    // Expected markup from /tmp/opencode/watchwise-v020-card-contract.md §1.1 (lines 56-84)
    // and §5.3 field mapping (Kind→data-type, Id→data-id, Name→title line).
    const candidate = {
        Id: "movie-123",
        Kind: "Movie",
        Name: "Severance",
        ServerId: "server-abc"
    };

    const markup = widget.stockCardMarkup(candidate, 0);

    // Outer div contract (§1.2 attribute table)
    assert.match(markup, /data-index="0"/);
    assert.match(markup, /data-isfolder="false"/);
    assert.match(markup, /data-serverid="server-abc"/);
    assert.match(markup, /data-id="movie-123"/);
    assert.match(markup, /data-type="Movie"/);
    assert.match(markup, /data-mediatype="Video"/);
    assert.match(markup, /data-prefix="SEV"/);  // No SortName here: first 3 chars of Name, uppercased (fallback)
    assert.match(markup, /class="card portraitCard card-hoverable card-withuserdata"/);

    // Structure (§1.1 skeleton)
    assert.match(markup, /<div class="cardBox cardBox-bottompadded">/);
    assert.match(markup, /<div class="cardScalable">/);
    assert.match(markup, /<div class="cardPadder cardPadder-portrait"><\/div>/);

    // Content anchor (§1.3)
    assert.match(markup, /href="#\/details\?id=movie-123&amp;serverId=server-abc"/);
    assert.match(markup, /data-action="link"/);
    assert.match(markup, /class="cardImageContainer coveredImage cardContent itemAction lazy"/);
    assert.match(markup, /aria-label="Severance"/);

    // Footer text lines (§1.4): the title line is the stock textActionButton
    // anchor (pinned in full by the dedicated test below).
    assert.match(markup, /<div class="cardFooter cardFooter-transparent">/);
    assert.match(markup, /<div class='cardText cardTextCentered cardText-first'><bdi><a [^>]*class="itemAction textActionButton"[^>]*>Severance<\/a><\/bdi><\/div>/);
});

test("stockCardMarkup emits the footer title as the stock textActionButton anchor (§1.4.1, review SPEC-F2)", () => {
    // Review SPEC-F2 decision: emit the anchor. Contract §1.4.1 (lines
    // 184-195): the title line is ALWAYS a link via getTextActionButton
    // (cardBuilder.js:617-634) — an anchor carrying getShortcutAttributesHtml
    // attrs (shortcuts.js:465-474), class "itemAction textActionButton",
    // escaped title + body, data-action="link", wrapped in <bdi> by
    // getCardTextLines (cardBuilder.js:288-290). On the stock path the
    // native per-container delegation navigates it; on the fallback path
    // resolveCardAction resolves it (itemAction self-check-first). A
    // plain-text title would be a dead click on the stock path (the widget
    // attaches no click handler of its own there).
    //
    // Deliberate attribute decisions (§1.4.1 artifact note): data-mediatype
    // is emitted as "Video" — candidates are Movie/Series Video items — and
    // data-channelid is OMITTED: stock interpolates item.ChannelId
    // unconditionally and emits the literal "undefined" for items without a
    // channel (shortcuts.js:466); only Photo/Program delegation reads it,
    // so a clean omission beats replicating the artifact.
    const candidate = {
        Id: "movie-123",
        Kind: "Movie",
        Name: "Severance",
        ServerId: "server-abc"
    };

    const markup = widget.stockCardMarkup(candidate, 0);

    assert.ok(
        markup.includes(
            "<div class='cardText cardTextCentered cardText-first'><bdi>" +
            '<a href="#/details?id=movie-123&amp;serverId=server-abc"' +
            ' data-id="movie-123" data-serverid="server-abc" data-type="Movie" data-mediatype="Video" data-isfolder="false"' +
            ' class="itemAction textActionButton" title="Severance" data-action="link">Severance</a>' +
            "</bdi></div>"
        ),
        "title line is the stock textActionButton anchor, bdi-wrapped, stock attribute order"
    );
    assert.ok(!markup.includes("data-channelid"), "data-channelid omitted (stock 'undefined' artifact, §1.4.1)");

    // Series cards emit the same anchor shape with data-type="Series".
    const seriesMarkup = widget.stockCardMarkup(
        { Id: "series-9", Kind: "Series", Name: "Dark Matter", ServerId: "server-abc" },
        0
    );
    assert.ok(
        seriesMarkup.includes('data-type="Series" data-mediatype="Video" data-isfolder="false" class="itemAction textActionButton" title="Dark Matter" data-action="link"'),
        "series title anchor carries data-type=Series"
    );
});

test("stockCardMarkup derives data-prefix from SortName, falling back to Name (contract §1.1, review F3)", () => {
    // Contract §1.1 (cardBuilder.js:942-948, 988): data-prefix is the first
    // 3 chars of SortName || Name, uppercased — the same source stock uses
    // for alphabetical grouping. The wire now carries SortName (the SPEC-F1
    // pipeline), so the prefix prefers it; a candidate without one falls
    // back to Name (the skeleton test above pins that path).
    const withSortName = widget.stockCardMarkup(
        { Id: "movie-456", Kind: "Movie", Name: "Arrival", SortName: "Zephyr", ServerId: "server-abc" },
        0
    );
    assert.match(withSortName, /data-prefix="ZEP"/);

    const withoutSortName = widget.stockCardMarkup(
        { Id: "movie-789", Kind: "Movie", Name: "Severance", ServerId: "server-abc" },
        0
    );
    assert.match(withoutSortName, /data-prefix="SEV"/);
});

test("stockCardMarkup emits the stock lazy-image data-src on the content anchor (§1.3, ticket #21)", () => {
    // Ticket #21 demo finding (AC-c): the stock lazy-image contract is
    // `lazy` class + data-src URL (cardBuilder.js:873, contract §1.3 lines
    // 138-143); sections hydrate it post-insert via imageLoader.lazyChildren.
    // The band rendered blank posters because the anchor carried `lazy` but
    // no data-src. Pin the emitted URL shape: /Items/{Id}/Images/Primary,
    // the same endpoint the server demonstrably serves (HTTP 200, no auth
    // on open instances) and that the hero backdrop path already uses.
    const candidate = {
        Id: "1c0c5e3675701b5ed4cb746536ba91e4",
        Kind: "Movie",
        Name: "Grandma's Clock",
        ServerId: "server-abc"
    };
    const markup = widget.stockCardMarkup(candidate, 0);
    assert.match(
        markup,
        /class="cardImageContainer coveredImage cardContent itemAction lazy" data-src="\/Items\/1c0c5e3675701b5ed4cb746536ba91e4\/Images\/Primary"/
    );

    // Series cards share the anchor emission — the endpoint is type-agnostic.
    const seriesMarkup = widget.stockCardMarkup(
        { Id: "series-9", Kind: "Series", Name: "Red Planet Station", ServerId: "server-abc" },
        1
    );
    assert.match(seriesMarkup, /data-src="\/Items\/series-9\/Images\/Primary"/);
});

test("stockCardMarkup falls back to the signed-in server's id when the candidate carries no ServerId (ticket #21)", () => {
    // Ticket #21 demo finding (AC-d): the Rows envelope's CandidateDto has no
    // ServerId (RowDto.cs), and an empty data-serverid makes the stock play
    // branch bail silently — verified live against the validation instance:
    // patching the attribute to the real server id made the band play click
    // start playback (video element + playbackstart). §5.3 sources ServerId
    // "from the active server", and the widget already reads the signed-in
    // credentials (openDetail's serverId source) — resolve from there.
    const savedWindow = global.window;
    try {
        global.window = {
            localStorage: {
                getItem: function (key) {
                    return key === "jellyfin_credentials"
                        ? JSON.stringify({
                            Servers: [{
                                Id: "75d24c2b-0000-0000-0000-000000000001",
                                UserId: "user-1",
                                AccessToken: "token-1",
                                DateLastAccessed: new Date().toISOString()
                            }]
                        })
                        : null;
                }
            }
        };
        const markup = widget.stockCardMarkup({ Id: "movie-7", Kind: "Movie", Name: "Arrival" }, 0);
        assert.match(markup, /data-serverid="75d24c2b-0000-0000-0000-000000000001"/);
        assert.ok(
            markup.includes('href="#/details?id=movie-7&amp;serverId=75d24c2b-0000-0000-0000-000000000001"'),
            "route href carries the active server id"
        );

        // The envelope value still wins when present (§5.3 mapping keeps it).
        const explicit = widget.stockCardMarkup(
            { Id: "movie-8", Kind: "Movie", Name: "Contact", ServerId: "server-explicit" },
            1
        );
        assert.match(explicit, /data-serverid="server-explicit"/);

        // No signed-in credentials: the attribute stays empty — never the
        // string "undefined" leaking through escapeHtml.
        global.window = undefined;
        const anon = widget.stockCardMarkup({ Id: "movie-9", Kind: "Movie", Name: "Anon" }, 2);
        assert.match(anon, /data-serverid=""/);
    } finally {
        global.window = savedWindow;
    }
});

test("stockCardMarkup emits parent-title line for Series cards (Watchwise extension)", () => {
    // Ticket #18 AC: "Series cards carry the parent title; movie cards do not."
    // Contract §1.4.2 (lines 196-204): stock emits NO parent-title line for Series
    // items (only Episode/Season cards have SeriesName). Watchwise must emit this
    // as an intentional extension using the cardText-secondary pattern.
    const candidate = {
        Id: "series-456",
        Kind: "Series",
        Name: "Severance",
        ParentTitle: "Innie's Journey",  // Watchwise extension field
        ServerId: "server-abc"
    };

    const markup = widget.stockCardMarkup(candidate, 1);

    // Title line first (§1.4: first rendered line gets cardText-first; the
    // title is the stock textActionButton anchor, pinned in full above)
    assert.match(markup, /<div class='cardText cardTextCentered cardText-first'><bdi><a [^>]*class="itemAction textActionButton"[^>]*>Severance<\/a><\/bdi><\/div>/);

    // Parent-title line second (§1.4: subsequent lines get cardText-secondary)
    // Note: apostrophe is escaped to &#39; per §1.8 escape-html set
    assert.match(markup, /<div class='cardText cardTextCentered cardText-secondary'><bdi>Innie&#39;s Journey<\/bdi><\/div>/);

    // Movie cards should NOT have parent-title line
    const movieCandidate = {
        Id: "movie-789",
        Kind: "Movie",
        Name: "Arrival",
        ServerId: "server-abc"
    };
    const movieMarkup = widget.stockCardMarkup(movieCandidate, 2);
    assert.ok(!movieMarkup.includes("cardText-secondary"), "Movie cards should not emit parent-title line");
});

test("stockCardMarkup emits year line for Movie and Series cards (§1.4.3)", () => {
    // Contract §1.4.3 (lines 205-210): the year line emits the candidate's
    // year (Year -> ProductionYear, §5.3). Stock's range variants (Series
    // "Continuing" -> "{0} - Present", EndDate -> "start - end") need fields
    // outside the v0.2.0 candidate pipeline (CandidateDto carries no
    // Status/EndDate), so Movie and Series both emit the simple single-year
    // case (F4: comment aligned with what stockCardMarkup actually does).
    // Movie with year
    const movie = {
        Id: "movie-101",
        Kind: "Movie",
        Name: "Arrival",
        Year: 2016,
        ServerId: "server-abc"
    };
    const movieMarkup = widget.stockCardMarkup(movie, 0);
    assert.match(movieMarkup, /<div class='cardText cardTextCentered cardText-first'><bdi><a [^>]*class="itemAction textActionButton"[^>]*>Arrival<\/a><\/bdi><\/div>/);
    assert.match(movieMarkup, /<div class='cardText cardTextCentered cardText-secondary'><bdi>2016<\/bdi><\/div>/);

    // Series with year
    const series = {
        Id: "series-102",
        Kind: "Series",
        Name: "Severance",
        Year: 2024,
        ServerId: "server-abc"
    };
    const seriesMarkup = widget.stockCardMarkup(series, 1);
    assert.match(seriesMarkup, /<div class='cardText cardTextCentered cardText-first'><bdi><a [^>]*class="itemAction textActionButton"[^>]*>Severance<\/a><\/bdi><\/div>/);
    assert.match(seriesMarkup, /<div class='cardText cardTextCentered cardText-secondary'><bdi>2024<\/bdi><\/div>/);

    // No year → no year line
    const noYear = {
        Id: "movie-103",
        Kind: "Movie",
        Name: "Unknown Year",
        ServerId: "server-abc"
    };
    const noYearMarkup = widget.stockCardMarkup(noYear, 2);
    // Should have title line but no year line after it
    assert.match(noYearMarkup, /<div class='cardText cardTextCentered cardText-first'><bdi><a [^>]*class="itemAction textActionButton"[^>]*>Unknown Year<\/a><\/bdi><\/div>/);
    assert.ok(!noYearMarkup.match(/cardText-secondary.*\d{4}/), "Should not emit year line when Year is missing");
});

// ---- Ticket #20: native click + play delegation (Seam A2) ----

test("stockCardMarkup emits the play overlay button inside cardScalable, after the anchor (§1.6)", () => {
    // Overlay variant decision (ticket #20 deliverable 1): the mobile-style
    // play button. Source: contract note §1.6 (cardBuilder.js:828-843) —
    // class base "cardOverlayButton cardOverlayButton-br itemAction",
    // data-action="play", title "Play", icon span
    // "material-icons cardOverlayButtonIcon play_arrow" aria-hidden="true";
    // recentlyAdded.ts:92 passes overlayPlayButton:true for the movies/tvshows
    // sections, so stock home sections emit exactly this button for Video items.
    // Placement (§1.6, line 264): inside cardScalable, after the anchor
    // (cardBuilder.js:988 order: content anchor, then overlayButtons).
    const candidate = {
        Id: "movie-123",
        Kind: "Movie",
        Name: "Severance",
        ServerId: "server-abc"
    };

    const markup = widget.stockCardMarkup(candidate, 0);

    // The button, attribute-for-attribute per §1.6 (cardBuilder.js:842).
    assert.ok(
        markup.includes(
            '<button is="paper-icon-button-light" class="cardOverlayButton cardOverlayButton-br itemAction" data-action="play" title="Play"><span class="material-icons cardOverlayButtonIcon play_arrow" aria-hidden="true"></span></button>'
        ),
        "play overlay button must match the §1.6 mobile variant exactly"
    );

    // Placement: after the content anchor's close, inside cardScalable —
    // the anchor opens before the button, the button closes before the
    // cardScalable close (which precedes the cardFooter).
    const anchorClose = markup.indexOf("</a>");
    const buttonStart = markup.indexOf('<button is="paper-icon-button-light"');
    const buttonEnd = markup.indexOf("</span></button>");
    const scalableClose = markup.indexOf("</div>", markup.indexOf('class="cardFooter'));
    assert.ok(anchorClose !== -1 && buttonStart > anchorClose, "play button sits after the content anchor");
    assert.ok(buttonEnd < scalableClose, "play button sits inside cardScalable (before the footer)");
});

test("stockCardMarkup emits the full delegation attribute set per media type (§2.2, §5.2)", () => {
    // Ticket #20 deliverable 2: every attribute the note's executeAction
    // path reads must be present on Watchwise cards, for Movie and Series.
    // Identity contract (§2.3 table, shortcuts.js:187-205): data-id,
    // data-serverid, data-type, data-isfolder — the delegation compares
    // data-isfolder === 'true' (shortcuts.js:199), so the string "false"
    // is the contract, not a boolean. Clickables (§5.2): the content anchor
    // carries class itemAction + data-action="link" + the route href
    // (§1.3), and the play overlay button carries class itemAction +
    // data-action="play". Expected literals from the contract note.
    const movie = { Id: "movie-1", Kind: "Movie", Name: "Arrival", ServerId: "server-abc" };
    const series = { Id: "series-2", Kind: "Series", Name: "Severance", ServerId: "server-abc" };

    for (const candidate of [movie, series]) {
        const markup = widget.stockCardMarkup(candidate, 0);

        // Card-root identity attributes (§1.2 / §5.2 minimum set).
        assert.match(markup, new RegExp('data-id="' + candidate.Id + '"'));
        assert.match(markup, /data-serverid="server-abc"/);
        assert.match(markup, new RegExp('data-type="' + candidate.Kind + '"'));
        assert.match(markup, /data-isfolder="false"/, "data-isfolder is the string contract (delegation compares === 'true')");
        assert.match(markup, /data-mediatype="Video"/);
        assert.match(markup, /data-prefix="[A-Z]{3}"/);

        // Clickable 1: the content anchor (§1.3) — itemAction + link + route href.
        assert.ok(
            markup.includes('data-action="link"'),
            "content anchor carries data-action=link"
        );
        assert.ok(
            markup.includes('class="cardImageContainer coveredImage cardContent itemAction lazy"'),
            "content anchor carries the itemAction class"
        );
        assert.ok(
            markup.includes('href="#/details?id=' + candidate.Id + '&amp;serverId=server-abc"'),
            "content anchor href is the §1.3 route URL"
        );

        // Clickable 2: the play overlay button (§1.6) — itemAction + play.
        assert.ok(
            markup.includes('class="cardOverlayButton cardOverlayButton-br itemAction" data-action="play"'),
            "play button carries itemAction + data-action=play"
        );
    }

    // Movie vs Series distinction: the kind drives the native play switch
    // (§2.3: data-type routes Movie play and Series next-up resolution),
    // and only Series carries the parent-title line (§1.4.2 Watchwise extension).
    assert.ok(widget.stockCardMarkup(movie, 0).includes('data-type="Movie"'));
    assert.ok(widget.stockCardMarkup(series, 0).includes('data-type="Series"'));
    assert.ok(!widget.stockCardMarkup(movie, 0).includes("cardText-secondary"));
});

// Fake DOM faithful to the dom.js semantics the clones mirror: an element is
// {classList:{contains}, getAttribute, parentNode}. parentWithClass/
// parentWithAttribute check the element passed in FIRST, then walk up
// parentNode, returning null at the root (dom.js:13-23, 69-82).
function fakeElement(classNames, attributes, parentNode) {
    return {
        classList: {
            contains: function (name) {
                return classNames.indexOf(name) !== -1;
            }
        },
        getAttribute: function (name) {
            return Object.prototype.hasOwnProperty.call(attributes, name) ? attributes[name] : null;
        },
        parentNode: parentNode || null
    };
}

test("parentWithClass/parentWithAttribute clones walk up ancestors faithfully (dom.js:13-23, 69-82)", () => {
    // Ticket #20 deliverable 3: the fallback path re-implements the stock
    // click resolution, so the two ancestor-walk helpers must match dom.js
    // exactly — including the self-check-first order and the null-at-root
    // termination (parentWithAttribute additionally stops when the parent
    // has no getAttribute, dom.js:19-21).
    const root = fakeElement(["card"], { "data-id": "card-1" });
    const scalable = fakeElement(["cardScalable"], {}, root);
    const button = fakeElement(["cardOverlayButton", "itemAction"], { "data-action": "play" }, scalable);
    const icon = fakeElement(["material-icons"], {}, button);

    // parentWithClass: the element passed in is checked first ...
    assert.strictEqual(widget.parentWithClass(button, "itemAction"), button);
    // ... then ancestors ...
    assert.strictEqual(widget.parentWithClass(icon, "itemAction"), button);
    assert.strictEqual(widget.parentWithClass(icon, "card"), root);
    // ... and null at the root when no ancestor carries the class.
    assert.strictEqual(widget.parentWithClass(root, "itemAction"), null);

    // parentWithAttribute: walks up until the attribute exists ...
    assert.strictEqual(widget.parentWithAttribute(icon, "data-id"), root);
    // ... checks the element passed in first ...
    assert.strictEqual(widget.parentWithAttribute(button, "data-action"), button);
    // ... exact-value match when a value is given (dom.js:15) ...
    assert.strictEqual(widget.parentWithAttribute(icon, "data-action", "play"), button);
    assert.strictEqual(widget.parentWithAttribute(icon, "data-action", "link"), null);
    // ... and null at the root.
    assert.strictEqual(widget.parentWithAttribute(root, "data-action"), null);
});

test("resolveCardAction resolves play/link clicks to the card identity (§2.2, §2.3)", () => {
    // shortcuts.js:404-426 flow: parentWithClass(target, 'itemAction') →
    // data-action (walk up with parentWithAttribute when missing) →
    // identity from the itemAction element's data-id, walking up when
    // missing (executeAction, shortcuts.js:222-226). Watchwise cards put
    // identity on the card root (§5.2 minimum set): the play button and the
    // content anchor carry no data-id of their own, so resolution walks up
    // to the root. Clicks on the button's icon span resolve through the
    // same ancestor walk.
    const root = fakeElement(["card"], {
        "data-id": "movie-123",
        "data-serverid": "server-abc",
        "data-type": "Movie",
        "data-isfolder": "false"
    });
    const scalable = fakeElement(["cardScalable"], {}, root);
    const playButton = fakeElement(
        ["cardOverlayButton", "cardOverlayButton-br", "itemAction"],
        { "data-action": "play" },
        scalable
    );
    const playIcon = fakeElement(["material-icons", "cardOverlayButtonIcon", "play_arrow"], {}, playButton);
    const anchor = fakeElement(
        ["cardImageContainer", "coveredImage", "cardContent", "itemAction", "lazy"],
        { "data-action": "link" },
        scalable
    );

    // Play button — clicked on the button itself or on its icon span.
    assert.deepEqual(widget.resolveCardAction(playButton), { itemId: "movie-123", action: "play" });
    assert.deepEqual(widget.resolveCardAction(playIcon), { itemId: "movie-123", action: "play" });

    // Content anchor (§1.3 route link).
    assert.deepEqual(widget.resolveCardAction(anchor), { itemId: "movie-123", action: "link" });
});

test("resolveCardAction: the itemAction element's own identity wins; a missing data-action walks up (§2.2)", () => {
    // Stock's footer textActionButton carries its own identity (e.g. a
    // Series link inside an Episode card, cardBuilder.js:393-400 / §2.4):
    // executeAction reads data-id from the itemAction element itself
    // (shortcuts.js:222) and never walks up when it is present.
    const seriesRoot = fakeElement(["card"], { "data-id": "series-9", "data-type": "Episode" });
    const episodeLink = fakeElement(
        ["cardText", "itemAction", "textActionButton"],
        { "data-id": "series-2", "data-action": "link" },
        seriesRoot
    );
    assert.deepEqual(widget.resolveCardAction(episodeLink), { itemId: "series-2", action: "link" });

    // An itemAction element with no data-action of its own: stock walks up
    // with parentWithAttribute('data-action') (shortcuts.js:410-412) and
    // takes the ancestor's action; identity still walks up from the
    // itemAction element itself (shortcuts.js:222-226), not from the
    // action element.
    const wrapper = fakeElement(["actionWrap"], { "data-action": "play" }, seriesRoot);
    const inner = fakeElement(["itemAction"], {}, wrapper);
    assert.deepEqual(widget.resolveCardAction(inner), { itemId: "series-9", action: "play" });

    // ... and when no ancestor carries data-action either, the action
    // stays null (the handler treats it as "do nothing", §2.2 step 3).
    const bare = fakeElement(["itemAction"], {}, seriesRoot);
    assert.deepEqual(widget.resolveCardAction(bare), { itemId: "series-9", action: null });
});

test("resolveCardAction: 'none' actions pass through; non-itemAction clicks resolve to null (§2.2 step 3)", () => {
    // shortcuts.js:418 filters ItemAction.None ('none',
    // src_constants_itemAction.ts:16): the click never reaches
    // executeAction. The clone returns the action as-is so the handler can
    // apply the same filter — ticket #20 acceptance: data-action="none"
    // controls (playstate/rating badges) never trigger a card action.
    const root = fakeElement(["card"], { "data-id": "movie-1" });
    const badge = fakeElement(["itemAction", "indicator"], { "data-action": "none" }, root);
    assert.deepEqual(widget.resolveCardAction(badge), { itemId: "movie-1", action: "none" });

    // A click with no itemAction ancestor (card body, footer text, rail
    // heading) resolves to null — the fallback handler's body-click path.
    const bodyText = fakeElement(["cardText-secondary"], {}, root);
    assert.strictEqual(widget.resolveCardAction(bodyText), null);
});

test("resolveCardAction: unresolvable identity yields itemId null — defensive over stock (§2.3)", () => {
    // Stock would throw here: parentWithAttribute returns null at the root
    // and executeAction then dereferences card.getAttribute (shortcuts.js:
    // 224-225). The clone guards. Watchwise cards always carry data-id on
    // the root (§5.2), so this only fires on contract drift — and then the
    // handler must not navigate rather than throw.
    const orphan = fakeElement(["itemAction"], { "data-action": "play" });
    assert.deepEqual(widget.resolveCardAction(orphan), { itemId: null, action: "play" });
});

// ---- Ticket #19: feature-detect + stock-row rendering (Seam A2) ----

test("decideStockCardPath picks the stock path when every known stock signal is present", () => {
    // Ticket #19 AC: "Feature detection probes known stock card classes at
    // runtime". Signals named by the ticket + contract note §5.4/§4:
    // - itemsContainerRegistered: the emby-itemscontainer definition is
    //   present in the synchronous custom-element registry (OQ-1; the
    //   contract note §5.1 DOM-probe form is rejected — see widget.js
    //   probeStockCardSignals)
    // - cardBox / cardScalable / cardPadder-portrait: stock card contract
    //   classes styled by the stock stylesheet (§4 feature-detect implication).
    // Expected outcome from the ticket spec: all signals present → stock path.
    const probe = {
        itemsContainerRegistered: true,
        cardBox: true,
        cardScalable: true,
        cardPadderPortrait: true
    };
    assert.strictEqual(widget.decideStockCardPath(probe), "stock");
});

test("decideStockCardPath falls back when any known stock signal is missing", () => {
    // Ticket #19 AC: "absence falls back to built-in styling + admin warning
    // log". Drift policy (ADR-0002): a jellyfin-web upgrade that removes or
    // renames the contract classes must not leave unstyled tiles.
    const allPresent = {
        itemsContainerRegistered: true,
        cardBox: true,
        cardScalable: true,
        cardPadderPortrait: true
    };
    const signalKeys = Object.keys(allPresent);
    for (const key of signalKeys) {
        const drifted = Object.assign({}, allPresent);
        drifted[key] = false; // simulated drift: this signal absent
        assert.strictEqual(
            widget.decideStockCardPath(drifted),
            "fallback",
            "missing " + key + " must fall back"
        );
        const absent = Object.assign({}, allPresent);
        delete absent[key]; // signal not even reported by the probe
        assert.strictEqual(
            widget.decideStockCardPath(absent),
            "fallback",
            "absent " + key + " must fall back"
        );
    }
    // Defensive: an unreadable probe (no DOM signals at all) also falls back.
    assert.strictEqual(widget.decideStockCardPath(null), "fallback");
    assert.strictEqual(widget.decideStockCardPath(undefined), "fallback");
});

test("rowContainerMarkup builds the stock overflow-row container (contract §3.3, §2.1)", () => {
    // Contract note §3.3 (libraryTiles.ts:21-22): stock horizontal rows wrap
    // their cards in an emby-itemscontainer inside the row; §2.1: the click
    // delegation is registered per-container (attachedCallback), and stock
    // usage is <div is="emby-itemscontainer" class="itemsContainer …">.
    // Ticket #19 AC: cards render inside the stock section container element,
    // inheriting stock sizing/shape/margins/radius/hover.
    const markup = widget.rowContainerMarkup("stock", '<div class="card"></div>');

    // The is="emby-itemscontainer" host element (delegation + upgrade target).
    assert.match(markup, /^<div is="emby-itemscontainer" /);
    // Stock row classes (§3.3 overflow variant): itemsContainer + the home
    // row's scroll/focus classes.
    assert.match(markup, /class="itemsContainer scrollSlider focuscontainer-x"/);
    // The cards ride inside the container.
    assert.ok(markup.includes('<div class="card"></div>'), "cards must be inside the container");
    assert.ok(markup.endsWith("</div>"), "container must be closed");
});

test("rowContainerMarkup falls back to a plain itemsContainer div when the probe fails (§5.1)", () => {
    // Contract note §5.1: when the emby-itemscontainer upgrade probe fails,
    // fall back to a plain <div class="itemsContainer"> + Watchwise-owned
    // listener. Ticket #19 deliverable 3: the drift path must never depend
    // on the stock custom element (it may be unregistered/renamed — the very
    // drift the probe detected).
    const markup = widget.rowContainerMarkup("fallback", '<div class="card"></div>');

    // Plain div: no is="emby-itemscontainer" host attribute.
    assert.ok(!markup.includes("emby-itemscontainer"), "fallback container must not use the stock custom element");
    assert.match(markup, /^<div /);
    // The stock flex-layout class still applies (card.scss:33-35).
    assert.match(markup, /class="itemsContainer/);
    assert.ok(markup.includes('<div class="card"></div>'), "cards must be inside the container");
    assert.ok(markup.endsWith("</div>"), "container must be closed");
});

test("rowContainerMarkup degrades an unknown mode to the fallback container (review S8)", () => {
    // S8: decideStockCardPath can only return "stock"/"fallback", but the
    // guard keeps the contract explicit — an unknown mode must never yield
    // undefined markup for innerHTML, and it degrades to the safe side: the
    // fallback container (Watchwise-owned styling, no stock dependency).
    const markup = widget.rowContainerMarkup("nonsense", '<div class="card"></div>');
    assert.ok(markup, "unknown mode must not return undefined");
    assert.match(markup, /class="itemsContainer ww-fallback"/);
    assert.ok(!markup.includes("emby-itemscontainer"), "unknown mode must not use the stock custom element");
});

test("the drift path ships a §4-derived CSS subset and a Watchwise-prefixed admin warning", () => {
    // Ticket #19 deliverable 3: when the probe fails, render with
    // Watchwise-owned CSS approximating the stock look (values derived from
    // contract note §4's table) and log a warning for the admin with a clear
    // "Watchwise" prefix — the home never shows unstyled tiles.
    const css = widget.fallbackCardCss();

    // Expected literals from contract note §4 (lines 473-488, cross-checked
    // against the compiled v12.4 bundle), not recomputed from the widget:
    // - card margin:            .cardBox{margin:.6em}          (§4 row "Card margin")
    // - portrait aspect:        .cardPadder-portrait 150%      (§4 row "Portrait aspect")
    // - hover/focus scale:      scale(1.07)                    (§4 row "Hover/focus scale")
    // - image/content radius:   .2em                           (§4 row "Image radius")
    // - footer padding:         .3em .3em .5em .3em            (§4 row "Footer padding")
    // - text line padding:      .06em 2px                      (§4 row "Text lines")
    // - portrait base width:    33.33%                         (§4 row "Portrait widths")
    assert.ok(css.includes("margin:.6em"), "card margin .6em (§4)");
    assert.ok(css.includes("padding-bottom:150%"), "portrait padder 150% (§4)");
    assert.ok(css.includes("scale(1.07)"), "hover scale 1.07 (§4)");
    assert.ok(css.includes("border-radius:.2em"), "image radius .2em (§4)");
    assert.ok(css.includes("padding:.3em .3em .5em .3em"), "footer padding (§4)");
    assert.ok(css.includes("padding:.06em 2px"), "card text padding (§4)");
    assert.ok(css.includes("width:33.33%"), "portrait base width (§4)");

    // Scoping: every rule is anchored under the band marker class so the
    // subset can never leak into the stock home's own sections.
    css.split("\n").forEach(function (line) {
        const trimmed = line.trim();
        if (trimmed === "") {
            return;
        }
        if (trimmed.startsWith("@media")) {
            assert.ok(trimmed.includes(".watchwiseRow"), "media rule stays scoped: " + trimmed);
        } else {
            assert.ok(trimmed.startsWith(".watchwiseRow"), "rule stays scoped: " + trimmed);
        }
    });

    // Admin warning (ticket #19 AC + user story 7): a clear "Watchwise"
    // prefix so the admin can find the drift in the browser console.
    assert.ok(widget.fallbackWarning.indexOf("Watchwise") === 0, "warning carries the Watchwise prefix");
    assert.ok(widget.fallbackWarning.length > 0);
});

test("the fallback CSS subset covers the play overlay button (§1.6 markup styled with §4 values)", () => {
    // Ticket #20: the play overlay button is emitted in both render modes, so
    // the drift path's §4-derived CSS subset must style it — the stock
    // stylesheet is absent by definition on this path. Expected literals from
    // contract note §1.6 (markup) + §4 / compiled v12.4 bundle (values):
    // - position:    .cardOverlayButton-br{bottom:0;position:absolute} +
    //                [dir=ltr] right:0        (card.scss:458-466, compiled)
    // - button base: .cardOverlayButton{color:rgba(255,255,255,.76);
    //                margin:0;z-index:1;padding:.75em;font-size:88%}
    //                (card.scss:445-456, compiled)
    // - chrome reset: border:0;background:transparent;cursor:pointer —
    //                stock gets these from the paper-icon-button-light
    //                element styles (compiled: background:transparent;
    //                border:0;cursor:pointer), unreachable on the drift path.
    // - icon circle: .cardOverlayButtonIcon{background-color:rgba(0,0,0,.7);
    //                border-radius:100em;width:1.5em;height:1.5em;
    //                font-size:1.6695652174em}   (card.scss:471-481, compiled)
    // - glyph:       font-family:Material Icons + ligatures
    //                (.material-icons rule, stock-1133.css chunk — the font
    //                chunk is separate from the card stylesheet, but declaring
    //                it here keeps the glyph correct even if that chunk drifts)
    const css = widget.fallbackCardCss();
    const lines = css.split("\n");
    const ruleFor = function (selector) {
        return lines.find(function (line) { return line.includes(selector); }) || "";
    };

    const brRule = ruleFor(".cardOverlayButton-br");
    assert.ok(brRule.includes("position:absolute"), "overlay button positioning (§4)");
    assert.ok(brRule.includes("bottom:0"), "overlay button bottom:0 (§4)");
    assert.ok(brRule.includes("right:0"), "overlay button right:0, ltr (§4)");

    const btnRule = ruleFor(".cardOverlayButton{");
    assert.ok(btnRule.includes("rgba(255,255,255,.76)"), "overlay button colour (§4)");
    assert.ok(btnRule.includes("padding:.75em"), "overlay button padding (§4)");
    assert.ok(btnRule.includes("z-index:1"), "overlay button z-index (§4)");
    assert.ok(btnRule.includes("border:0"), "button chrome reset: border");
    assert.ok(btnRule.includes("background:transparent"), "button chrome reset: background");
    assert.ok(btnRule.includes("cursor:pointer"), "button chrome reset: cursor");

    const iconRule = ruleFor(".cardOverlayButtonIcon");
    assert.ok(iconRule.includes("background-color:rgba(0,0,0,.7)"), "icon circle background (§4)");
    assert.ok(iconRule.includes("border-radius:100em"), "icon circle radius (§4)");
    assert.ok(iconRule.includes("width:1.5em"), "icon circle width (§4)");
    assert.ok(iconRule.includes("height:1.5em"), "icon circle height (§4)");
    assert.ok(iconRule.includes("font-size:1.6695652174em"), "icon font-size (compiled)");
    assert.ok(iconRule.includes("font-family:Material Icons"), "glyph font family (stock-1133.css)");
});

test("the fallback CSS subset covers the footer title anchor (§1.4.1 markup, compiled values)", () => {
    // Review SPEC-F2: the title anchor is emitted in both render modes, so
    // the drift path's CSS subset must reset its UA chrome — the stock
    // stylesheet is absent by definition on this path. Values from the
    // compiled v12.4 bundle (.textActionButton rules): inherited colour/
    // font, transparent background, no border/padding, pointer cursor, no
    // outline, no decoration, vertical-align middle; hover underlines like
    // stock. Line overflow/ellipsis stay on the .cardText rules (the anchor
    // is inline inside the centred line div).
    const css = widget.fallbackCardCss();
    const lines = css.split("\n");
    const ruleFor = function (selector) {
        return lines.find(function (line) { return line.includes(selector); }) || "";
    };

    const titleRule = ruleFor(".textActionButton{");
    assert.ok(titleRule.includes("color:inherit"), "title anchor inherits colour (compiled)");
    assert.ok(titleRule.includes("text-decoration:none"), "title anchor no underline (compiled)");
    assert.ok(titleRule.includes("background:transparent"), "title anchor chrome reset: background");
    assert.ok(titleRule.includes("border:0"), "title anchor chrome reset: border");
    assert.ok(titleRule.includes("padding:0"), "title anchor chrome reset: padding");
    assert.ok(titleRule.includes("cursor:pointer"), "title anchor chrome reset: cursor");
    assert.ok(titleRule.includes("outline:none"), "title anchor chrome reset: outline");
    assert.ok(titleRule.includes("vertical-align:middle"), "title anchor vertical-align (compiled)");

    const hoverRule = ruleFor(".textActionButton:hover");
    assert.ok(hoverRule.includes("text-decoration:underline"), "title anchor hover underline (compiled)");
});

test("stockCardMarkup escapes special characters in text and attribute contexts (§1.8)", () => {
    // Contract §1.8 (lines 305-311): escape-html set is " ' & < >
    // All dynamic text/attribute values must be escaped.
    // Kind "Series" so the ParentTitle field actually emits (§1.4.2): the
    // test asserts real escaped output, not a dead fixture field (S10).
    const candidate = {
        Id: 'id"with"quotes',
        Kind: "Series",
        Name: "The <Important> Film & Co's \"Masterpiece\"",
        ServerId: "server'abc",
        Year: 2024,
        ParentTitle: "Test & <Verify>"
    };

    const markup = widget.stockCardMarkup(candidate, 0);

    // Attribute escaping: data-id, data-serverid, data-prefix
    assert.match(markup, /data-id="id&quot;with&quot;quotes"/);
    assert.match(markup, /data-serverid="server&#39;abc"/);
    assert.match(markup, /data-prefix="THE"/);

    // Text escaping: Name in the title anchor (title attribute AND body)
    // and in the content anchor's aria-label
    const escapedName = "The &lt;Important&gt; Film &amp; Co&#39;s &quot;Masterpiece&quot;";
    assert.ok(
        markup.includes('class="itemAction textActionButton" title="' + escapedName + '" data-action="link">' + escapedName + "</a>"),
        "title anchor escapes its text in both attribute and body contexts"
    );
    assert.match(markup, /aria-label="The &lt;Important&gt; Film &amp; Co&#39;s &quot;Masterpiece&quot;"/);

    // Parent-title line escaping (§1.4.2 Series extension): the fixture is
    // Kind "Series", so this asserts the line's real escaped output.
    assert.match(
        markup,
        /<div class='cardText cardTextCentered cardText-secondary'><bdi>Test &amp; &lt;Verify&gt;<\/bdi><\/div>/,
        "parent-title line escapes & < > in the text context"
    );
});