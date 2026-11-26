"""Per-run receipt artifacts: the uploaded photo and its pipeline result.

Every scan writes one image file and one JSON file sharing a stem, so a bad
result can be inspected or replayed without asking the user for the photo
again. Location: CRONOMETER_LOG_DIR, else <CRONOMETER_DATA_DIR>/logs (the
cronometer_sessions volume in Docker). Nothing deletes these files yet; prune
the directory when it gets large.

    <stem>.jpg   the uploaded photo, extension from its media type
    <stem>.json  the response payload exactly as returned to the .NET API
"""

from __future__ import annotations

import json
import os
import uuid
from datetime import datetime, timezone
from pathlib import Path

_EXT_BY_MEDIA_TYPE = {
    "image/jpeg": "jpg",
    "image/png": "png",
    "image/webp": "webp",
    "image/heic": "heic",
}


def artifact_dir() -> Path:
    """Directory for run artifacts, created on demand."""
    base = os.getenv("CRONOMETER_LOG_DIR") or os.path.join(
        os.getenv("CRONOMETER_DATA_DIR") or ".", "logs")
    directory = Path(base)
    directory.mkdir(parents=True, exist_ok=True)
    return directory


def new_run_id() -> str:
    """Sortable UTC stamp plus a short random suffix; also the artifact stem."""
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    return f"{stamp}-{uuid.uuid4().hex[:8]}"


def save_receipt_run(run_id: str, photo: bytes, media_type: str, payload: dict) -> Path:
    """Write the photo and its result payload; returns the JSON path."""
    directory = artifact_dir()
    ext = _EXT_BY_MEDIA_TYPE.get((media_type or "").split(";")[0].strip().lower(), "bin")
    (directory / f"{run_id}.{ext}").write_bytes(photo)
    result_path = directory / f"{run_id}.json"
    result_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
    return result_path
