"""Disk-backed caches for Cronometer responses.

A receipt repeats the same products week after week ('MELK', 'AH WATER KZH'),
so an uncached pipeline re-issues the same REST searches and the same mobile
nutrient lookups for every scan and every item. Both are pure reads of a slow
upstream, which makes them ideal cache keys:

    food-search  query (lowercased)      -> list[hit]
    nutrients    food_source_id          -> mobile nutrient response

One JSON file per cache under CRONOMETER_CACHE_DIR, else
<CRONOMETER_DATA_DIR>/cache (the cronometer_sessions volume in Docker), so the
cache survives container rebuilds. Entries never expire by default: foods you
buy stay in the DB, so a hit is nearly always right and a miss costs a round
trip. Set CRONOMETER_CACHE_TTL_DAYS only if stale entries ever become a
problem (foods get renamed or deleted upstream). CACHE_MAX_ENTRIES is a size
guard so a stuck query generator cannot grow the file without bound.
A corrupt or missing file is treated as an empty cache.
"""

from __future__ import annotations

import json
import os
import time
from pathlib import Path

CACHE_MAX_ENTRIES = 2000


def cache_dir() -> Path:
    """Directory for cache files, created on demand."""
    base = os.getenv("CRONOMETER_CACHE_DIR") or os.path.join(
        os.getenv("CRONOMETER_DATA_DIR") or ".", "cache")
    directory = Path(base)
    directory.mkdir(parents=True, exist_ok=True)
    return directory


class JsonCache:
    """Tiny write-through JSON cache; safe under the sidecar's session lock."""

    def __init__(self, name: str, ttl_seconds: float, max_entries: int = CACHE_MAX_ENTRIES):
        self._path = cache_dir() / f"{name}.json"
        self._ttl = ttl_seconds
        self._max = max_entries
        self._entries = self._load()

    def get(self, key: str):
        entry = self._entries.get(key)
        if not isinstance(entry, dict) or "value" not in entry:
            return None
        if self._expired(entry):
            self._entries.pop(key, None)
            return None
        return entry["value"]

    def set(self, key: str, value) -> None:
        self._entries[key] = {"at": time.time(), "value": value}
        self._trim()
        self._flush()

    def __len__(self) -> int:
        return len(self._entries)

    def _expired(self, entry: dict) -> bool:
        return bool(self._ttl) and time.time() - entry.get("at", 0) > self._ttl

    def _trim(self) -> None:
        if self._ttl:
            for key in [k for k, e in self._entries.items() if self._expired(e)]:
                self._entries.pop(key, None)
        if len(self._entries) > self._max:
            oldest = sorted(self._entries, key=lambda k: self._entries[k].get("at", 0))
            for key in oldest[: len(self._entries) - self._max]:
                self._entries.pop(key, None)

    def _load(self) -> dict:
        try:
            data = json.loads(self._path.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return {}
        return data if isinstance(data, dict) else {}

    def _flush(self) -> None:
        # Atomic replace so a crash mid-write cannot leave a truncated file.
        tmp = self._path.with_suffix(".tmp")
        try:
            tmp.write_text(json.dumps(self._entries), encoding="utf-8")
            os.replace(tmp, self._path)
        except OSError:
            tmp.unlink(missing_ok=True)
