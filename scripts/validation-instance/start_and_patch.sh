#!/usr/bin/env bash
# Bring up the throwaway validation instance and re-apply the Watchwise
# index.html patch — the "re-applied on start" step for ticket #4.
#
# Safe to re-run: `docker compose up -d` is a no-op on a running container
# (seeded state survives), and the patch script is idempotent.
#
#   scripts/validation-instance/start_and_patch.sh
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
COMPOSE_FILE="$REPO_ROOT/scripts/validation-instance/docker-compose.yml"
BASE_URL="${BASE_URL:-http://localhost:8096}"

docker compose -f "$COMPOSE_FILE" up -d

# Wait for the server to answer before patching/verifying.
for _ in $(seq 1 60); do
    if curl -fsS "$BASE_URL/System/Info/Public" >/dev/null 2>&1; then
        break
    fi
    sleep 2
done

python3 "$REPO_ROOT/scripts/injection/apply_patch.py" --base-url "$BASE_URL"
