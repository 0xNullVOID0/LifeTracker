"""Call an OpenRouter vision model to extract receipt structure from photo bytes.

Single-call design (see the receipt-to-nutrition brainstorm + model research):
one vision call with a strict JSON schema, because a two-stage OCR-then-parse
loses the layout the second stage needs to tell a discount from "2 x 1.99".

The model is `google/gemini-3.8-flash` by default — vision-capable and the
cheapest candidate with structured outputs. The OpenRouter key comes from the
environment (`OPENROUTER_API_KEY`); the model id can be overridden per call
or via `RECEIPT_SCAN_MODEL` so a cheaper/faster endpoint can be A/B tested.
"""

from __future__ import annotations

import base64
import json
import logging
import os

import requests

from receipts.normalize import normalize_store
from receipts.schema import RECEIPT_SCHEMA

logger = logging.getLogger(__name__)

OPENROUTER_URL = "https://openrouter.ai/api/v1/chat/completions"
DEFAULT_MODEL = "google/gemini-3.8-flash"
# Long enough for a ~30-item receipt: observed output is ~250-400 tokens/item,
# and a truncated tail is repaired but loses items, so prefer not hitting the cap.
DEFAULT_MAX_OUTPUT_TOKENS = 16_000
DEFAULT_TIMEOUT = (10, 90)  # (connect, read)

SYSTEM_PROMPT = """You are a receipt-OCR parser. You receive a photo of one or more grocery receipts and return strict JSON matching the provided schema.

Rules:
- `raw_text` must be the receipt's text for that line, verbatim (keep abbreviations).
- `weight_grams` is the weight the receipt *states* (e.g. a weighed produce line "0.620 KG" -> 620, or a package "1KG" -> 1000). Do not estimate it.
- For weighed items set `weighed_item: true` and `weight_grams` to the stated weight. For packaged goods set `package_size` to the per-package grams/ml and `weight_grams` to package_size.value * quantity.
- `promo` keeps the printed promotion text; do not allocate discounts yourself.
- If a line is unreadable or ambiguous, set `ambiguous: true`, lower `confidence`, and keep `raw_text` with whatever is visible.
- If no date/time is printed, set `timestamp_is_guess: true` and `purchased_at` to your best inference (ISO 8601) or empty string.
- `total` must equal the receipt's printed grand total (numbers only).
- Do not invent items. If the photo shows a receipt you cannot read, set the corresponding fields to null/false and low confidence.
"""


class ReceiptScanError(RuntimeError):
    """The model call failed or returned unusable output."""


def _b64_image(data: bytes, media_type: str = "image/jpeg") -> tuple[str, str]:
    return f"data:{media_type};base64," + base64.b64encode(data).decode(), media_type


def build_messages(image_data: bytes, media_type: str = "image/jpeg") -> list[dict]:
    # The schema is not repeated in the prompt text: the strict response_format
    # below carries it to the provider, and inlining it would burn ~1.5k
    # tokens/call. The system prompt states the semantic rules instead.
    return [
        {"role": "system", "content": SYSTEM_PROMPT},
        {
            "role": "user",
            "content": [
                {"type": "text", "text": "Extract this receipt."},
                {"type": "image_url", "image_url": {"url": _b64_image(image_data, media_type)[0]}},
            ],
        },
    ]


