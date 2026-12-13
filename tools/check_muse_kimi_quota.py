"""Inspect a sanitized Muse MSP result or Kimi managed quota offline, never live."""
import json
import re
import sys
from datetime import datetime
from decimal import Decimal, InvalidOperation


MAX_BYTES = 16 * 1024
SOURCES = ("muse", "muse-import", "kimi")
KIMI_METERS = ("limit5h", "limit7d", "monthTotal", "monthCode")
ISO_RESET = re.compile(
    r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,6})?"
    r"(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))"
)


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError
        result[key] = value
    return result


def reject_constant(_):
    raise ValueError


def integer(value, minimum=0, maximum=2**63 - 1):
    if type(value) is not int or not minimum <= value <= maximum:
        raise ValueError
    return value


def epoch_ms(value):
    # Modern timestamps only: reject seconds mistaken for milliseconds.
    return integer(value, 946684800000, 253402300799999)


def percentages(used, *, component=False):
    row = {"usedPct": str(used)}
    if not component and used <= 100:
        row["remainingPctComputed"] = str(100 - used)
    return row


def muse(result):
    if result == {}:
        return {"status": "unavailable"}
    usage = result.get("usage")
    if result.keys() != {"usage"} or not isinstance(usage, dict) or not isinstance(usage.get("tier"), str):
        raise ValueError
    observed = epoch_ms(usage.get("observedAtMs"))
    meters = {}
    for key in ("window", "weekly"):
        entry = usage.get(key)
        if not isinstance(entry, dict):
            raise ValueError
        row = percentages(integer(entry.get("usedPercent")))
        row["resetsAtMs"] = epoch_ms(entry.get("resetsAtMs"))
        if key == "window":
            row["durationMins"] = integer(entry.get("windowDurationMins"), minimum=1)
        meters[key] = row if row["resetsAtMs"] > observed else {"status": "reset_elapsed"}
    status = "snapshot" if any("usedPct" in meter for meter in meters.values()) else "unavailable"
    return {"status": status, "observedAtMs": observed, "meters": meters}


def muse_import(result):
    # Project only the typed MSP fields. Never include a real tier or extension data.
    muse(result)
    if not result:
        return {}
    usage = result["usage"]
    window, weekly = usage["window"], usage["weekly"]
    if (usage.keys() != {"window", "weekly", "observedAtMs", "tier"} or
            window.keys() != {"usedPercent", "resetsAtMs", "windowDurationMins"} or
            weekly.keys() != {"usedPercent", "resetsAtMs"} or
            window["windowDurationMins"] > (2**63 - 1) // 600_000_000):
        raise ValueError
    return {"usage": {"tier": "redacted", "observedAtMs": usage["observedAtMs"],
                      "window": window, "weekly": weekly}}


def kimi(result):
    if result.get("kind") == "error":
        return {"status": "source_error"}
    quota = result.get("quota")
    if result.get("kind") != "ok" or not isinstance(quota, dict):
        raise ValueError
    usages = quota.get("usages")
    if not isinstance(usages, dict) or usages.keys() - set(KIMI_METERS):
        raise ValueError
    meters = {}
    for key, entry in usages.items():
        if not isinstance(entry, dict):
            raise ValueError
        ratio = entry.get("usedRatio")
        if type(ratio) not in (int, Decimal) or not 0 <= ratio <= 1:
            raise ValueError
        value = Decimal(ratio)
        if value.as_tuple().exponent < -18:
            raise ValueError
        percent = (value * 100).normalize() if value else Decimal(0)
        row = percentages(int(percent) if percent == int(percent) else percent, component=key == "monthCode")
        if "resetAt" in entry:
            stamp = entry["resetAt"]
            if not isinstance(stamp, str) or not ISO_RESET.fullmatch(stamp) or stamp.endswith("-00:00"):
                raise ValueError
            datetime.fromisoformat(stamp.replace("Z", "+00:00"))
            row["resetAt"] = stamp
        meters[key] = row
    if not meters:
        return {"status": "unavailable"}
    return {"status": "snapshot", "meters": meters}


def inspect_snapshot(source, raw):
    if len(raw) > MAX_BYTES or source not in SOURCES:
        raise ValueError
    body = json.loads(raw.decode("utf-8"), object_pairs_hook=unique_object,
                      parse_float=Decimal, parse_constant=reject_constant)
    if not isinstance(body, dict):
        raise ValueError
    if source == "muse-import":
        return muse_import(body)
    return muse(body) if source == "muse" else kimi(body)


def run(source, stdin, stdout):
    try:
        result = inspect_snapshot(source, stdin.read(MAX_BYTES + 1))
    except (ValueError, InvalidOperation, RecursionError, OSError):
        result = {"status": "invalid"}
    print(json.dumps(result, sort_keys=True), file=stdout)
    if source == "muse-import":
        return 2 if "status" in result else (0 if result else 1)
    return {"snapshot": 0, "invalid": 2}.get(result["status"], 1)


if __name__ == "__main__":
    if len(sys.argv) != 2 or sys.argv[1] not in SOURCES or sys.stdin.isatty():
        print("Pipe one sanitized JSON result to check_muse_kimi_quota.py muse|muse-import|kimi", file=sys.stderr)
        sys.exit(2)
    sys.exit(run(sys.argv[1], sys.stdin.buffer, sys.stdout))
