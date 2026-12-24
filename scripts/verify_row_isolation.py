#!/usr/bin/env python3
"""Seam B — the minimal per-user isolation check for Watchwise's rows API.

Runs against a throwaway Jellyfin 12.4 instance (ticket #2) with two accounts
and verifies, over plain HTTP, the isolation guarantees the engine's unit
tests cannot see (spec #1, "Seam B"):

  1. An unauthenticated request to GET /Watchwise/Rows is rejected (401).
  2. Both accounts authenticate and each gets a well-shaped envelope — the
     rows plus the admin's stock-section hide list (ticket #16/#17).
  3. Isolation — every candidate in an account's rows is an item that account
     can actually access (queried per-account via /Items, which applies the
     same library-access filtering the row provider uses). This is the
     "see only their own rows, with library access filtering Candidates"
     guarantee (ADR-0001: no household blending).
  4. An account with no accessible items gets no candidates.
  5. Divergence — the two accounts' rows differ (the throwaway instance is
     set up with divergent histories/libraries; identical rows here mean the
     instance is not divergent, not that isolation leaked).

Candidate-count ordering between the accounts is reported, not asserted: a
restricted account seeing "fewer or no candidates" is bounded by its accessible
set (checked in 3 and 4), but the exact ordering also depends on taste signal,
which is not an isolation property.

Exit codes: 0 all checks passed, 1 a check failed, 2 a setup/usage error
(unreachable server, rejected credentials, plugin not installed).

Usage:
  python3 scripts/verify_row_isolation.py \
      --server http://localhost:8096 \
      --user-a alice --password-a alice-pass \
      --user-b bob   --password-b bob-pass
"""

import argparse
import json
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROWS_PATH = "/Watchwise/Rows"
ITEMS_PATH = "/Items"
AUTH_PATH = "/Users/AuthenticateByName"
ITEM_TYPES = "Movie,Series"
ITEM_LIMIT = 100000
CLIENT = "WatchwiseVerify"
KINDS = {"Movie", "Series"}


class SetupError(Exception):
    """A usage or environment error (exit 2)."""


class CheckFailed(Exception):
    """A verification check failed (exit 1)."""


def _request(url, method="GET", headers=None, payload=None, timeout=30):
    """Perform an HTTP request, returning (status, parsed_json_or_text)."""
    data = json.dumps(payload).encode("utf-8") if payload is not None else None
    request = urllib.request.Request(url, data=data, method=method)
    if payload is not None:
        request.add_header("Content-Type", "application/json")
    for key, value in (headers or {}).items():
        request.add_header(key, value)
    try:
        with urllib.request.urlopen(request, timeout=timeout) as response:
            body = response.read().decode("utf-8", errors="replace")
            status = response.status
    except urllib.error.HTTPError as error:
        body = error.read().decode("utf-8", errors="replace") if error.fp else ""
        status = error.code
    except urllib.error.URLError as error:
        raise SetupError(f"cannot reach {url}: {error.reason}") from error
    try:
        return status, json.loads(body)
    except (json.JSONDecodeError, ValueError):
        return status, body


def _field(obj, name):
    """Case-insensitive field lookup, for tolerance over JSON casing."""
    if not isinstance(obj, dict):
        return None
    if name in obj:
        return obj[name]
    lowered = name.lower()
    for key, value in obj.items():
        if isinstance(key, str) and key.lower() == lowered:
            return value
    return None


def client_header():
    """The Jellyfin 12 client identification header (MediaBrowser scheme).

    Jellyfin 12 requires this header even on the authentication endpoint;
    without it the auth POST fails with HTTP 400 (see
    scripts/validation-instance/README.md for the API quirks)."""
    return (
        f'MediaBrowser Client="{CLIENT}", Device="{CLIENT}", '
        f'DeviceId="{CLIENT}", Version="1.0.0.0"'
    )


def auth_header(token):
    """Client header plus the session token."""
    return f'{client_header()}, Token="{token}"'