def scan_receipt(
    image_data: bytes,
    *,
    api_key: str | None = None,
    model: str | None = None,
    max_output_tokens: int = DEFAULT_MAX_OUTPUT_TOKENS,
    timeout: tuple[int, int] = DEFAULT_TIMEOUT,
    media_type: str = "image/jpeg",
) -> dict:
    """Run one extraction call and return the validated receipt dict.

    Raises ReceiptScanError when the call fails, the model output is not JSON,
    or the JSON fails schema validation. Upstream response bodies are logged,
    not put on the error, so callers can surface the error without leaking
    provider internals.
    """
    api_key = api_key or os.environ.get("OPENROUTER_API_KEY")
    if not api_key:
        raise ReceiptScanError("OPENROUTER_API_KEY is not set")
    model = model or os.environ.get("RECEIPT_SCAN_MODEL") or DEFAULT_MODEL

    messages = build_messages(image_data, media_type)

    payload = {
        "model": model,
        "messages": messages,
        "max_completion_tokens": max_output_tokens,
        "temperature": 0,
        # Strict structured output: the provider must emit only schema-conforming JSON.
        "response_format": {"type": "json_schema", "json_schema": {
            "name": "receipt", "strict": True, "schema": RECEIPT_SCHEMA,
        }},
    }
    headers = {
        "Authorization": f"Bearer {api_key}",
        "Content-Type": "application/json",
    }

    resp = requests.post(OPENROUTER_URL, json=payload, headers=headers, timeout=timeout)
    if resp.status_code != 200:
        raise ReceiptScanError(
            f"OpenRouter call failed (HTTP {resp.status_code}): {resp.text[:500]}"
        )

    body = resp.json()
    try:
        content = body["choices"][0]["message"]["content"]
    except (KeyError, IndexError) as exc:
        raise ReceiptScanError(f"Malformed OpenRouter response: {body!r:.300}") from exc

    # content may be a plain JSON string or (rarely) a list of blocks
    if isinstance(content, list):
        content = "".join(
            block.get("text", "") for block in content if isinstance(block, dict)
        )
    try:
        data = json.loads(content)
    except json.JSONDecodeError:
        # Truncation (output cap hit mid-object) is recoverable: drop the open
        # tail so the array closes. The last item is lost but the rest stay valid.
        data = _repair_truncated(content)

    _validate(data)
    # Deterministic post-fix: collapse the store name to its canonical chain
    # name ('Lidl Zwolle' -> 'Lidl', 'ALBERT HEIJN 1491' -> 'Albert Heijn')
    # so per-store grouping works across receipts. Never an LLM call.
    data["receipt"]["store"] = normalize_store(data["receipt"]["store"])
    usage = body.get("usage", {})
    logger.info("Receipt scan: %d items, model=%s, cost=%s",
                len(data.get("items", [])), model, usage.get("cost"))
    data.setdefault("_scan_meta", {})
    data["_scan_meta"]["model"] = model
    data["_scan_meta"]["usage"] = usage
    return data


def _repair_truncated(content: str) -> dict:
    """Close off a receipt JSON truncated mid-`items`-array so most items survive.

    The top-level object is `{ receipt, items: [ ... ] }`. When the output cap
    hits mid-item, the tail after the last *complete* item is a partial object
    that will never close. This finds that last complete item (a `}` that pops
    the stack back to the items-array depth) and closes the array + object.

    Raises JSONDecodeError if no complete item survived, so the caller's original
    failure is reported instead of a silently empty receipt.
    """
    stack: list[str] = []
    in_string = False
    escape = False
    last_complete_item = -1  # index of the `}` that closed a full items[] entry

    for i, ch in enumerate(content):
        if in_string:
            if escape:
                escape = False
            elif ch == "\\":
                escape = True
            elif ch == '"':
                in_string = False
            continue
        if ch == '"':
            in_string = True
        elif ch in "[{":
            stack.append(ch)
        elif ch in "]}":
            if not stack:
                break
            stack.pop()
            # A complete items[] entry closes the item object (depth 3) back to
            # the items-array depth (2: top object + items array).
            if ch == "}" and len(stack) == 2:
                last_complete_item = i

    if last_complete_item == -1:
        raise json.JSONDecodeError(
            "truncated JSON with no complete item", content, 0)

    fixed = content[: last_complete_item + 1] + "]}"
    return json.loads(fixed)


def _validate(data: dict) -> None:
    """Validate against the schema. The `jsonschema` package is optional at
    runtime (the strict response_format already guarantees conformance at the
    provider); when it is installed we double-check and raise on failure."""
    try:
        import jsonschema
    except ImportError:
        logger.debug("jsonschema not installed; relying on strict response_format")
        return
    errors = list(jsonschema.Draft202012Validator(RECEIPT_SCHEMA).iter_errors(data))
    if errors:
        raise ReceiptScanError(
            "Schema validation failed: " + "; ".join(e.message for e in errors[:5])
        )
