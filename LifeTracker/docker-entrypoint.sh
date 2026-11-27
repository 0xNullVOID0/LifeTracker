#!/bin/sh
# Runs the Cronometer bridge (127.0.0.1:9003) beside the API (:8080).
#
# The bridge only backs the receipt route, so it is supervised instead of
# coupled: a crash costs scans (the API answers 502/503) and the loop restarts
# it with backoff, while the site stays up. The API runs in the foreground and
# its exit ends the container, so App Service restarts the whole thing.
set -eu

mkdir -p "${CRONOMETER_DATA_DIR:-/home/data/cronometer}"

(
    cd /app/bridge
    delay=5
    while :; do
        code=0
        .venv/bin/uvicorn cronometer_connector:app --host 127.0.0.1 --port 9003 || code=$?
        echo "cronometer bridge exited (status $code); restarting in ${delay}s" >&2
        sleep "$delay"
        delay=$((delay * 2))
        [ "$delay" -gt 60 ] && delay=60
    done
) &

exec dotnet LifeTracker.dll
