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