"""Offline preview of ONE projected Claude quota sample; never an account reader."""

import json
import sys
from datetime import datetime, timezone
from decimal import Decimal

MAX_BYTES = 65536
SHARED = ("five_hour", "seven_day")
NAMED = SHARED + ("seven_day_opus", "seven_day_sonnet")
FAMILIES = ("Fable", "Opus", "Sonnet", "Haiku")


def reject_nonfinite(_):
    raise ValueError("nonfinite JSON number")


def unique_fields(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("duplicate field")
    return result


def reset_utc(value, epoch):
    if value is None:
        return None
    if epoch and type(value) is int and 0 <= value <= 253402300799:
        instant = datetime.fromtimestamp(value, timezone.utc)
    elif not epoch and isinstance(value, str):
        instant = datetime.fromisoformat(value)
        if instant.tzinfo is None:
            raise ValueError("offset required")
    else:
        raise ValueError("wrong reset unit")
    return instant.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


def window(name, used, reset, *, epoch=False, fraction=False):
    remaining = None
    if used is not None:
        maximum = 1 if fraction else 100
        if type(used) not in (int, Decimal) or not 0 <= used <= maximum:
            raise ValueError("wrong utilization unit")
        remaining = float((maximum - used) * (100 if fraction else 1))
    return {"window": name, "remaining_percent": remaining, "reset_utc": reset_utc(reset, epoch)}


def report_row(row):
    kind = row["kind"]
    if kind not in ("session", "weekly_all", "weekly_scoped"):
        raise ValueError("unknown meter")
    if row["percent"] is None:
        raise ValueError("missing report percentage")
    result = window(kind, row["percent"], row.get("resets_at"))
    scope = row.get("scope")
    if kind == "weekly_scoped":
        if not isinstance(scope, dict):
            raise ValueError("missing scope")
        if set(scope) - {"model", "surface"}:
            raise ValueError("unknown scope")
        for key, entry in scope.items():
            if entry is None:
                continue
            name = entry.get("display_name") if isinstance(entry, dict) else None
            if not isinstance(name, str) or not name.strip():
                raise ValueError("invalid scope")
            result[key] = name if key == "model" and name in FAMILIES else "redacted"
        if "model" not in result and "surface" not in result:
            raise ValueError("unknown scope")
    elif scope is not None:
        raise ValueError("unexpected scope")
    if type(row.get("is_active")) is bool:
        result["is_active"] = row["is_active"]
    if row.get("severity") in ("normal", "warning", "critical"):
        result["severity"] = row["severity"]
    return result


def spend(extra):
    if extra is None or extra.get("currency") not in ("USD", "EUR", "GBP"):
        return None
    used, cap = extra.get("used_credits"), extra.get("monthly_limit")
    if type(extra.get("is_enabled")) is not bool or any(
        v is not None and (type(v) is not int or v < 0) for v in (used, cap)
    ):
        raise ValueError("invalid spend")
    return {"currency": extra["currency"], "used_minor": used, "cap_minor": cap, "enabled": extra["is_enabled"]}


def preview(source, data):
    if len(data) > MAX_BYTES:
        raise ValueError("oversized sample")
    sample = json.loads(data, object_pairs_hook=unique_fields, parse_float=Decimal, parse_constant=reject_nonfinite)
    result = {"source": source, "windows": None}
    if sample is None:
        return result
    if not isinstance(sample, dict):
        raise ValueError("expected object")
    if source == "report":
        rows = sample["limits"]
        if rows is not None:
            if not isinstance(rows, list):
                raise ValueError("invalid rows")
            result["windows"] = [report_row(row) for row in rows]
        result["spend"] = spend(sample.get("extra_usage"))
    elif source == "event":
        for key, target in (("status", "status"), ("overageStatus", "overage_status")):
            if sample.get(key) in ("allowed", "allowed_warning", "rejected"):
                result[target] = sample[key]
        name = sample.get("rateLimitType")
        if name in NAMED:
            result["windows"] = [window(name, sample.get("utilization"), sample.get("resetsAt"),
                                        epoch=True, fraction=True)]
    elif source in ("statusline", "control"):
        statusline = source == "statusline"
        if not statusline:
            if type(sample["rate_limits_available"]) is not bool:
                raise ValueError("invalid availability flag")
            result["rate_limits_available"] = sample["rate_limits_available"]
            if not sample["rate_limits_available"] or sample["rate_limits"] is None:
                return result
            sample = sample["rate_limits"]
            if not isinstance(sample, dict):
                raise ValueError("invalid control reply")
            # model_scoped can be filtered or absent. Use the report's typed percent instead.
            if "model_scoped" in sample:
                if not isinstance(sample["model_scoped"], list):
                    raise ValueError("invalid scoped rows")
                result["scoped_rows_omitted"] = len(sample["model_scoped"])
        names = SHARED if statusline else NAMED + ("seven_day_oauth_apps",)
        field = "used_percentage" if statusline else "utilization"
        result["windows"] = [
            window(name, sample[name][field], sample[name].get("resets_at"), epoch=statusline)
            for name in names if sample.get(name) is not None
        ] or None
    else:
        raise ValueError("unknown source")
    return result


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in ("report", "control", "event", "statusline") or sys.stdin.isatty():
        sys.exit("Pipe one projected JSON sample; choose report, control, event or statusline.")
    try:
        print(json.dumps(preview(sys.argv[1], sys.stdin.buffer.read(MAX_BYTES + 1)), allow_nan=False))
    except (ValueError, KeyError, TypeError, ArithmeticError, AttributeError, OSError, RecursionError):
        sys.exit("Invalid or unsupported Claude quota sample.")
