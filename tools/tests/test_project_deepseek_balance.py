import json
import subprocess
import sys
import unittest


def run(body):
    return subprocess.run([sys.executable, "-B", "-S", "-m", "tools.project_deepseek_balance"],
                          input=body, capture_output=True, timeout=5)


def sample(total):
    return json.dumps({"is_available": False, "balance_infos": [
        {"currency": "USD", "total_balance": total, "granted_balance": "4", "topped_up_balance": "9"},
        {"currency": "CNY", "total_balance": "0", "granted_balance": "0", "topped_up_balance": "0"}
    ]}).encode()


class DeepSeekProjectionTests(unittest.TestCase):
    def test_only_direct_currency_totals_leave_the_filter(self):
        for total in ("1.23000000000000001", "-0.000000000000000000000001", "123456789012345678901234.5678"):
            result = run(sample(total))
            self.assertEqual(result.returncode, 0)
            self.assertEqual(result.stderr, b"")
            self.assertEqual(json.loads(result.stdout), {"balance_infos": [
                {"currency": "USD", "total_balance": total}, {"currency": "CNY", "total_balance": "0"}]})

    def test_rejects_malformed_private_ambiguous_and_oversized_input_without_echo(self):
        valid = sample("1.2")
        for raw in (sample(1.2), sample("1e-2"), sample("123456789012345678901234.56789"),
                    valid.replace(b"CNY", b"USD"), valid.replace(b'"USD"', b'"EUR"'),
                    valid.replace(b'"USD"', b'"USD","currency":"USD"'),
                    valid.replace(b'"USD"', b'"USD","person":"private-canary"'),
                    valid.replace(b'"topped_up_balance"', b'"other"'), b" " * 65537):
            with self.subTest(length=len(raw)):
                result = run(raw)
                self.assertEqual(result.returncode, 2)
                self.assertEqual(result.stdout, b"")
                self.assertNotIn(b"private-canary", result.stderr)


if __name__ == "__main__":
    unittest.main()
