"""Vendored Cronometer API clients from the cronometer-mcp project (https://github.com/rwestergren/cronometer-api-mcp)

Two transports, both unofficial:
- CronometerClient: web-login auth plus the REST food search.
- MobileCronometerClient: the mobile app's JSON API. Used for per-food
  nutrient lookups (get_food_nutrients).
"""

from .client import CronometerClient, SessionExpiredError
from .mobile_client import MobileCronometerClient, MobileCronometerError

__all__ = [
    "CronometerClient",
    "SessionExpiredError",
    "MobileCronometerClient",
    "MobileCronometerError",
]