def authenticate(server, username, password):
    """Authenticate one account; return (token, user_id)."""
    status, body = _request(
        f"{server}{AUTH_PATH}",
        method="POST",
        headers={"Authorization": client_header()},
        payload={"Username": username, "Pw": password},
    )
    if status == 401:
        raise SetupError(f"authentication rejected for user {username!r}")
    if status != 200:
        raise SetupError(f"authentication for {username!r} returned HTTP {status}: {body}")
    token = _field(body, "AccessToken")
    user = _field(body, "User") or {}
    user_id = _field(user, "Id")
    if not token or not user_id:
        raise SetupError(f"authentication response for {username!r} lacks AccessToken/User.Id")
    return token, user_id


def get_rows(server, token):
    """GET /Watchwise/Rows; return (rows, hidden_headings) from the envelope.

    Ticket #16/#17: the endpoint answers with an envelope — PascalCase keys
    "Rows" (the requesting user's rows) and "HiddenHeadings" (the admin's
    stock-section hide list) — not a flat rows list.
    """
    status, body = _request(f"{server}{ROWS_PATH}", headers={"Authorization": auth_header(token)})
    if status == 404:
        raise SetupError(
            f"{ROWS_PATH} returned 404 — is the Watchwise plugin installed and enabled?"
        )
    if status == 401:
        raise CheckFailed(f"{ROWS_PATH} returned 401 for an authenticated request")
    if status != 200:
        raise CheckFailed(f"{ROWS_PATH} returned HTTP {status}: {body}")
    if not isinstance(body, dict):
        raise CheckFailed(f"{ROWS_PATH} did not return a JSON object envelope")
    rows = _field(body, "Rows")
    headings = _field(body, "HiddenHeadings")
    if not isinstance(rows, list):
        raise CheckFailed(f"{ROWS_PATH} envelope has no Rows list")
    if not isinstance(headings, list) or not all(isinstance(h, str) for h in headings):
        raise CheckFailed(f"{ROWS_PATH} envelope has no string-list HiddenHeadings")
    return rows, headings


def get_accessible_ids(server, token, user_id):
    """GET the movie/series ids this account can access (library-filtered)."""
    query = urllib.parse.urlencode(
        {
            "userId": user_id,
            "includeItemTypes": ITEM_TYPES,
            "recursive": "true",
            "limit": ITEM_LIMIT,
        }
    )
    status, body = _request(
        f"{server}{ITEMS_PATH}?{query}",
        headers={"Authorization": auth_header(token)},
    )
    if status != 200:
        raise CheckFailed(f"{ITEMS_PATH} returned HTTP {status} for user {user_id}")
    items = _field(body, "Items") or []
    ids = set()
    for item in items:
        item_id = _field(item, "Id")
        if item_id:
            ids.add(str(item_id).lower())
    return ids


def validate_shape(rows, label):
    """Assert the rows response has the shape ticket #8's widget consumes."""
    if not isinstance(rows, list):
        raise CheckFailed(f"{label}: rows is not a list")
    for index, row in enumerate(rows):
        heading = _field(row, "Heading")
        candidates = _field(row, "Candidates")
        if not isinstance(heading, str):
            raise CheckFailed(f"{label}: row {index} has no string Heading")
        if not isinstance(candidates, list):
            raise CheckFailed(f"{label}: row {index} has no Candidates list")
        for cand_index, candidate in enumerate(candidates):
            where = f"{label}: row {index} candidate {cand_index}"
            cand_id = _field(candidate, "Id")
            kind = _field(candidate, "Kind")
            name = _field(candidate, "Name")
            if not cand_id:
                raise CheckFailed(f"{where} has no Id")
            try:
                uuid.UUID(str(cand_id))
            except (ValueError, TypeError):
                raise CheckFailed(f"{where} has a non-Guid Id {cand_id!r}") from None
            if kind not in KINDS:
                raise CheckFailed(f"{where} has Kind {kind!r}, expected one of {sorted(KINDS)}")
            if not isinstance(name, str):
                raise CheckFailed(f"{where} has no string Name")


def candidate_ids(rows):
    """Collect every candidate id across a rows response (lowercased)."""
    ids = set()
    for row in rows:
        for candidate in _field(row, "Candidates") or []:
            cand_id = _field(candidate, "Id")
            if cand_id:
                ids.add(str(cand_id).lower())
    return ids


