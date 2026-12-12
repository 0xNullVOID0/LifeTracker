"""Cronometer Bridge — FastAPI sidecar fronting the unofficial Cronometer APIs.

Mirrors garmin_connector.py: the .NET LifeTracker API talks to this over HTTP
(X-API-Key auth), so the GWT auth and mobile JSON protocols stay on the Python
side. Vendored: api/ (clients), receipts/ (scan + matching stages).

Lean bridge: only what the receipt nutrition pipeline needs —
    POST /cronometer/receipts/scan/nutrition  photo -> receipt -> candidate
    foods with per-100 g nutrient profiles, in one call
The scanning, REST food search and mobile nutrient lookup stages are internal;
scanning and matching run as helper calls inside the one route.
Plus GET /cronometer/health for the Docker healthcheck.

Env: CRONOMETER_BRIDGE_API_KEY, CRONOMETER_USERNAME/_PASSWORD,
CRONOMETER_DATA_DIR (cookie persistence), OPENROUTER_API_KEY (receipt scan).
"""

from __future__ import annotations

import hashlib
import hmac
import logging
import os
import threading
import time

import requests
from dotenv import load_dotenv
from fastapi import Depends, FastAPI, File, Header, HTTPException, UploadFile

from api import (
    CronometerClient,
    MobileCronometerClient,
    MobileCronometerError,
    SessionExpiredError,
)
from receipts.artifacts import new_run_id, save_receipt_run
from receipts.cache import JsonCache
from receipts.scanner import ReceiptScanError, scan_receipt
from receipts.matching import HITS_PER_QUERY, MAX_SEARCHES_PER_ITEM, enrich_receipt

from bridges_common import RequestLoggingMiddleware, configure_file_logging

load_dotenv()

logging.basicConfig(
    level=os.getenv("LOG_LEVEL", "INFO").upper(),
    format="%(asctime)s %(levelname)s %(name)s %(message)s",
)
configure_file_logging("cronometer_bridge.access")
log = logging.getLogger("cronometer_bridge")

app = FastAPI(title="Cronometer Bridge", openapi_url=None)
app.add_middleware(RequestLoggingMiddleware, logger_name="cronometer_bridge.access",
                   skip_paths={"/cronometer/health"})

BRIDGE_API_KEY = os.getenv("CRONOMETER_BRIDGE_API_KEY", "")


# ---------------------------------------------------------------------------
# sessions — one GWT + one mobile client per process, behind one lock
# (the GWT nonce rotates per call, so two in-flight requests would break the
# session; traffic is low, so all client calls serialize)
# ---------------------------------------------------------------------------

class _Sessions:
    lock = threading.Lock()
    gwt: CronometerClient | None = None
    mobile: MobileCronometerClient | None = None

_sessions = _Sessions()

# Caches are built lazily so tests and env changes take effect after import.
_caches: dict[str, JsonCache] = {}

def _cache(name: str) -> JsonCache:
    if name not in _caches:
        # 0 = never expire; a food you buy does not leave the DB.
        ttl_days = float(os.getenv("CRONOMETER_CACHE_TTL_DAYS", "0"))
        _caches[name] = JsonCache(name, ttl_days * 86400)
    return _caches[name]

def _search_cache() -> JsonCache:
    return _cache("food-search")


def _nutrients_cache() -> JsonCache:
    return _cache("nutrients")

def _find_foods(query: str) -> list[dict]:
    key = query.strip().lower()
    cached = _search_cache().get(key)
    if cached is not None:
        log.info("food_search query=%r cache=hit hits=%d", query, len(cached))
        return cached
    with _sessions.lock:
        if _sessions.gwt is None:
            _sessions.gwt = CronometerClient()
        started = time.monotonic()
        try:
            hits = _sessions.gwt.find_foods(query, HITS_PER_QUERY)
            log.info("food_search query=%r cache=miss hits=%d ms=%d", query, len(hits), _ms(started))
            _search_cache().set(key, hits)
            return hits
        except SessionExpiredError as exc:
            _sessions.gwt = None
            log.warning("food_search query=%r session expired", query)
            raise HTTPException(status_code=502, detail="Cronometer session expired") from exc
        except (RuntimeError, requests.RequestException) as exc:
            log.warning("food_search query=%r failed: %s", query, type(exc).__name__)
            raise HTTPException(status_code=502, detail="Cronometer food search failed") from exc

def _get_nutrients(food_source_id: int) -> dict:
    cached = _nutrients_cache().get(str(food_source_id))
    if cached is not None:
        log.info("nutrients food_source_id=%s cache=hit", food_source_id)
        return cached
    with _sessions.lock:
        if _sessions.mobile is None:
            _sessions.mobile = MobileCronometerClient()
        started = time.monotonic()
        try:
            result = _sessions.mobile.get_food_nutrients(food_source_id, 100.0)
            log.info("nutrients food_source_id=%s cache=miss ms=%d", food_source_id, _ms(started))
            _nutrients_cache().set(str(food_source_id), result)
            return result
        except MobileCronometerError:
            log.warning("nutrients food_source_id=%s mobile API failed", food_source_id)
            raise HTTPException(status_code=502, detail="Cronometer mobile API failed")
        except ValueError as exc:
            raise HTTPException(status_code=400, detail=str(exc)) from exc

