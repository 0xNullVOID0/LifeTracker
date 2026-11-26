"""Matching stage: receipt items -> Cronometer food candidates + nutrient profiles.

The scan stage (scanner.py) only knows receipt text; this stage knows Cronometer.
Each food item becomes a list of candidate foods — deduped REST search hits from
a few query spellings of the receipt line — with per-100 g nutrient profiles
fetched via the mobile API. The frontend picks the right candidate (top hit is
often ambiguous: Dutch abbreviations match several products) and renders either
the major macros or the full nutrient list from the same payload.
"""

from __future__ import annotations

import re
from typing import Any, Callable

from receipts.normalize import product_override, store_search_terms

# Only these receipt categories are worth searching. Deposit/service lines
# ("+STATIEGELD") and non-groceries scan as "other" and are skipped with a reason.
SEARCHABLE_CATEGORIES = ("food", "beverage")

# How many search hits per query to ask for; the candidate list is capped at
# `candidates` after dedup, and later queries only fill in when the first
# query produced fewer.
HITS_PER_QUERY = 10


def _name_query(item: dict) -> str:
    name = (item.get("name") or "").strip()
    return re.sub(r"[^a-z0-9]+", " ", name.lower()).strip()


def _raw_query(item: dict) -> str:
    """Query from the verbatim receipt line: drop the leading '+', counts and
    prices, keep the first few words (the product-name part of the line).

    '2 TRIPLE SALAM 5,69 11,38 B' -> 'triple salam'
    '1 AH WATER KZH 0,47'         -> 'ah water kzh'
    """
    # TODO KZH -> sparkling water and more abbreviations
    raw = (item.get("raw_text") or "").strip().lstrip("+")
    kept: list[str] = []
    for token in re.split(r"\s+", raw):
        # prices/counts/weights: start with a digit or are a single flag char
        if token[:1].isdigit() or len(token) == 1:
            continue
        kept.append(token.lower())
        if len(kept) >= 4:
            break
    return " ".join(kept)


def enrich_receipt(
    scan: dict,
    *,
    search_fn: Callable[[str], list[dict]],
    nutrients_fn: Callable[[int], dict],
    candidates: int = 10, # TODO make env setting or other config somewhere else
) -> dict:
    """Enrich a scan_receipt() result with food candidates and nutrients.

    search_fn(query)  -> food-search hits (dicts with food_id, food_source_id, ...)
    nutrients_fn(food_source_id) -> the mobile get_food_nutrients() response
    (per-100 g basis; the frontend scales or filters from it).

    Items with a non-food category land in `skipped` with a reason; their
    receipt line stays visible to the user but is not searched.
    """
    items_out: list[dict] = []
    skipped: list[dict] = []

    # TODO: translate receipt item names (mostly Dutch) to English before the Cronometer search — the food DB is English-first, so Dutch names rarely match. Remove once receipt text is translated (e.g. in the scanner stage) or this matching accepts Dutch.

    for item in scan.get("items", []):
        if item.get("category") not in SEARCHABLE_CATEGORIES:
            skipped.append({
                "raw_text": item.get("raw_text") or "",
                "name": item.get("name") or "",
                "reason": "non-food category",
            })
            continue

        pinned = product_override(item.get("raw_text"), item.get("name"))
        if pinned:
            # Known line: the exact DB row, no search needed.
            log.info("pinned item=%r food_source_id=%s name=%r",
                     item.get("raw_text"), pinned["food_source_id"], pinned["name"])
            cand = [{
                "food_id": None,
                "food_source_id": pinned["food_source_id"],
                "name": pinned["name"],
                "measure_desc": "",
                "score": 0,
                "source": pinned.get("source", ""),
                "type": "FOOD",
                "query": "override",
                "nutrients": None,
            }]
        else:
            cand = _search_candidates(item, store_terms, search_fn, candidates)

        for c in cand:
            c["nutrients"] = nutrients_fn(c["food_source_id"])

        items_out.append({
            "raw_text": item.get("raw_text") or "",
            "name": item.get("name") or "",
            "brand": item.get("brand"),
            "quantity": item.get("quantity"),
            "category": item.get("category"),
            "confidence": item.get("confidence"),
            "package_size": item.get("package_size"),
            "weight_grams": item.get("weight_grams"),
            "price": item.get("price"),
            "candidates": cand,
        })

    return {
        "receipt": scan.get("receipt"),
        "items": items_out,
        "skipped": skipped,
        "scan_meta": scan.get("_scan_meta"),
    }
