"""Cronometer API client: GWT-RPC web-login auth plus the REST food search.

Trimmed to what the receipt nutrition bridge needs: the GWT session
plumbing (login, authenticate, auth token, cookie persistence) and
find_foods().

NOTE: Cronometer has no public API. Session management uses the same
GWT-RPC protocol as the web app; the GWT magic values (permutation
hash, header) may change when Cronometer deploys new builds. Food
search is NOT GWT-RPC — the findFoods RPC was removed from
Cronometer's serialization policy, so find_foods() goes through the
REST JSON food-search API.
"""

import logging
import os
import pickle
import re
from pathlib import Path

import requests
from requests.cookies import CookieConflictError

logger = logging.getLogger(__name__)

# URLs
LOGIN_HTML_URL = "https://cronometer.com/login/"
LOGIN_API_URL = "https://cronometer.com/login"
GWT_BASE_URL = "https://cronometer.com/cronometer/app"

# Food search moved off GWT-RPC to a REST JSON API (observed 2026-08-19).
# The old findFoods RPC no longer exists: its FoodSearchTabSelection
# parameter type was removed from Cronometer's serialization policy, so
# calling it returns IncompatibleRemoteServiceException.
FOOD_SEARCH_URL = "https://cronometer.com/api/v3/user/{user_id}/food-search/string"
GWT_NOCACHE_JS_URL = "https://cronometer.com/cronometer/cronometer.nocache.js"
GWT_CACHE_JS_URL = "https://cronometer.com/cronometer/{permutation}.cache.js"

# GWT magic values — used as fallbacks if auto-discovery fails.
DEFAULT_GWT_CONTENT_TYPE = "text/x-gwt-rpc; charset=UTF-8"
DEFAULT_GWT_MODULE_BASE = "https://cronometer.com/cronometer/"
DEFAULT_GWT_PERMUTATION = "CBC38FBB0A1527BD5E68722DD9DABD27"
DEFAULT_GWT_HEADER = "76FC4464E20E53D16663AC9A96A486B3"

GWT_AUTHENTICATE = (
    "7|0|5|https://cronometer.com/cronometer/|"
    "{gwt_header}|"
    "com.cronometer.shared.rpc.CronometerService|"
    "authenticate|java.lang.Integer/3438268394|"
    "1|2|3|4|1|5|5|-300|"
)

GWT_GENERATE_AUTH_TOKEN = (
    "7|0|8|https://cronometer.com/cronometer/|"
    "{gwt_header}|"
    "com.cronometer.shared.rpc.CronometerService|"
    "generateAuthorizationToken|java.lang.String/2004016611|"
    "I|com.cronometer.shared.user.AuthScope/2065601159|"
    "{nonce}|1|2|3|4|4|5|6|6|7|8|{user_id}|3600|7|2|"
)

# (connect, read) seconds.
REQUEST_TIMEOUT = (10, 60)


class SessionExpiredError(RuntimeError):
    """Cronometer rejected the session (expired or logged out server-side)."""


