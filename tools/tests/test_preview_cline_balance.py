import json
from pathlib import Path
import subprocess
import sys
import unittest

from tools.preview_cline_balance import preview


def envelope(data, scope="user"):
    return ('{"scope":"' + scope + '","expected":"sample-A",'
            '"response":{"success":true,"data":{' + data + '}}}').encode()


class ClinePreviewTests(unittest.TestCase):
    def test_exact_credit_balance_not_personal_quota(self):
        for scope, key, amount in (("user", "userId", "0"), ("user", "userId", "-1.25"),
                                   ("organization", "organizationId", "7.125000000000000001")):
            with self.subTest(scope=scope):
                record = envelope(f'"{key}":"sample-A","balance":{amount}', scope)
                self.assertEqual(preview(record), {
                    "source": "cline", "scope": scope, "kind": "balance",
                    "unit": "credits", "amount": amount,
                })

    def test_never_select_a_scope_or_account_from_the_reply(self):
        for data in ('"userId":"sample-B"', '"organizationId":"sample-A"',
                     '"userId":"sample-A","organizationId":"sample-A"',
                     '"userId":"account-canary"', '"unknown":"sample-A"'):
            with self.subTest(data=data), self.assertRaises(ValueError):
                preview(envelope(data + ',"balance":3'))

    def test_missing_ambiguous_malformed_and_non_numeric_are_not_zero(self):
        good = envelope('"userId":"sample-A","balance":12')
        for raw in (envelope('"userId":"sample-A"'), b"[]", good + b" " * 8192,
                    good.replace(b"sample-A", b"live-canary"),
                    good.replace(b"true", b"true,\"error\":\"sensitive-canary\""),
                    good.replace(b"true", b"false"), good.replace(b"true", b"1"),
                    good.replace(b"12", b'null'), good.replace(b"12", b'"12"'),
                    good.replace(b"12", b"NaN"), good.replace(b"12", b"true"),
                    good.replace(b"12", b"1e50000"), good.replace(b"12", b"1e-50000"),
                    good.replace(b"12", b'12,"bala\\u006ece":0'),
                    good.replace(b'"user"', b'"ClinePass"'),
                    good.replace(b'"user"', b'[]'), good.replace(b'"user"', b'{}'),
                    b"[" * 1500 + b"]" * 1500, b"\xff"):
            with self.subTest(raw=raw[:80]), self.assertRaises(ValueError):
                preview(raw)

    def test_cli_writes_only_safe_fields_or_fixed_failure(self):
        command = [sys.executable, "-IB", str(Path(__file__).parents[1] / "preview_cline_balance.py")]
        for data, valid in (('"userId":"sample-A","balance":0.5', True),
                            ('"userId":"sample-A","balance":0.5,"key":"sensitive-canary"', False)):
            p = subprocess.run(command, input=envelope(data), capture_output=True, timeout=5)
            self.assertNotIn(b"canary", p.stdout + p.stderr)
            self.assertNotIn(b"sample-A", p.stdout + p.stderr)
            if valid:
                self.assertEqual(p.returncode, 0)
                self.assertEqual(json.loads(p.stdout)["amount"], "0.5")
            else:
                self.assertEqual((p.returncode, p.stdout, p.stderr.strip()), (2, b"", b"invalid_projection"))


if __name__ == "__main__":
    unittest.main()
