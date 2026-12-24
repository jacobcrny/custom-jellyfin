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