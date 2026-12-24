# Custom Jellyfin Home

Per-user personalized recommendation rows on the Jellyfin home screen, for web-family clients (browser, PWA) on Jellyfin 12.

## Language

**Row**:
A horizontal list of media items with a heading, shown on the home screen.
_Avoid_: section (reserved for Jellyfin's own home units), collection

**Stock section**:
A home-screen unit Jellyfin itself renders (e.g. "My Media", "Next Up"). Watchwise renders Rows; it never renders a stock section.
_Avoid_: row (reserved for Watchwise Rows), band

**For You row**:
A **Row** ranked by how well each **Candidate** matches the viewer's **Taste profile**; not anchored to a single title.
_Avoid_: Top Picks, personalized row

**Because You Watched row**:
A **Row** of **Candidates** similar to one watched **Seed title**.
_Avoid_: Recommendation Collection (legacy v1 mechanism), BYW row

**Seed title**:
The watched title that anchors a **Because You Watched row**.
_Avoid_: anchor, baseline

**Taste profile**:
A weighted summary of one user's watched, favorited, and rated titles, in which older activity weighs less than recent activity.
_Avoid_: user model, preferences

**Candidate**:
An unwatched library item eligible to appear in a **Row**.
_Avoid_: suggestion (collides with Jellyfin's native suggestions endpoint), recommendation item

**Card**:
The tile representing one **Candidate** inside a **Row**; Watchwise cards are styled to match the stock client's cards.
_Avoid_: thumbnail, media selection, tile

## Verification seams

**Seam A**:
The pure side of the architecture and its automated verification: engine and
service seams exercised with pure records — no Jellyfin types, no mocks, no
live server.
_Avoid_: integration tests (nothing live is involved)

**Seam B**:
The live side of the architecture and its verification: scripts run against
a throwaway Jellyfin instance over plain HTTP — scripts/verify_row_isolation.py
— pinning the guarantees Seam A cannot see: authentication, library-access
filtering, and per-user row isolation.
_Avoid_: end-to-end tests (one guarantee over HTTP, not full user journeys)