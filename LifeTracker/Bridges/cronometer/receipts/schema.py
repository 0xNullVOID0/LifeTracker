"""JSON schema for receipt extraction, passed to the Responses API as a strict `text.format`.

Shape follows the receipt-to-nutrition brainstorm's normalized model: receipt-level
fields plus per-item detail enough for Cronometer matching (name + weight_grams +
raw_text fallback). `additionalProperties: false` everywhere so a stray field
fails validation instead of sneaking into the pipeline.
"""

RECEIPT_SCHEMA: dict = {
    "type": "object",
    "additionalProperties": False,
    "required": ["receipt", "items"],
    "properties": {
        "receipt": {
            "type": "object",
            "additionalProperties": False,
            "required": ["store", "purchased_at", "currency", "total"],
            "properties": {
                "store": {"type": "string"},
                "location": {"type": ["string", "null"]},
                "purchased_at": {"type": "string"},
                # True when the receipt printed no date/time and the value is inferred
                "timestamp_is_guess": {"type": "boolean"},
                "currency": {"type": "string"},
                "receipt_no": {"type": ["string", "null"]},
                "subtotal": {"type": ["number", "null"]},
                "discounts": {"type": ["number", "null"]},
                "tax": {"type": ["number", "null"]},
                "total": {"type": "number"},
                "loyalty_id_present": {"type": "boolean"},
                # How many physical receipts are visible in the photo (>1 means mixed content)
                "receipt_count": {"type": "integer", "minimum": 1},
            },
        },
        "items": {
            "type": "array",
            "items": {
                "type": "object",
                "additionalProperties": False,
                "required": ["raw_text", "name", "quantity", "category", "confidence"],
                "properties": {
                    # Verbatim receipt text for this line; the matcher's fallback source
                    "raw_text": {"type": "string"},
                    "name": {"type": "string"},
                    "brand": {"type": ["string", "null"]},
                    # How many packages/baskets/units of this line were purchased
                    "quantity": {"type": "number"},
                    "package_size": {
                        "type": ["object", "null"],
                        "additionalProperties": False,
                        "properties": {
                            "value": {"type": "number"},
                            "unit": {"enum": ["g", "ml", "kg", "l", "piece"]},
                        },
                    },
                    # True for loose-weighed items (produce, deli): weight_grams is the stated receipt weight
                    "weighed_item": {"type": "boolean"},
                    "weight_grams": {"type": ["number", "null"]},
                    "unit_price": {"type": ["number", "null"]},
                    "price": {"type": ["number", "null"]},
                    "discount": {"type": ["number", "null"]},
                    # Promo text as printed (e.g. "BUY 2 GET 1 FREE"); allocation happens in code, not here
                    "promo": {"type": ["string", "null"]},
                    "barcode": {"type": ["string", "null"]},
                    "category": {"enum": ["food", "beverage", "household", "other"]},
                    # 0..1: how sure the model is in name + quantity + weights
                    "confidence": {"type": "number", "minimum": 0, "maximum": 1},
                    # Set when the line is ambiguous or unreadable in parts
                    "ambiguous": {"type": "boolean"},
                },
            },
        },
    },
}

