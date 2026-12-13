"""Read one projected balance response on stdin. No live access or credential handling."""

import json
import re
import sys
from datetime import datetime
from decimal import Decimal

MAX_BYTES = 65536
INTERVALS = (None, "daily", "weekly", "monthly")
SCOPES = ("workspace_default_member", "workspace_default_key", "member",
          "api_key", "workspace", "key_limit")


def require(ok):
    if not ok:
        raise ValueError("invalid projection")


def unique(pairs):
    obj = dict(pairs)
    require(len(obj) == len(pairs))
    return obj


def fields(obj, required, optional=()):
    require(type(obj) is dict and set(required) <= obj.keys() <= set(required).union(optional))


def amount(value, *, signed=False):
    require(type(value) in (int, Decimal))
    number = Decimal(value)
    require(number.is_finite() and (signed or number >= 0))
    require(len(number.as_tuple().digits) <= 38 and -24 <= number.as_tuple().exponent <= 24)
    return format(number, "f")


def deepseek(obj):
    fields(obj, ("balance_infos", "is_available"))
    require(type(obj["is_available"]) is bool)
    rows = obj["balance_infos"]
    require(type(rows) is list and 1 <= len(rows) <= 2)
    balances = {}
    names = ("total_balance", "granted_balance", "topped_up_balance")
    for row in rows:
        fields(row, ("currency", *names))
        currency = row["currency"]
        require(currency in ("CNY", "USD") and currency not in balances)
        for field in names:
            value = row[field]
            require(type(value) is str and re.fullmatch(r"-?[0-9]{1,24}(?:\.[0-9]{1,24})?", value))
        balances[currency] = {field: row[field] for field in names}
    return {"api_funds_sufficient": obj["is_available"], "balances": balances}


def effective_budget(obj):
    if obj is None:
        return None
    amounts = ("limit_usd", "spend_usd", "remaining_usd")
    fields(obj, ("scope", "include_byok", "reset_interval", "resets_at", *amounts))
    require(obj["scope"] in SCOPES and type(obj["include_byok"]) is bool)
    cadence, reset = obj["reset_interval"], obj["resets_at"]
    require(cadence in INTERVALS and (cadence is None) == (reset is None))
    if reset is not None:
        require(type(reset) is str and re.fullmatch(
            r"[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]"
            r"(?:\.[0-9]{1,6})?(?:Z|\+00:00)", reset))
        datetime.fromisoformat(reset.replace("Z", "+00:00"))
    return {**obj, **{k: amount(obj[k], signed=k == "remaining_usd") for k in amounts}}


def openrouter_key(data):
    fields(data, ("limit", "limit_remaining", "limit_reset", "include_byok_in_limit", "usage"),
           ("effective_budget", "free_model_daily_requests"))
    limit, left, reset = data["limit"], data["limit_remaining"], data["limit_reset"]
    require((limit is None) == (left is None) and reset in INTERVALS)
    require(type(data["include_byok_in_limit"]) is bool)
    result = {"key_credits": {
        "cap": "unlimited" if limit is None else "bounded",
        "limit": None if limit is None else amount(limit),
        "limit_remaining": None if left is None else amount(left, signed=True),
        "limit_reset": reset,
        "include_byok_in_limit": data["include_byok_in_limit"],
        "usage_all_time": amount(data["usage"]),
    }}
    if "effective_budget" in data:
        result["effective_budget"] = effective_budget(data["effective_budget"])
    if "free_model_daily_requests" in data:
        counts = data["free_model_daily_requests"]
        fields(counts, ("used", "limit", "remaining"))
        require(all(type(n) is int and 0 <= n < 2**63 for n in counts.values()))
        result["free_model_daily_requests"] = counts
    return result


def preview(route, raw):
    require(len(raw) <= MAX_BYTES)
    try:
        obj = json.loads(raw.decode("utf-8"), object_pairs_hook=unique, parse_float=Decimal,
                         parse_constant=lambda _: require(False))
    except (RecursionError, ArithmeticError):
        raise ValueError("invalid JSON") from None
    if route == "deepseek":
        result = deepseek(obj)
    else:
        fields(obj, ("data",))
        if route == "openrouter-credits":
            fields(obj["data"], ("total_credits", "total_usage"))
            result = {"account_credits": {k: amount(v) for k, v in obj["data"].items()}}
        else:
            require(route == "openrouter-key")
            result = openrouter_key(obj["data"])
    return {"projection": route, "offline": True, **result}


if __name__ == "__main__":
    try:
        require(len(sys.argv) == 2 and sys.argv[1] in ("deepseek", "openrouter-key", "openrouter-credits"))
        require(not sys.stdin.isatty())
        print(json.dumps(preview(sys.argv[1], sys.stdin.buffer.read(MAX_BYTES + 1)), sort_keys=True))
    except (ValueError, OSError):
        print("Invalid or unsupported sanitized projection.", file=sys.stderr)
        sys.exit(2)
