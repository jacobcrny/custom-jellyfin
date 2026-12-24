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