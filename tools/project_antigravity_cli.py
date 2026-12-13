"""Project one agy usage or statusLine capture from stdin. No profile, CLI or network access."""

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
    return {"id": key, "window": WINDOWS[key], **fields(row)}


def fields(row):
    result = {}
    if "disabled" in row:
        if type(row["disabled"]) is not bool:
            raise ValueError
        result["disabled"] = row["disabled"]
    if "remaining_fraction" in row:
        fraction = row["remaining_fraction"]
        if type(fraction) is not Decimal or not 0 <= fraction <= 1:
            raise ValueError
        # The native percentage and its complement must both stay inside (0, 100)
        # for partial buckets. Keep true endpoints, including scaled zero and one.
        if 0 < fraction < Decimal("1e-15") or Decimal("0.999999999999999") < fraction < 1:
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


def check_version(version, minimum):
    if not re.fullmatch(r"(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2}", version):
        raise ValueError
    if tuple(map(int, version.split("."))) < minimum:
        raise ValueError


def statusline(doc):
    if (doc["product"] != "antigravity" or doc["agent_state"] not in ("idle", "working", "tool_use", "reviewing")
            or not isinstance(doc["quota"], dict)):
        raise ValueError
    check_version(doc["version"], (1, 5, 29))
    quota = {}
    for key, row in doc["quota"].items():
        if (key not in ("gemini-5h", "gemini-weekly", "3p-5h", "3p-weekly") or not isinstance(row, dict)
                or "window" in row or "id" in row):
            raise ValueError
        values = fields(row)
        if "remaining_amount" in row:
            count = row["remaining_amount"]
            if ("remaining_fraction" in row or type(count) is not Decimal or
                    not 0 <= count <= 2**63 - 1 or count != count.to_integral_value()):
                raise ValueError
            values["remaining_amount"] = int(count)
        quota[key] = values
    return {"product": "antigravity", "version": doc["version"], "quota": quota}


def project(data, version):
    if len(data) > MAX_BYTES:
        raise ValueError
    doc = json.loads(data.decode("utf-8-sig"), object_pairs_hook=distinct,
                     parse_float=Decimal, parse_int=Decimal, parse_constant=reject)
    if version is None:
        return statusline(doc)
    check_version(version, (1, 5, 22))
    if doc["status"] != "SUCCESS" or doc["command"]["name"] != "usage":
        raise ValueError
    seen = set()
    groups = [{"buckets": [bucket(row, seen) for row in entries(group, "buckets")]}
              for group in entries(doc["command"]["data"], "groups")]
    return {"version": version, "status": "SUCCESS", "command": {"name": "usage", "data": {"groups": groups}}}


if __name__ == "__main__":
    try:
        if sys.argv[1:] == ["--statusline"]:
            version = None
        elif len(sys.argv) == 3 and sys.argv[1] == "--version":
            version = sys.argv[2]
        else:
            raise ValueError
        payload = project(sys.stdin.buffer.read(MAX_BYTES + 1), version)
    except (ValueError, KeyError, TypeError, RecursionError, OverflowError, InvalidOperation):
        print("invalid_or_unsupported_antigravity_capture", file=sys.stderr)
        sys.exit(2)
    print(json.dumps(payload, allow_nan=False, separators=(",", ":")))
