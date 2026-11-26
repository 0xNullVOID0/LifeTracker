"""Read-only client for Cronometer's mobile JSON API."""

import logging
import math
import os
from datetime import datetime

import requests

logger = logging.getLogger(__name__)

BASE_URL = "https://mobile.cronometer.com"
REQUEST_TIMEOUT = (10, 60)

_APP_AUTH = {
    "api": 3,
    "os": "Android",
    "build": "2807",
    "flavour": "free",
}


class MobileCronometerError(RuntimeError):
    """Raised when a Cronometer mobile API request fails."""


class MobileCronometerClient:
    """Fetch food nutrient profiles without writing to the diary."""

    def __init__(self, username: str | None = None, password: str | None = None):
        self.username = username or os.environ.get("CRONOMETER_USERNAME", "")
        self.password = password or os.environ.get("CRONOMETER_PASSWORD", "")
        self._user_id: int | None = None
        self._token: str | None = None
        self._nutrient_defs: dict[int, dict] | None = None
        self._http = requests.Session()
        self._http.headers.update({
            "user-agent": "Dart/3.9 (dart:io)",
            "content-type": "text/plain; charset=utf-8",
            "accept-encoding": "gzip",
        })

    def _get_credentials(self) -> tuple[str, str]:
        if not self.username or not self.password:
            raise MobileCronometerError(
                "CRONOMETER_USERNAME and CRONOMETER_PASSWORD are required."
            )
        return self.username, self.password

    def login(self) -> None:
        """Authenticate and keep the session token in memory only."""
        username, password = self._get_credentials()
        payload = {
            "email": username,
            "password": password,
            "timezone": datetime.now().astimezone().tzname(),
            "userCode": None,
            "build": "4.48.2 b2807-a",
            "device": "Android 14 (SDK 34), Google Pixel 6 Pro",
            "firebaseToken": "",
            "features": {
                "food_search_config": (
                    '{"newSearch": true, "newSpellcheck": true}'
                ),
                "use_gpt_autofill": "true",
            },
            "auth": {"userId": None, "token": None, **_APP_AUTH},
            "lastSeen": 0,
            "config": {"call_version": 2},
        }
        try:
            response = self._http.post(
                BASE_URL + "/api/v2/login", json=payload, timeout=REQUEST_TIMEOUT
            )
        except requests.RequestException:
            logger.warning("Cronometer mobile login request failed.")
            raise MobileCronometerError("Cronometer mobile login failed.") from None
        try:
            response.raise_for_status()
        except requests.HTTPError:
            # Never surface the HTTP status line, reason, or URL.
            logger.warning(
                "Cronometer mobile login rejected (status %s).",
                getattr(response, "status_code", None),
            )
            raise MobileCronometerError("Cronometer mobile login failed.") from None
        try:
            data = response.json()
        except ValueError:
            logger.warning("Cronometer mobile login returned unreadable JSON.")
            raise MobileCronometerError("Cronometer mobile login failed.") from None
        if not isinstance(data, dict) or data.get("result") not in (None, "SUCCESS"):
            raise MobileCronometerError("Cronometer mobile login failed.")

        user_id = data.get("id")
        token = data.get("sessionKey")
        if type(user_id) is not int or user_id <= 0 or not isinstance(token, str) or not token.strip():
            raise MobileCronometerError("Cronometer mobile login returned invalid session data.")

        self._user_id = user_id
        self._token = token
        logger.info(
            "Cronometer mobile login successful (userId=%d)", self._user_id
        )

    def _ensure_auth(self) -> None:
        if self._token is None:
            self.login()

    def _invalidate_session(self) -> None:
        self._token = None

    def _auth_block(self) -> dict:
        return {"userId": self._user_id, "token": self._token, **_APP_AUTH}

    def _request(self, endpoint: str, payload: dict, *, _retried: bool = False) -> object:
        """Send an authenticated v2 request, retrying once after re-login."""
        self._ensure_auth()
        body = dict(payload)
        body["auth"] = self._auth_block()
        body.setdefault("lastSeen", 0)
        body.setdefault("config", {"call_version": 1})

        try:
            response = self._http.post(
                BASE_URL + endpoint, json=body, timeout=REQUEST_TIMEOUT
            )
        except requests.RequestException:
            logger.warning("Cronometer mobile transport error for %s.", endpoint)
            raise MobileCronometerError(
                "Cronometer mobile transport error."
            ) from None
        if response.status_code in (401, 403) and not _retried:
            logger.warning(
                "Cronometer mobile auth rejected (%d); re-authenticating",
                response.status_code,
            )
            self._invalidate_session()
            self.login()
            return self._request(endpoint, payload, _retried=True)

        try:
            response.raise_for_status()
        except requests.HTTPError:
            # Never surface the HTTP status line, reason, or URL.
            logger.warning(
                "Cronometer mobile API request failed (status %s) for %s.",
                getattr(response, "status_code", None),
                endpoint,
            )
            raise MobileCronometerError(
                "Cronometer mobile API request failed."
            ) from None
        try:
            data = response.json()
        except ValueError:
            logger.warning(
                "Cronometer mobile API returned unreadable JSON for %s.", endpoint
            )
            raise MobileCronometerError(
                "Cronometer mobile API returned an invalid response."
            ) from None
        if isinstance(data, dict) and data.get("result") in ("FAIL", "FAILURE"):
            if not _retried:
                logger.warning(
                    "Cronometer mobile request to %s failed; re-authenticating",
                    endpoint,
                )
                self._invalidate_session()
                self.login()
                return self._request(endpoint, payload, _retried=True)
            raise MobileCronometerError(
                "Cronometer mobile API returned FAILURE for "
                f"{endpoint} after re-authenticating."
            )
        return data

    def get_food(self, food_source_id: int) -> dict:
        """Fetch a food object, including its per-100 g nutrient list."""
        food = self._request(
            "/api/v2/get_food",
            {"id": food_source_id, "config": {"call_version": 1}},
        )
        if not isinstance(food, dict):
            raise MobileCronometerError("Cronometer mobile API returned an invalid food record.")
        return food

    def get_nutrient_definitions(self) -> dict[int, dict]:
        """Fetch and cache the account's nutrient ID/name/unit catalog."""
        if self._nutrient_defs is None:
            data = self._request(
                "/api/v2/get_nutrients", {"config": {"call_version": 1}}
            )
            nutrients = data.get("nutrients") if isinstance(data, dict) else None
            if not isinstance(nutrients, list):
                # Keep the lookup usable and try fetching the catalog on the next call.
                return {}
            self._nutrient_defs = {
                nutrient["id"]: nutrient
                for nutrient in nutrients
                if isinstance(nutrient, dict) and type(nutrient.get("id")) is int
            }
        return self._nutrient_defs

    def get_food_nutrients(
        self, food_source_id: int, weight_grams: float = 100.0
    ) -> dict:
        """Return all nutrients Cronometer stores for a food, scaled by weight."""
        if not isinstance(weight_grams, (int, float)) or not math.isfinite(weight_grams):
            raise ValueError("weight_grams must be a finite number.")
        if weight_grams <= 0:
            raise ValueError("weight_grams must be greater than zero.")

        food = self.get_food(food_source_id)
        definitions = self.get_nutrient_definitions()
        scale = weight_grams / 100.0
        nutrients = []
        for nutrient in food.get("nutrients", []):
            if not isinstance(nutrient, dict):
                continue
            nutrient_id = nutrient.get("id")
            amount = nutrient.get("amount")
            if not isinstance(nutrient_id, int) or not isinstance(amount, (int, float)):
                continue
            definition = definitions.get(nutrient_id, {})
            name = definition.get("name")
            unit = definition.get("unit")
            category = definition.get("category")
            nutrients.append({
                "id": nutrient_id,
                "name": name if isinstance(name, str) and name.strip() else f"ID {nutrient_id}",
                "amount": round(amount * scale, 4),
                "unit": unit if isinstance(unit, str) else "",
                "category": category if isinstance(category, str) else None,
            })

        return {
            "status": "success",
            "food": {
                "food_source_id": food_source_id,
                "name": food.get("name", ""),
                "source": food.get("source", ""),
            },
            "basis": {
                "weight_grams": float(weight_grams),
                "note": "Cronometer stores food nutrients per 100 g.",
            },
            "nutrient_count": len(nutrients),
            "nutrients": nutrients,
        }
