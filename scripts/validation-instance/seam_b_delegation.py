#!/usr/bin/env python3
"""DOM-level delegation harness (ticket #20): headless-chromium check of
the fallback click delegation.

NOT the GLOSSARY's Seam B: this harness runs against no Jellyfin instance
(the throwaway instance needs docker access this machine does not have)
and stubs fetch — it verifies delegation at the DOM level only. Live
verification against a real 12.4 server stays deferred to T7
(scripts/verify_row_isolation.py is the actual Seam B script). The harness
serves a bare page with the widget inlined (fetch stubbed, credentials
seeded), lets the feature-detect probe fail naturally (no jellyfin-web
runtime, so no emby-itemscontainer upgrade and no stock stylesheet), and
dispatches cancelable bubbling click events at the card clickables —
observing location.hash to prove the widget's own handler navigated (a
dispatched Event never follows the anchor's href natively, so any hash
change is handler-driven).

Checks (ticket #20 acceptance):
  1. the band renders in fallback mode (probe fails, warning path);
  2. play button click  -> #/details?id=<movie>&serverId=<server> (play
     degrades to detail navigation, OQ-2/§5.5);
  3. play icon span click -> same (ancestor walk to the itemAction);
  4. content anchor click -> same (link action, handler-driven);
  5. series play click -> series detail hash (same degradation);
  6. footer title anchor click -> same (itemAction identity, §1.4.1);
  7. cardBox click -> same (body-click path);
  8. hero Open button -> hero candidate's detail hash (regression);
  9. "My Media" stock section hidden by heading match (regression, #17);
 10. no unexpected window errors.

Live playback (movie direct, series next-up via PlaybackManager) is NOT
verifiable here — no stock playback stack in a bare page. Deferred to T7
against the throwaway instance.

Usage: python3 scripts/validation-instance/seam_b_delegation.py
Exit code 0 = all checks pass.
"""

import html
import http.server
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import urllib.request
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
WIDGET_JS = REPO_ROOT / "Jellyfin.Plugin.Watchwise" / "Web" / "widget.js"

PAGE = """<!DOCTYPE html>
<html>
<head><meta charset="utf-8"><title>delegation-harness-pending</title></head>
<body>
<div id="homeTab">
  <div class="sections homeSectionsContainer">
    <div class="verticalSection section0">
      <h2 class="sectionTitle">My Media</h2>
    </div>
  </div>
</div>
<pre id="seam-b-results">PENDING</pre>
<script>
// ---- fixtures + stubs (must run before widget.js boots) ----
window.__seamBErrors = [];
window.onerror = function (msg) { window.__seamBErrors.push(String(msg)); };

localStorage.setItem("jellyfin_credentials", JSON.stringify({
  Servers: [{
    Id: "server-abc",
    UserId: "user-1",
    AccessToken: "token-abc",
    DateLastAccessed: "2026-12-24T00:00:00.000Z"
  }]
}));

// Fixture mirrors the real wire shape (RowDtoMapper output): numeric Year,
// SortName present, no ServerId (the envelope never carries it — ticket
// #21 AC-d — so the widget's activeServerId credentials fallback fills
// data-serverid and the route href), and no ParentTitle (candidates are
// Movie/Series only; Series has no parent — ADR-0001).
var ROWS_ENVELOPE = JSON.stringify({
  Rows: [
    { Heading: "For You", Candidates: [
        { Id: "series-001", Kind: "Series", Name: "Severance", SortName: "Severance", Year: 2022 },
        { Id: "movie-001", Kind: "Movie", Name: "Arrival", SortName: "Arrival", Year: 2016 }
    ]},
    { Heading: "Because You Watched \\u2014 Severance", Candidates: [
        { Id: "series-002", Kind: "Series", Name: "Dark Matter", SortName: "Dark Matter" }
    ]}
  ],
  HiddenHeadings: ["My Media"]
});

window.fetch = function (url) {
  var u = String(url);
  if (u.indexOf("/Watchwise/Rows") !== -1) {
    return Promise.resolve({
      status: 200, ok: true,
      text: function () { return Promise.resolve(ROWS_ENVELOPE); }
    });
  }
  if (u.indexOf("/Watchwise/Watchlist") !== -1) {
    return Promise.resolve({
      status: 200, ok: true,
      json: function () { return Promise.resolve([]); }
    });
  }
  return Promise.reject(new Error("unexpected fetch: " + u));
};
</script>
<script src="widget.js"></script>
<script>
// ---- click delegation checks (run once the band renders) ----
(function () {
  var results = [];
  var started = Date.now();
  var TIMEOUT_MS = 8000;

  function record(name, pass, detail) {
    results.push((pass ? "PASS " : "FAIL ") + name + (detail ? " :: " + detail : ""));
  }

  function finish() {
    var allPass = results.every(function (r) { return r.indexOf("PASS ") === 0; });
    document.getElementById("seam-b-results").textContent = results.join("\\n");
    document.title = allPass ? "DELEGATION HARNESS PASS" : "DELEGATION HARNESS FAIL";
  }

  // Dispatches a cancelable bubbling click. A dispatched Event never
  // follows an anchor's href natively, so any location.hash change after
  // dispatch is handler-driven. The unique hash seed proves the handler
  // changed the hash even when the expected value equals a previous one.
  // expectPrevented: the delegation contract requires preventDefault on
  // card clicks (§2.2 step 3); widget-owned buttons (hero) have no default
  // action and must not prevent.
  function clickTarget(label, el, expectedHash, expectPrevented) {
    if (!el) {
      record(label, false, "element not found");
      return;
    }
    window.location.hash = "#seed-" + results.length;
    var ev = new Event("click", { bubbles: true, cancelable: true });
    el.dispatchEvent(ev);
    var actual = window.location.hash;
    var expectPrev = expectPrevented === false ? false : true;
    var preventedOk = expectPrev ? ev.defaultPrevented : true;
    record(label, actual === expectedHash && preventedOk,
      "expected " + expectedHash + " (preventDefault expected: " + expectPrev + "), got " + actual +
      " (prevented=" + ev.defaultPrevented + ")");
  }

  function runChecks(band) {
    var rails = band.querySelectorAll(".ww-rail");
    var movieCard = rails[0] && rails[0].querySelector('.card[data-id="movie-001"]');
    var seriesCard = rails[1] && rails[1].querySelector('.card[data-id="series-002"]');
    var movieHash = "#/details?id=movie-001&serverId=server-abc";
    var seriesHash = "#/details?id=series-002&serverId=server-abc";
    var heroHash = "#/details?id=series-001&serverId=server-abc";

    record("fallback mode: rail container carries ww-fallback",
      !!(band.querySelector(".ww-fallback")));

    if (movieCard && seriesCard) {
      clickTarget("movie play button click -> detail hash",
        movieCard.querySelector(".cardOverlayButton"), movieHash);
      clickTarget("movie play icon span click -> detail hash (ancestor walk)",
        movieCard.querySelector(".play_arrow"), movieHash);
      clickTarget("movie content anchor click -> detail hash (handler-driven)",
        movieCard.querySelector("a.itemAction"), movieHash);
      clickTarget("series play button click -> detail hash (OQ-2 degradation)",
        seriesCard.querySelector(".cardOverlayButton"), seriesHash);
      clickTarget("series footer title anchor click -> detail hash (itemAction identity)",
        seriesCard.querySelector(".cardText-first a.textActionButton"), seriesHash);
      clickTarget("series cardBox click -> detail hash (body-click path)",
        seriesCard.querySelector(".cardBox"), seriesHash);
    } else {
      record("movie/series cards found in rails", false,
        "movieCard=" + !!movieCard + " seriesCard=" + !!seriesCard);
    }

    clickTarget("hero Open button -> hero detail hash (regression)",
      band.querySelector(".ww-btn-play"), heroHash, false);

    // Regression (#17): the heading-match hiding still works on a cold page.
    var myMedia = document.querySelector('.verticalSection .sectionTitle');
    record("My Media section hidden by heading match (regression #17)",
      !!(myMedia && myMedia.closest(".verticalSection").classList.contains("watchwise-section-hidden")));

    record("no unexpected window errors",
      window.__seamBErrors.length === 0, window.__seamBErrors.join(" | "));

    finish();
  }

  function waitForBand() {
    var band = document.querySelector(".watchwiseRow");
    if (band) {
      runChecks(band);
      return;
    }
    if (Date.now() - started > TIMEOUT_MS) {
      record("band rendered", false, "timeout: no .watchwiseRow after " + TIMEOUT_MS + "ms");
      finish();
      return;
    }
    setTimeout(waitForBand, 50);
  }

  waitForBand();
})();
</script>
</body>
</html>
"""


