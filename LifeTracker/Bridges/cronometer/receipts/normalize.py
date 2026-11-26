"""Deterministic post-scan fixes: things the model should not be trusted with.

Store normalization: the same chain of stores prints under different names on
different receipts — 'Lidl' vs 'Lidl Zwolle' (city appended), 'LIDL' vs
'Albert Heijn' vs 'ALBERT HEIJN 1491' (case + store code). Grouping per-store
history requires one canonical value; that mapping is code, not a model
judgment (see work-log §2.3: deterministic checks stay out of the LLM).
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
