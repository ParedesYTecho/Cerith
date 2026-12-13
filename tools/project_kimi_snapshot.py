"""Reduce one sanitized Kimi managed result to an import payload, never an envelope or file."""
import json
import sys
from decimal import Decimal

from tools.check_muse_kimi_quota import MAX_BYTES, kimi, reject_constant, unique_object


def project(raw):
    if len(raw) > MAX_BYTES:
        raise ValueError
    body = json.loads(raw.decode("utf-8"), object_pairs_hook=unique_object, parse_float=Decimal,
                      parse_constant=reject_constant)
    if not isinstance(body, dict):
        raise ValueError
    # Reuse the pinned meter allowlist and unit checks, not the checker's computed complements.
    report = kimi(body)
    if report["status"] != "snapshot":
        return None
    quota = body["quota"]
    if body.keys() != {"kind", "quota"} or quota.keys() - {"usages", "extraUsage"}:
        raise ValueError
    # Never serialize the incoming object. Even a supplied wallet is outside this projection.
    rows = []
    for key in report["meters"]:
        entry = quota["usages"][key]
        if entry.keys() - {"usedRatio", "resetAt"}:
            raise ValueError
        # Plain JSON number, no round trip through binary64 or expansion of 0e+large.
        ratio = Decimal(entry["usedRatio"]) or Decimal(0)
        fields = ['"usedRatio":' + format(ratio, "f")]
        if "resetAt" in entry:
            stamp = entry["resetAt"]
            if int(stamp[11:13]) > 23:
                raise ValueError
            fields.append('"resetAt":' + json.dumps(stamp))
        rows.append(json.dumps(key) + ":{" + ",".join(fields) + "}")
    return '{"kind":"ok","quota":{"usages":{' + ",".join(rows) + "}}}"


if __name__ == "__main__":
    try:
        if len(sys.argv) != 1 or sys.stdin.isatty():
            raise ValueError
        payload = project(sys.stdin.buffer.read(MAX_BYTES + 1))
        if payload is None:
            sys.exit(1)
        print(payload)
    except (ValueError, ArithmeticError, RecursionError, OSError):
        print("Invalid sanitized Kimi snapshot.", file=sys.stderr)
        sys.exit(2)
