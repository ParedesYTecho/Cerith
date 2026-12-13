"""Offline Cline credit preview. Only synthetic, owner-matched JSON on stdin."""

import json
import re
import sys
from decimal import Decimal, InvalidOperation

MAX_BYTES = 8192


def unique(pairs):
    obj = dict(pairs)
    if len(obj) != len(pairs):
        raise ValueError("duplicate_field")
    return obj


def preview(raw: bytes) -> dict[str, str]:
    if len(raw) > MAX_BYTES:
        raise ValueError("oversize")
    try:
        sample = json.loads(raw.decode("utf-8"), object_pairs_hook=unique,
                            parse_int=Decimal, parse_float=Decimal, parse_constant=Decimal)
    except (ValueError, RecursionError, InvalidOperation):
        raise ValueError("invalid_json") from None
    if not isinstance(sample, dict) or sample.keys() != {"scope", "expected", "response"}:
        raise ValueError("invalid_wrapper")

    scope, expected, response = sample["scope"], sample["expected"], sample["response"]
    if scope not in ("user", "organization") or not isinstance(expected, str) or not re.fullmatch(
            r"sample-[a-zA-Z0-9]{1,24}", expected):
        raise ValueError("invalid_target")
    if not isinstance(response, dict) or response.keys() != {"success", "data"} or response["success"] is not True:
        raise ValueError("invalid_response")

    data = response["data"]
    owner = "userId" if scope == "user" else "organizationId"
    if not isinstance(data, dict) or data.keys() != {owner, "balance"} or data[owner] != expected:
        raise ValueError("target_mismatch")
    value = data["balance"]
    # Bound fixed-point rendering, including small inputs with very large exponents.
    if not isinstance(value, Decimal) or not value.is_finite():
        raise ValueError("invalid_balance")
    if not -28 <= value.as_tuple().exponent <= 28 or value.adjusted() > 28:
        raise ValueError("invalid_balance")
    return {"source": "cline", "scope": scope, "kind": "balance", "unit": "credits", "amount": format(value, "f")}


if __name__ == "__main__":
    try:
        print(json.dumps(preview(sys.stdin.buffer.read(MAX_BYTES + 1))))
    except (ValueError, OSError):
        print("invalid_projection", file=sys.stderr)
        sys.exit(2)
