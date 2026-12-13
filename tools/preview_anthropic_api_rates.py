"""Preview projected direct Anthropic API rate headers, not Claude plan limits."""

import json
import re
import sys
from datetime import datetime

MAX_BYTES = 8192
METERS = {
    "anthropic-ratelimit-requests": "requests",
    "anthropic-ratelimit-tokens": "tokens",
    "anthropic-ratelimit-input-tokens": "input-tokens",
    "anthropic-ratelimit-output-tokens": "output-tokens",
    "anthropic-priority-input-tokens": "priority-input-tokens",
    "anthropic-priority-output-tokens": "priority-output-tokens",
}


def header_map(pairs):
    result = {}
    for key, value in pairs:
        if not key.isascii():
            raise ValueError("invalid header name")
        key = key.lower()
        if key in result or not isinstance(value, str):
            raise ValueError("ambiguous rate header")
        result[key] = value
    return result


def count(value):
    if not re.fullmatch(r"[0-9]{1,18}", value):
        raise ValueError("invalid count")
    return int(value)


def preview(data):
    if len(data) > MAX_BYTES:
        raise ValueError("oversized sample")
    headers = json.loads(data, object_pairs_hook=header_map)
    if not isinstance(headers, dict):
        raise ValueError("expected projected headers")

    rates = {}
    result = {"rates": rates}
    if "retry-after" in headers:
        result["retry_after_seconds"] = count(headers.pop("retry-after"))
    for prefix, meter in METERS.items():
        row = {}
        for field in ("limit", "remaining"):
            key = f"{prefix}-{field}"
            if key in headers:
                row[field] = count(headers.pop(key))
        if "remaining" in row:
            # Only request counts are exact. Token figures can round above their limit.
            row["remaining_resolution"] = 1 if meter == "requests" else 1000
            if meter == "requests" and "limit" in row and row["remaining"] > row["limit"]:
                raise ValueError("inconsistent request count")
        key = f"{prefix}-reset"
        if key in headers:
            instant = headers.pop(key)
            if not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-9]{2}:[0-9]{2}"
                                r"(?:\.[0-9]{1,9})?(?:Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])", instant):
                raise ValueError("expected RFC 3339 reset")
            try:
                datetime.fromisoformat(instant)
            except ValueError:
                raise ValueError("invalid reset date") from None
            row["replenishes_at"] = instant
        if row:
            rates[meter] = row
    if headers:
        raise ValueError("unapproved header")
    return result


if __name__ == "__main__":
    if len(sys.argv) != 1 or sys.stdin.isatty():
        sys.exit("Pipe one JSON object with projected rate headers.")
    try:
        print(json.dumps(preview(sys.stdin.buffer.read(MAX_BYTES + 1))))
    except (ValueError, RecursionError, OSError):
        sys.exit("Invalid or unsupported rate projection.")