class CronometerClient:
    """Client for the Cronometer GWT-RPC API.

    Credentials are read from CRONOMETER_USERNAME and CRONOMETER_PASSWORD
    environment variables, or can be passed directly.
    """

    def __init__(
        self,
        username: str | None = None,
        password: str | None = None,
        gwt_permutation: str | None = None,
        gwt_header: str | None = None,
    ):
        self.username = username or os.environ.get("CRONOMETER_USERNAME", "")
        self.password = password or os.environ.get("CRONOMETER_PASSWORD", "")
        self.gwt_permutation = gwt_permutation or DEFAULT_GWT_PERMUTATION
        self.gwt_header = gwt_header or DEFAULT_GWT_HEADER

        if not self.username or not self.password:
            raise ValueError(
                "Cronometer credentials required. Set CRONOMETER_USERNAME and "
                "CRONOMETER_PASSWORD environment variables, or pass them directly."
            )

        self.session = requests.Session()
        self.session.headers.update({"User-Agent": "cronometer-mcp/0.1"})
        self.nonce: str | None = None
        self.user_id: str | None = None
        self._authenticated = False
        self._cookie_path = Path(
            os.environ.get("CRONOMETER_DATA_DIR", Path.home() / ".local" / "share" / "cronometer-mcp")
        ) / ".session_cookies"

    def _get_anticsrf(self) -> str:
        """Step 1: Fetch the login page and extract the anti-CSRF token."""
        resp = self.session.get(LOGIN_HTML_URL, timeout=REQUEST_TIMEOUT)
        resp.raise_for_status()
        match = re.search(r'name="anticsrf"\s+value="([^"]+)"', resp.text)
        if not match:
            raise RuntimeError("Could not find anti-CSRF token on login page")
        return match.group(1)

    def _login(self, anticsrf: str) -> None:
        """Step 2: POST credentials to the login endpoint."""
        resp = self.session.post(
            LOGIN_API_URL,
            data={
                "anticsrf": anticsrf,
                "username": self.username,
                "password": self.password,
            },
            headers={"Content-Type": "application/x-www-form-urlencoded"},
            timeout=REQUEST_TIMEOUT,
        )
        resp.raise_for_status()
        result = resp.json()
        if result.get("error"):
            raise RuntimeError(f"Login failed: {result['error']}")
        if not (result.get("success") or result.get("redirect")):
            raise RuntimeError(f"Login failed: unexpected response {result}")

        # Extract sesnonce cookie
        self.nonce = self._cookie_value("sesnonce")
        if not self.nonce:
            raise RuntimeError("Login succeeded but no sesnonce cookie received")
        logger.info("Login successful")

    def _discover_gwt_hashes(self) -> None:
        """Discover current GWT permutation and header hashes.

        Fetches the GWT bootstrap JS to get the permutation hash, then
        fetches the compiled cache.js to extract the serialization policy
        hash (GWT header) for the 'app' endpoint.

        Falls back to the hardcoded defaults if discovery fails.
        """
        try:
            # Step 1: Get permutation hash from nocache.js
            resp = self.session.get(GWT_NOCACHE_JS_URL, timeout=REQUEST_TIMEOUT)
            resp.raise_for_status()
            perm_match = re.search(r"='([A-F0-9]{32})'", resp.text)
            if not perm_match:
                logger.warning("Could not extract permutation hash; using default")
                return
            permutation = perm_match.group(1)

            # Step 2: Get GWT header from the compiled cache.js
            cache_url = GWT_CACHE_JS_URL.replace("{permutation}", permutation)
            resp = self.session.get(cache_url, timeout=REQUEST_TIMEOUT)
            resp.raise_for_status()
            # The 'app' endpoint hash appears as: 'app','<32-HEX>'
            header_match = re.search(
                r"'app','([A-F0-9]{32})'", resp.text
            )
            if not header_match:
                logger.warning(
                    "Could not extract GWT header from cache.js; using default"
                )
                # Still update permutation even if header extraction fails
                self.gwt_permutation = permutation
                return

            self.gwt_permutation = permutation
            self.gwt_header = header_match.group(1)
            logger.info(
                "GWT hashes discovered: permutation=%s, header=%s",
                self.gwt_permutation,
                self.gwt_header,
            )
        except Exception:
            logger.warning(
                "GWT hash discovery failed; using defaults", exc_info=True
            )

    def _gwt_authenticate(self) -> None:
        """Step 3: GWT authentication to get user ID."""
        body = GWT_AUTHENTICATE.replace("{gwt_header}", self.gwt_header)
        resp = self.session.post(
            GWT_BASE_URL,
            data=body,
            headers={
                "content-type": DEFAULT_GWT_CONTENT_TYPE,
                "x-gwt-module-base": DEFAULT_GWT_MODULE_BASE,
                "x-gwt-permutation": self.gwt_permutation,
            },
            timeout=REQUEST_TIMEOUT,
        )
        resp.raise_for_status()

        match = re.search(r"OK\[(\d+),", resp.text)
        if not match:
            raise RuntimeError(
                f"GWT authenticate failed to extract user ID. "
                f"Response: {resp.text[:200]}"
            )
        self.user_id = match.group(1)

        # Update nonce from cookies
        new_nonce = self._cookie_value("sesnonce")
        if new_nonce:
            self.nonce = new_nonce
        logger.info("GWT auth successful, user_id=%s", self.user_id)

    def _generate_auth_token(self) -> str:
        """Step 4: Generate a short-lived auth token for export requests."""
        body = GWT_GENERATE_AUTH_TOKEN.replace("{gwt_header}", self.gwt_header)
        body = body.replace("{nonce}", self.nonce or "")
        body = body.replace("{user_id}", self.user_id or "")

        resp = self.session.post(
            GWT_BASE_URL,
            data=body,
            headers={
                "content-type": DEFAULT_GWT_CONTENT_TYPE,
                "x-gwt-module-base": DEFAULT_GWT_MODULE_BASE,
                "x-gwt-permutation": self.gwt_permutation,
            },
            timeout=REQUEST_TIMEOUT,
        )
        resp.raise_for_status()

        # A dead session still returns HTTP 200, with a GWT exception payload:
        #   //EX[2,1,["...NotLoggedInException/844385496","Invalid or expired
        #   session"],0,7]
        # The regex below would happily extract the exception class name as the
        # "token", so _restore_session() would treat a dead session as valid and
        # every later export would 403. Reject //EX before parsing.
        if resp.text.lstrip().startswith("//EX"):
            raise SessionExpiredError(
                f"Session rejected while generating auth token: {resp.text[:200]}"
            )

        match = re.search(r'"([^"]+)"', resp.text)
        if not match:
            raise RuntimeError(
                f"Failed to extract auth token. Response: {resp.text[:200]}"
            )
        token = match.group(1)
        logger.info("Auth token generated")
        return token

    def _cookie_value(self, name: str) -> str | None:
        """Read a cookie, tolerating duplicates.

        _save_session() flattens the jar with get_dict(), which drops the
        domain, so _restore_session() re-adds cookies with domain "". Once the
        server then sets its own domain-scoped copy, the jar holds two cookies
        of the same name and requests' cookies.get() raises
        CookieConflictError.

        That mattered: the raise aborted the session-nonce refresh, leaving a
        stale nonce behind, and every later GWT call failed with
        NotLoggedInException. Prefer the most recently set value.
        """
        try:
            value = self.session.cookies.get(name)
        except CookieConflictError:
            value = None
        if value is not None:
            return value
        values = [c.value for c in self.session.cookies if c.name == name]
        return values[-1] if values else None

    def _save_session(self) -> None:
        """Persist session cookies and auth state to disk."""
        self._cookie_path.parent.mkdir(parents=True, exist_ok=True)
        data = {
            "cookies": self.session.cookies.get_dict(),
            "nonce": self.nonce,
            "user_id": self.user_id,
            "gwt_permutation": self.gwt_permutation,
            "gwt_header": self.gwt_header,
        }
        self._cookie_path.write_bytes(pickle.dumps(data))
        logger.debug("Session saved to %s", self._cookie_path)

    def _restore_session(self) -> bool:
        """Try to restore a previous session from disk. Returns True if valid."""
        if not self._cookie_path.exists():
            return False
        try:
            data = pickle.loads(self._cookie_path.read_bytes())
            for k, v in data["cookies"].items():
                self.session.cookies.set(k, v)
            self.nonce = data["nonce"]
            self.user_id = data["user_id"]
            self.gwt_permutation = data.get("gwt_permutation", self.gwt_permutation)
            self.gwt_header = data.get("gwt_header", self.gwt_header)
            # Validate with a lightweight GWT call (generateAuthToken)
            self._discover_gwt_hashes()
            token = self._generate_auth_token()
            if token:
                logger.info("Restored saved session")
                return True
        except Exception:
            pass

        self._discard_session()
        return False

    def _discard_session(self) -> None:
        """Forget a dead session: cookies, auth state and the saved pickle.

        Drop the dead cookies as well as the pickle. Leaving them on the
        session poisons the fresh login that follows: Cronometer serves
        /login/ differently to a request carrying a stale session cookie, and
        the anti-CSRF token is missing from that variant.
        """
        self.session.cookies.clear()
        self.nonce = None
        self.user_id = None
        self._cookie_path.unlink(missing_ok=True)

    def _reauthenticate(self) -> None:
        """Replace a session that died mid-process with a fresh login.

        authenticate() caches success for the life of the process, so without
        this a session expiring server-side breaks every call until restart.
        """
        logger.info("Session expired; logging in again")
        self._authenticated = False
        self._discard_session()
        self.authenticate()

    def authenticate(self) -> None:
        """Full authentication flow: discover hashes, login, GWT auth."""
        if self._authenticated:
            return
        if self._restore_session():
            self._authenticated = True
            return
        self._discover_gwt_hashes()
        anticsrf = self._get_anticsrf()
        self._login(anticsrf)
        self._gwt_authenticate()
        self._authenticated = True
        self._save_session()

    def find_foods(self, query: str, max_results: int = 50) -> list[dict]:
        """Search Cronometer's food database via the REST food-search API.

        Backed by FOOD_SEARCH_URL, not GWT-RPC: Cronometer removed the findFoods
        RPC, so the old pipe-delimited path can no longer work.

        Args:
            query: Search term.  The Cronometer web app uppercases queries
                   before sending; this method does the same automatically.
            max_results: Maximum number of results to return (default 50).
                         The web app uses 50 for typeahead, 250 for a full
                         search.

        Returns:
            List of dicts, each with keys:

            - ``food_id`` (int): Numeric food identifier.
            - ``food_source_id`` (int): Source database identifier; the mobile
              client's get_food_nutrients() takes this.
            - ``name`` (str): Food name as stored in Cronometer.
            - ``measure_desc`` (str): Default measure description
              (e.g. ``"1 large - 50g"``).
            - ``score`` (int): Relevance score from the search engine.
            - ``source`` (str): Origin database (``NCCDB``, ``USDA``, ``CRDB``,
              ``FDCBranded``, ...). Useful for picking a canonical entry when
              several databases carry the same food.
            - ``type`` (str): ``FOOD``, ``RECIPE`` or similar.

            Unlike the old RPC, this returns both ids, so a follow-up food
            detail call is no longer needed just to resolve food_id.
        """
        self.authenticate()
        for attempt in range(2):
            resp = self.session.get(
                FOOD_SEARCH_URL.format(user_id=self.user_id),
                params={
                    "query": query.upper(),
                    "maxResults": max_results,
                    "sources": "All",
                    "categoryId": 0,
                    "selectedTab": "ALL",
                    "type": "All",
                },
                timeout=REQUEST_TIMEOUT,
            )
            if resp.status_code in (401, 403) and not attempt:
                self._reauthenticate()
                continue
            resp.raise_for_status()
            return [self._map_search_hit(hit) for hit in resp.json()]

    @staticmethod
    def _map_search_hit(hit: dict) -> dict:
        """Map one REST food-search hit onto the find_foods() contract.

        Careful with the id fields: the REST payload's ``measureId`` is what the
        rest of this client calls ``food_id``, and its ``id`` is
        ``food_source_id``. Verified against a known food (Safe Catch tuna =
        food_source_id 24272784 / food_id 66395420). Taking ``measureId`` to be
        a measure id would silently produce unusable diary entries.
        """
        return {
            "food_id": hit.get("measureId"),
            "food_source_id": hit.get("id"),
            "name": hit.get("name", ""),
            "measure_desc": hit.get("measureDisplayName", ""),
            "score": hit.get("score", 0),
            "source": hit.get("source", ""),
            "type": hit.get("type", ""),
        }