def find_chromium() -> str:
    for candidate in ("chromium", "chromium-browser", "google-chrome"):
        path = shutil.which(candidate)
        if path:
            return path
    sys.exit("no chromium/chrome binary found on PATH")


def main() -> int:
    if not WIDGET_JS.is_file():
        sys.exit(f"widget.js not found at {WIDGET_JS}")

    tmpdir = tempfile.mkdtemp(prefix="watchwise-seam-b-")
    try:
        shutil.copy(WIDGET_JS, os.path.join(tmpdir, "widget.js"))
        with open(os.path.join(tmpdir, "seam-b.html"), "w", encoding="utf-8") as fh:
            fh.write(PAGE)

        # Serve over http so localStorage has a real origin (file:// origins
        # are opaque in some builds). Request logging stays off — the page's
        # 404 image probes are expected noise (no image server in a bare page).
        class QuietHandler(http.server.SimpleHTTPRequestHandler):
            def __init__(self, *a, **kw):
                kw["directory"] = tmpdir
                super().__init__(*a, **kw)

            def log_message(self, fmt, *args):
                pass

        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), QuietHandler)
        port = server.server_address[1]
        threading.Thread(target=server.serve_forever, daemon=True).start()

        # Wait for the server to accept connections.
        for _ in range(50):
            try:
                urllib.request.urlopen(f"http://127.0.0.1:{port}/seam-b.html", timeout=1)
                break
            except Exception:
                time.sleep(0.1)

        cmd = [
            find_chromium(),
            "--headless",
            "--disable-gpu",
            "--no-sandbox",
            "--virtual-time-budget=20000",
            "--dump-dom",
            f"http://127.0.0.1:{port}/seam-b.html",
        ]
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=120)
        server.shutdown()

        dumped = proc.stdout
        match = re.search(r'<pre id="seam-b-results">(.*?)</pre>', dumped, re.DOTALL)
        if not match:
            print("could not find the results block in the dumped DOM")
            print("chromium stderr (tail):", proc.stderr[-2000:])
            return 1

        results_text = html.unescape(match.group(1)).strip()
        print(results_text)

        title_ok = "<title>DELEGATION HARNESS PASS</title>" in dumped
        n_fail = sum(1 for line in results_text.splitlines() if line.startswith("FAIL"))
        n_pass = sum(1 for line in results_text.splitlines() if line.startswith("PASS"))
        if title_ok and n_fail == 0:
            print(f"\nDELEGATION HARNESS: {n_pass} pass, 0 fail")
            return 0
        print(f"\nDELEGATION HARNESS: {n_pass} pass, {n_fail} fail (title ok: {title_ok})")
        return 1
    finally:
        shutil.rmtree(tmpdir, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
