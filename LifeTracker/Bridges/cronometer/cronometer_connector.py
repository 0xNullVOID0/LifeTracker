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

import hmac
import os
import threading

import requests
from dotenv import load_dotenv
from fastapi import Depends, FastAPI, File, Header, HTTPException, UploadFile

from api import (
    CronometerClient,
    MobileCronometerClient,
    MobileCronometerError,
    SessionExpiredError,
)
from receipts.scanner import ReceiptScanError, scan_receipt
from receipts.matching import HITS_PER_QUERY, enrich_receipt

load_dotenv()

app = FastAPI(title="Cronometer Bridge", openapi_url=None)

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

def _find_foods(query: str) -> list[dict]:
    with _sessions.lock:
        if _sessions.gwt is None:
            _sessions.gwt = CronometerClient()
        try:
            return _sessions.gwt.find_foods(query, HITS_PER_QUERY)
        except SessionExpiredError as exc:
            raise HTTPException(status_code=502, detail="Cronometer session expired") from exc
        except (RuntimeError, requests.RequestException) as exc:
            raise HTTPException(status_code=502, detail="Cronometer food search failed") from exc

def _get_nutrients(food_source_id: int) -> dict:
    with _sessions.lock:
        if _sessions.mobile is None:
            _sessions.mobile = MobileCronometerClient()
        try:
            return _sessions.mobile.get_food_nutrients(food_source_id, 100.0)
        except MobileCronometerError:
            raise HTTPException(status_code=502, detail="Cronometer mobile API failed")
        except ValueError as exc:
            raise HTTPException(status_code=400, detail=str(exc)) from exc

def _require_cronometer_credentials() -> None:
    if not (os.getenv("CRONOMETER_USERNAME") and os.getenv("CRONOMETER_PASSWORD")):
        raise HTTPException(status_code=500, detail="CRONOMETER_USERNAME/CRONOMETER_PASSWORD not configured on the bridge")

# ---------------------------------------------------------------------------
# auth
# ---------------------------------------------------------------------------

def require_bridge_api_key(x_api_key: str | None = Header(default=None, alias="X-API-Key")):
    if not BRIDGE_API_KEY.strip():
        raise HTTPException(status_code=500, detail="CRONOMETER_BRIDGE_API_KEY is not configured")
    a, b = (x_api_key or "").encode(), BRIDGE_API_KEY.encode()
    if len(a) != len(b) or not hmac.compare_digest(a, b):
        raise HTTPException(status_code=401, detail="Invalid API key")


# ---------------------------------------------------------------------------
# routes
# ---------------------------------------------------------------------------

@app.get("/cronometer/health")
def health():
    return {"status": "ok"}


def _scan_photo(photo: UploadFile) -> dict:
    """Receipt photo -> structured receipt JSON (receipts/ scanner, OpenRouter)."""
    api_key = os.getenv("OPENROUTER_API_KEY")
    if not api_key:
        raise HTTPException(status_code=500, detail="OPENROUTER_API_KEY is not configured on the bridge")

    data = photo.file.read()
    if not data:
        raise HTTPException(status_code=400, detail="Empty photo upload")

    media_type = (photo.content_type or "").split(";")[0].strip().lower() or "image/jpeg"
    try:
        return scan_receipt(data, api_key=api_key, media_type=media_type)
    except ReceiptScanError as exc:
        raise HTTPException(status_code=502, detail="Receipt scan failed") from exc
    except requests.RequestException as exc:
        # Connection failure / timeout to OpenRouter: surface as 502, keep the
        # upstream response body out of the error text the .NET filter forwards.
        raise HTTPException(status_code=502, detail="OpenRouter scan connection failed") from exc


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
    _require_cronometer_credentials()
    scan = _scan_photo(photo)
    return enrich_receipt(scan, search_fn=_find_foods, nutrients_fn=_get_nutrients)
