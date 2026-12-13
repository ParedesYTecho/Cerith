import json
import subprocess
import sys
import unittest


def run(body):
    return subprocess.run([sys.executable, "-B", "-S", "-m", "tools.project_kimi_snapshot"],
                          input=body, capture_output=True, timeout=5)


def sample(entry):
    return b'{"kind":"ok","quota":{"usages":{"limit5h":' + entry + b'},"extraUsage":null}}'


class KimiSnapshotTests(unittest.TestCase):
    def test_sanitized_payload_matches_the_native_example_without_wallet_or_provenance(self):
        body = (b'{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.23,'
                b'"resetAt":"2026-12-13T15:00:00Z"},"monthTotal":{"usedRatio":0.4},'
                b'"monthCode":{"usedRatio":0.25}},"extraUsage":{"currency":"private-canary"}}}')
        result = run(body)
        self.assertEqual(result.returncode, 0)
        expected = json.loads(body)
        del expected["quota"]["extraUsage"]
        self.assertEqual(json.loads(result.stdout), expected)
        self.assertNotIn(b"private-canary", result.stdout + result.stderr)

    def test_keeps_decimal_precision_and_writes_plain_ratios_not_percentages(self):
        for ratio, expected in ((b"0.999999999999999999", b"0.999999999999999999"),
                                (b"1e-18", b"0.000000000000000001"), (b"0", b"0")):
            result = run(sample(b'{"usedRatio":' + ratio + b'}'))
            self.assertEqual(result.returncode, 0)
            self.assertIn(b'"usedRatio":' + expected + b'}', result.stdout)

    def test_no_payload_on_error_absence_or_ambiguous_values(self):
        for raw, code in ((b'{"kind":"error","message":"private-canary"}', 1),
                          (b'{"kind":"ok","quota":{"usages":{}}}', 1),
                          (sample(b'{"usedRatio":1,"usedRatio":0}'), 2),
                          (sample(b'{"usedRatio":1,"secret":"private-canary"}'), 2),
                          (sample(b'{"usedRatio":0.5,"resetAt":"2030-01-01T24:00:00Z"}'), 2),
                          (sample(b'{"usedRatio":1e-19}'), 2), (b"[" * 17000, 2)):
            with self.subTest(code=code):
                result = run(raw)
                self.assertEqual(result.returncode, code)
                self.assertEqual(result.stdout, b"")
                self.assertNotIn(b"private-canary", result.stderr)


if __name__ == "__main__":
    unittest.main()
