"""Reduce one sanitized DeepSeek API observation on stdin to a currency-total payload."""
import json
import sys

from tools.preview_api_balances import MAX_BYTES, preview


def project(raw):
    balances = preview("deepseek", raw)["balances"]
    rows = []
    for currency, fields in balances.items():
        total = fields["total_balance"]
        # The native decimal projection accepts at most 28 written digits without rounding.
        if len(total.removeprefix("-").replace(".", "")) > 28:
            raise ValueError
        rows.append({"currency": currency, "total_balance": total})
    return {"balance_infos": rows}


if __name__ == "__main__":
    try:
        if len(sys.argv) != 1 or sys.stdin.isatty():
            raise ValueError
        result = project(sys.stdin.buffer.read(MAX_BYTES + 1))
        print(json.dumps(result, separators=(",", ":")))
    except (ValueError, OSError):
        print("Invalid sanitized DeepSeek balance.", file=sys.stderr)
        sys.exit(2)
