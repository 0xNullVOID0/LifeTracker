"""Deterministic post-scan fixes: things the model should not be trusted with.

Store normalization: the same chain of stores prints under different names on
different receipts — 'Lidl' vs 'Lidl Zwolle' (city appended), 'LIDL' vs
'Albert Heijn' vs 'ALBERT HEIJN 1491' (case + store code). Grouping per-store
history requires one canonical value; that mapping is code, not a model
judgment (see work-log §2.3: deterministic checks stay out of the LLM).

Product aliases: receipt lines carry Dutch abbreviations and store codes that
are not in Cronometer's (English-first) food DB — 'AH WATER KZH' is a
carbonated mineral water, never a food name. Same principle: a hand-maintained
table, not an LLM guess.
"""

from __future__ import annotations

import re

# alias key -> canonical name. Matched with word boundaries on the
# lowercased, whitespace-collapsed receipt string, so 'lidl' catches
# 'Lidl Zwolle' and 'ALIDL' would too; 'albert heijn' catches
# 'ALBERT HEIJN 1491'.
_ALIASES: dict[str, str] = {
    "albert heijn": "Albert Heijn",
    "alsmarkt": "Albert Heijn",
    "als market": "Albert Heijn",
    "ah": "Albert Heijn",
    "lidl": "Lidl",
    "jumbo": "Jumbo",
    "jet": "Jumbo",
}


# Canonical name -> query spellings Cronometer's food DB actually carries house
# brands under. Albert Heijn is the clear case: 'Ah', 'AH' and 'Albert Heijn'
# all hit, and the short form is what the DB uses most. Most useful first.
_SEARCH_TERMS: dict[str, tuple[str, ...]] = {
    "Albert Heijn": ("ah", "albert heijn"),
    "Lidl": ("lidl",),
    "Jumbo": ("jumbo",),
}


def store_search_terms(store: str | None) -> list[str]:
    """Query spellings for a canonical store name.

    'Albert Heijn' -> ['ah', 'albert heijn']; unknown stores fall back to their
    own lowercased name; no store -> [].
    """
    if not store:
        return []
    return list(_SEARCH_TERMS.get(store, (store.lower(),)))


# Receipt wording -> a pinned Cronometer food. Ordered, first match wins.
# `food_source_id` is the exact DB row (NCCDB "Sparkling Water, Unsweetened",
# food #463578), so matching lines skip the search and resolve directly.
# Keys match against the normalized line, so punctuation and case are gone.
_PRODUCT_OVERRIDES: tuple[tuple[re.Pattern[str], dict], ...] = (
    # '1 AH WATER KZH', 'Min. water bruisend' (kzh = koolzuurhoudend, bruisend = sparkling),
    # 'Italiaans water'
    (re.compile(r"\bwater\s+(?:kzh|bruisend)\b|\b(?:min(?:eraal)?|italiaans)\s+water\b"),
     {"name": "Sparkling Water, Unsweetened", "food_source_id": 463578, "source": "NCCDB"}),
)


def product_override(raw_text: str | None, name: str | None = None) -> dict | None:
    """Pinned Cronometer food for a receipt line we know by heart, else None.

    Matches on the normalized receipt line first, then on the model's cleaned
    name, so 'Min. water bruisend' and 'AH WATER KZH' both resolve. Patterns
    are whole-word, so 'water' alone does not hit the 'water kzh' rule.
    """
    for text in (raw_text, name):
        key = _normalize_product_text(text)
        if not key:
            continue
        for pattern, pinned in _PRODUCT_OVERRIDES:
            if pattern.search(key):
                return dict(pinned)
    return None


def _normalize_product_text(text: str | None) -> str:
    # 'Min.' -> 'min', strip the leading '+' and counts/prices, collapse spaces
    text = (text or "").lower().replace(".", " ").lstrip("+ ")
    return re.sub(r"\s+", " ", re.sub(r"[^a-z0-9 ]+", " ", text)).strip()


def normalize_store(raw: str | None) -> str | None:
    """Collapse a receipt-printed store name to its canonical form.

    'Lidl Zwolle' -> 'Lidl', 'ALBERT HEIJN 1491' -> 'Albert Heijn',
    'LIDL' -> 'Lidl'. Unknown stores fall back to their title-cased name so
    at least casing groups: 'ALDI' -> 'Aldi'.
    """
    if raw is None:
        return None
    text = re.sub(r"\s+", " ", raw).strip().lower()
    if not text:
        return raw  # empty string stays empty; the schema allows it
    for alias, canonical in _ALIASES.items():
        if re.search(rf"\b{re.escape(alias)}\b", text):
            return canonical
    return raw.strip().title()
