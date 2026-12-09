#!/usr/bin/env bash
# Poll an App Service /health endpoint until it returns 200 or the budget expires.
# Usage: check-health.sh URL [ATTEMPTS] [PROBE_TIMEOUT_SECONDS]
set -euo pipefail

url="${1:?Usage: check-health.sh URL [ATTEMPTS] [PROBE_TIMEOUT_SECONDS]}"
attempts="${2:-36}"
probe_timeout="${3:-10}"

for attempt in $(seq 1 "$attempts"); do
    code=$(curl --silent --output /dev/null --max-time "$probe_timeout" \
        --write-out '%{http_code}' "$url" || true)
    if [[ "$code" == "200" ]]; then
        echo "Healthy: $url (attempt $attempt)"
        exit 0
    fi
    printf 'Attempt %s: HTTP %s\n' "$attempt" "${code:-no-response}"
    if (( attempt < attempts )); then sleep 5; fi
done

echo "Health verification failed: $url" >&2
exit 1
