"""Project one explicitly supplied Claude Code status line into a Cerith v1 payload."""

import json
import sys
from decimal import Decimal, InvalidOperation


MAX_BYTES = 256 * 1024


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError
        result[key] = value
    return result


def reject_constant(_):
    raise ValueError


def project(data):
    if len(data) > MAX_BYTES:
        raise ValueError
    source = json.loads(data.decode("utf-8"), object_pairs_hook=unique_object,
                        parse_float=Decimal, parse_constant=reject_constant)
    if not isinstance(source, dict):
        raise ValueError
    limits = source.get("rate_limits", {})
    if not isinstance(limits, dict):
        raise ValueError

    # Never relay the envelope, model, session, location, spend or context window.
    result = {}
    for name in ("five_hour", "seven_day"):
        if name not in limits:
            continue
        row = limits[name]
        if not isinstance(row, dict):
            raise ValueError
        used = row.get("used_percentage")
        reset = row.get("resets_at")
        if type(used) not in (int, Decimal) or not 0 <= used <= 100:
            raise ValueError
        if type(reset) is not int or not 0 <= reset <= 253402300799:
            raise ValueError
        if isinstance(used, Decimal):
            # Match both native Claude imports: reject excess precision before complementing.
            if used.quantize(Decimal("1e-12")) != used:
                raise ValueError
            number = float(used)
            if Decimal(str(number)) != used:
                raise ValueError
            used = number
        result[name] = {"used_percentage": used, "resets_at": reset}
    return {"rate_limits": result}


if __name__ == "__main__":
    try:
        if len(sys.argv) != 1 or sys.stdin.isatty():
            raise ValueError
        payload = project(sys.stdin.buffer.read(MAX_BYTES + 1))
    except (ValueError, RecursionError, InvalidOperation, OSError):
        print("Invalid Claude status line input.", file=sys.stderr)
        sys.exit(2)
    print(json.dumps(payload, separators=(",", ":"), allow_nan=False))
