"""Read only SDKUsageReport.rate_limits from stdin. Emit one sanitized manual import payload."""

import json
import re
import sys
from datetime import datetime, timezone
from decimal import Decimal, InvalidOperation


MAX_BYTES = 256 * 1024
MODELS = ("Opus", "Sonnet", "Fable", "Haiku")
RESET = re.compile(
    r"([0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9])"
    r"(\.[0-9]{1,7})?(Z|[+-](?:[01][0-9]|2[0-3]):[0-5][0-9])"
)


def unique_object(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError
    return result


def reject_constant(_):
    raise ValueError


def reset_utc(value):
    match = RESET.fullmatch(value) if isinstance(value, str) else None
    if not match or match[3] == "-00:00":
        raise ValueError
    # Convert the whole seconds separately so the seventh fractional digit is not lost.
    utc = datetime.fromisoformat(match[1] + match[3]).astimezone(timezone.utc)
    return utc.replace(tzinfo=None).isoformat() + (match[2] or "") + "Z"


def scope_label(entry):
    if entry is None:
        return None
    if not isinstance(entry, dict) or set(entry) != {"display_name"}:
        raise ValueError
    label = entry["display_name"]
    if not isinstance(label, str) or not label.strip():
        raise ValueError
    return label


def project(data):
    if len(data) > MAX_BYTES:
        raise ValueError
    source = json.loads(data.decode("utf-8"), object_pairs_hook=unique_object,
                        parse_float=Decimal, parse_constant=reject_constant)
    if source is None:
        return {"limits": None}
    if not isinstance(source, dict) or "limits" not in source:
        raise ValueError
    rows = source["limits"]
    if rows is None:
        return {"limits": None}
    if not isinstance(rows, list):
        raise ValueError

    output = []
    observed = set()
    for row in rows:
        if not isinstance(row, dict) or not isinstance(row.get("kind"), str):
            raise ValueError
        kind = row["kind"]
        scope = row.get("scope")
        model = None
        if kind == "weekly_scoped":
            if not isinstance(scope, dict) or set(scope) - {"model", "surface"}:
                raise ValueError
            model = scope_label(scope.get("model"))
            if scope_label(scope.get("surface")) is not None:
                continue
            if model is None:
                raise ValueError
            if model not in MODELS:
                continue
        elif kind == "weekly_all":
            if scope is not None:
                raise ValueError
        else:
            continue

        # No unambiguous series exists if two original rows would map to the same ID.
        if model in observed or "resets_at" not in row:
            raise ValueError
        observed.add(model)
        if row["resets_at"] is None:
            continue
        used = row.get("percent")
        if type(used) not in (int, Decimal) or not 0 <= used <= 100:
            raise ValueError
        if isinstance(used, Decimal):
            # Match the native projection: reject excessive precision, never round to 0 or 100.
            if used.quantize(Decimal("1e-12")) != used:
                raise ValueError
            number = float(used)
            if Decimal(str(number)) != used:
                raise ValueError
            used = number
        item = {"kind": kind, "percent": used, "resets_at": reset_utc(row["resets_at"])}
        if model is not None:
            item["model"] = model
        output.append(item)
    return {"limits": output}


if __name__ == "__main__":
    try:
        if len(sys.argv) != 1 or sys.stdin.isatty():
            raise ValueError
        payload = project(sys.stdin.buffer.read(MAX_BYTES + 1))
    except (ValueError, RecursionError, InvalidOperation, OverflowError, OSError):
        print("Invalid Claude usage report input.", file=sys.stderr)
        sys.exit(2)
    print(json.dumps(payload, separators=(",", ":"), allow_nan=False))
