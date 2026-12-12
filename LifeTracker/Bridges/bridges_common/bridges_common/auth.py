"""Shared API-key authentication helpers for LifeTracker FastAPI bridges."""

from __future__ import annotations

import hashlib
import hmac

from fastapi import Header, HTTPException


def fixed_equals(left: str, right: str) -> bool:
    """Hash both sides first so constant-time comparison never leaks key length."""
    a = hashlib.sha256(left.encode("utf-8")).digest()
    b = hashlib.sha256(right.encode("utf-8")).digest()
    return hmac.compare_digest(a, b)


def make_api_key_dependency(expected_key: str, *, unconfigured_detail: str = "Bridge API key is not configured"):
    """Return a FastAPI dependency that validates the X-API-Key header against expected_key."""
    def require_bridge_api_key(x_api_key: str | None = Header(default=None, alias="X-API-Key")):
        if not expected_key.strip():
            raise HTTPException(status_code=500, detail=unconfigured_detail)
        if not fixed_equals(x_api_key or "", expected_key):
            raise HTTPException(status_code=401, detail="Invalid API key")

    return require_bridge_api_key
