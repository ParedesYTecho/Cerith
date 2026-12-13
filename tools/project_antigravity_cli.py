"""Project one existing agy usage --json response from stdin. No profile, CLI or network access."""

import datetime
from decimal import Decimal, InvalidOperation
import json
import re
import sys


MAX_BYTES = 256 * 1024
WINDOWS = {
    "gemini-5h": "5h", "gemini-weekly": "weekly",
    "3p-5h": "5h", "3p-weekly": "weekly", "gemini-argon-wtu-weekly": "weekly",
}


def reject(_):
    raise ValueError


def distinct(fields):
    result = dict(fields)
    if len(result) != len(fields):
        raise ValueError
    return result


def entries(parent, field):
    rows = parent[field]
    if not isinstance(rows, list) or not 1 <= len(rows) <= len(WINDOWS):
        raise ValueError
    return rows


def bucket(row, seen):
    key = row["id"]
    if key in seen or key not in WINDOWS or row["window"] != WINDOWS[key]:
        raise ValueError
    seen.add(key)
    result = {"id": key, "window": WINDOWS[key]}
    if "disabled" in row:
        if type(row["disabled"]) is not bool:
            raise ValueError
        result["disabled"] = row["disabled"]
    if "remaining_fraction" in row:
        fraction = row["remaining_fraction"]
        if type(fraction) is not Decimal or not 0 <= fraction <= 1:
            raise ValueError
        number = float(fraction)
        if Decimal(str(number)) != fraction or Decimal(str(number)).as_tuple().exponent < -28:
            raise ValueError
        result["remaining_fraction"] = number
    if "reset_time" in row:
        stamp = row["reset_time"]
        if not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9]"
                            r"(?:\.[0-9]{1,9})?(?:Z|[+-](?:(?:0[0-9]|1[0-3]):[0-5][0-9]|14:00))", stamp):
            raise ValueError
        datetime.datetime.fromisoformat(stamp.replace("Z", "+00:00")).astimezone(datetime.timezone.utc)
        result["reset_time"] = stamp
    return result


def project(data, version):
    if len(data) > MAX_BYTES or not re.fullmatch(r"(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2}", version):
        raise ValueError
    if tuple(map(int, version.split("."))) < (1, 5, 22):
        raise ValueError
    doc = json.loads(data.decode("utf-8-sig"), object_pairs_hook=distinct,
                     parse_float=Decimal, parse_int=Decimal, parse_constant=reject)
    if doc["status"] != "SUCCESS" or doc["command"]["name"] != "usage":
        raise ValueError
    seen = set()
    groups = [{"buckets": [bucket(row, seen) for row in entries(group, "buckets")]}
              for group in entries(doc["command"]["data"], "groups")]
    return {"version": version, "status": "SUCCESS", "command": {"name": "usage", "data": {"groups": groups}}}


if __name__ == "__main__":
    try:
        if len(sys.argv) != 3 or sys.argv[1] != "--version":
            raise ValueError
        payload = project(sys.stdin.buffer.read(MAX_BYTES + 1), sys.argv[2])
    except (ValueError, KeyError, TypeError, RecursionError, OverflowError, InvalidOperation):
        print("invalid_or_unsupported_antigravity_capture", file=sys.stderr)
        sys.exit(2)
    print(json.dumps(payload, allow_nan=False, separators=(",", ":")))