def _ms(started: float) -> int:
    return int((time.monotonic() - started) * 1000)

def _require_cronometer_credentials() -> None:
    if not (os.getenv("CRONOMETER_USERNAME") and os.getenv("CRONOMETER_PASSWORD")):
        raise HTTPException(status_code=500, detail="CRONOMETER_USERNAME/CRONOMETER_PASSWORD not configured on the bridge")

# ---------------------------------------------------------------------------
# auth
# ---------------------------------------------------------------------------

def require_bridge_api_key(x_api_key: str | None = Header(default=None, alias="X-API-Key")):
    if not BRIDGE_API_KEY.strip():
        raise HTTPException(status_code=500, detail="CRONOMETER_BRIDGE_API_KEY is not configured")
    a = hashlib.sha256((x_api_key or "").encode("utf-8")).digest()
    b = hashlib.sha256(BRIDGE_API_KEY.encode("utf-8")).digest()
    if not hmac.compare_digest(a, b):
        raise HTTPException(status_code=401, detail="Invalid API key")


# ---------------------------------------------------------------------------
# routes
# ---------------------------------------------------------------------------

@app.get("/cronometer/health")
def health():
    return {"status": "ok"}


def _read_photo(photo: UploadFile) -> tuple[bytes, str]:
    data = photo.file.read()
    if not data:
        raise HTTPException(status_code=400, detail="Empty photo upload")
    media_type = (photo.content_type or "").split(";")[0].strip().lower() or "image/jpeg"
    return data, media_type


def _scan_photo(data: bytes, media_type: str) -> dict:
    """Receipt photo bytes -> structured receipt JSON (receipts/ scanner, OpenRouter)."""
    api_key = os.getenv("OPENROUTER_API_KEY")
    if not api_key:
        raise HTTPException(status_code=500, detail="OPENROUTER_API_KEY is not configured on the bridge")

    try:
        return scan_receipt(data, api_key=api_key, media_type=media_type)
    except ReceiptScanError as exc:
        raise HTTPException(status_code=502, detail="Receipt scan failed") from exc
    except requests.RequestException as exc:
        # Connection failure / timeout to OpenRouter: surface as 502, keep the
        # upstream response body out of the error text the .NET filter forwards.
        raise HTTPException(status_code=502, detail="OpenRouter scan connection failed") from exc


def _save_artifacts(run_id: str, data: bytes, media_type: str, payload: dict) -> None:
    """Persist photo + result for later inspection; never fails the request."""
    try:
        path = save_receipt_run(run_id, data, media_type, payload)
    except OSError as exc:
        log.warning("artifact save failed run=%s: %s", run_id, exc)
        return
    log.info("artifacts saved run=%s json=%s image=%s", run_id, path.name, path.with_suffix("").name)


@app.post("/cronometer/receipts/scan/nutrition")
def receipts_scan_nutrition(photo: UploadFile = File(...), _auth=Depends(require_bridge_api_key)):
    """Photo -> scanned receipt -> per-item candidate foods + 100 g nutrient profiles.

    Runs the whole pipeline in one call: OpenRouter scan, REST food search and
    the mobile nutrient lookup. The response is one payload the frontend can
    use for both the simple (macros) and detailed (full nutrient list) view;
    each item carries up to 10 candidate foods because Dutch receipt lines
    are ambiguous abbreviations.
    """
    # TODO item translation when it suits for better crono results, "EIEREN" -> "EGGS", '1 AH WATER KZH 0,47' -> "Sparkling water"
    run_id = new_run_id()
    started = time.monotonic()
    data, media_type = _read_photo(photo)
    log.info(
        "receipt request run=%s file=%r bytes=%d media=%s searches_per_item=%d",
        run_id, photo.filename, len(data), media_type, MAX_SEARCHES_PER_ITEM,
    )

    try:
        _require_cronometer_credentials()
        scan = _scan_photo(data, media_type)
        receipt = scan.get("receipt") or {}
        log.info(
            "receipt scanned run=%s store=%r purchased_at=%r items=%d ms=%d",
            run_id, receipt.get("store"), receipt.get("purchased_at"),
            len(scan.get("items") or []), _ms(started),
        )
        enriched = enrich_receipt(scan, search_fn=_find_foods, nutrients_fn=_get_nutrients)
    except HTTPException as exc:
        log.warning("receipt failed run=%s status=%d detail=%s ms=%d",
                    run_id, exc.status_code, exc.detail, _ms(started))
        raise
    except Exception:
        log.exception("receipt crashed run=%s ms=%d", run_id, _ms(started))
        raise

    _save_artifacts(run_id, data, media_type, enriched)
    items = enriched.get("items") or []
    log.info(
        "receipt done run=%s items=%d candidates=%d skipped=%d ms=%d",
        run_id, len(items), sum(len(item["candidates"]) for item in items),
        len(enriched.get("skipped") or []), _ms(started),
    )
    return enriched