def rows_signature(rows):
    """A comparable signature of a rows response (headings + ordered ids)."""
    signature = []
    for row in rows:
        heading = _field(row, "Heading")
        ids = [str(_field(c, "Id")).lower() for c in (_field(row, "Candidates") or [])]
        signature.append((heading, tuple(ids)))
    return tuple(signature)


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--server", required=True, help="Base URL of the Jellyfin instance")
    parser.add_argument("--user-a", required=True, help="First account username")
    parser.add_argument("--password-a", required=True, help="First account password")
    parser.add_argument("--user-b", required=True, help="Second account username")
    parser.add_argument("--password-b", required=True, help="Second account password")
    args = parser.parse_args()

    server = args.server.rstrip("/")
    passed = 0
    failed = 0

    def report(ok, message):
        nonlocal passed, failed
        marker = "PASS" if ok else "FAIL"
        print(f"[{marker}] {message}")
        if ok:
            passed += 1
        else:
            failed += 1

    # 1. Unauthenticated request is rejected.
    try:
        status, _ = _request(f"{server}{ROWS_PATH}")
        report(status == 401, f"unauthenticated GET {ROWS_PATH} -> {status} (expected 401)")
    except SetupError as error:
        print(f"[SETUP] {error}")
        return 2

    # Authenticate both accounts.
    try:
        token_a, user_id_a = authenticate(server, args.user_a, args.password_a)
        token_b, user_id_b = authenticate(server, args.user_b, args.password_b)
    except SetupError as error:
        print(f"[SETUP] {error}")
        return 2

    # 2. Both accounts get a well-shaped envelope (rows + hide list).
    try:
        rows_a, hidden_a = get_rows(server, token_a)
        rows_b, hidden_b = get_rows(server, token_b)
    except (SetupError, CheckFailed) as error:
        print(f"[SETUP] {error}")
        return 2 if isinstance(error, SetupError) else 1
    validate_shape(rows_a, f"rows for {args.user_a}")
    validate_shape(rows_b, f"rows for {args.user_b}")
    report(True, f"authenticated GET {ROWS_PATH} returns well-shaped rows for both accounts")
    # The hide list is server-wide admin config (spec #14 story 3), not
    # per-user: both accounts must receive the same list.
    report(
        hidden_a == hidden_b,
        f"both accounts get the same server-wide hide list {hidden_a!r}",
    )

    # 3. Isolation: candidates are drawn only from each account's accessible set.
    try:
        accessible_a = get_accessible_ids(server, token_a, user_id_a)
        accessible_b = get_accessible_ids(server, token_b, user_id_b)
    except CheckFailed as error:
        print(f"[FAIL] {error}")
        return 1
    ids_a = candidate_ids(rows_a)
    ids_b = candidate_ids(rows_b)
    leaked_a = ids_a - accessible_a
    leaked_b = ids_b - accessible_b
    report(
        not leaked_a,
        f"{args.user_a}: {len(ids_a)} candidates all within their accessible library"
        + (f" (LEAKED: {sorted(leaked_a)})" if leaked_a else ""),
    )
    report(
        not leaked_b,
        f"{args.user_b}: {len(ids_b)} candidates all within their accessible library"
        + (f" (LEAKED: {sorted(leaked_b)})" if leaked_b else ""),
    )

    # 4. No accessible items -> no candidates.
    if not accessible_a:
        report(not ids_a, f"{args.user_a} has an empty accessible library and gets no candidates")
    if not accessible_b:
        report(not ids_b, f"{args.user_b} has an empty accessible library and gets no candidates")

    # 5. Divergence: the two accounts see different rows.
    report(
        rows_signature(rows_a) != rows_signature(rows_b),
        "the two accounts' rows differ (divergent histories/libraries)",
    )

    # Reported, not asserted: candidate-count direction between accounts.
    print(
        f"[INFO] accessible items: {args.user_a}={len(accessible_a)}, {args.user_b}={len(accessible_b)}; "
        f"candidates: {args.user_a}={len(ids_a)}, {args.user_b}={len(ids_b)}"
    )

    print(f"\n{passed} passed, {failed} failed")
    return 1 if failed else 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except SetupError as error:
        print(f"[SETUP] {error}")
        sys.exit(2)
    except CheckFailed as error:
        print(f"[FAIL] {error}")
        sys.exit(1)