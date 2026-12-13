import json
import subprocess
import sys
import unittest
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "tools/project_claude_usage_report.py"
FIXTURE = ROOT / "tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json"
RESET = "2026-12-14T11:00:00Z"


def run(data, *args):
    return subprocess.run([sys.executable, "-I", "-S", "-B", str(SCRIPT), *args],
                          input=data, capture_output=True, timeout=5, check=False)


def encode(rows):
    return json.dumps({"limits": rows}).encode()


def meter(name=None, **changes):
    row = {"kind": "weekly_all", "group": "weekly", "percent": 23.5, "resets_at": RESET,
           "severity": "normal", "is_active": False}
    if name:
        row.update(kind="weekly_scoped", scope={"model": {"display_name": name}})
    row.update(changes)
    return row


class ClaudeUsageReportTests(unittest.TestCase):
    def assert_rejected(self, data, *args):
        result = run(data, *args)
        self.assertEqual(result.returncode, 2)
        self.assertEqual(result.stdout, b"")
        self.assertEqual(result.stderr.strip(), b"Invalid Claude usage report input.")

    def project(self, data):
        result = run(data)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(result.stderr, b"")
        return json.loads(result.stdout)

    def test_existing_synthetic_report_filters_surface_spend_and_missing_reset(self):
        self.assertEqual(self.project(FIXTURE.read_bytes()), {"limits": [
            {"kind": "weekly_scoped", "model": "Fable", "percent": 74.5, "resets_at": "2030-01-03T00:00:00Z"}
        ]})

    def test_order_and_distinct_meters_without_charge_or_model_inference(self):
        rows = [meter("Opus"), meter(percent=100, is_active=True),
                meter("Sonnet", percent=0, resets_at="2026-12-15T13:00:00.1234567+02:00"),
                meter("Haiku", percent=10, resets_at="2026-12-14T08:30:00-02:30")]
        self.assertEqual(self.project(encode(rows)), {"limits": [
            {"kind": "weekly_scoped", "model": "Opus", "percent": 23.5, "resets_at": RESET},
            {"kind": "weekly_all", "percent": 100, "resets_at": RESET},
            {"kind": "weekly_scoped", "model": "Sonnet", "percent": 0, "resets_at": "2026-12-15T11:00:00.1234567Z"},
            {"kind": "weekly_scoped", "model": "Haiku", "percent": 10, "resets_at": RESET},
        ]})

    def test_unavailable_empty_and_unsupported_do_not_invent_zero(self):
        for data in (b"null", encode(None)):
            self.assertEqual(self.project(data), {"limits": None})
        surface = {"display_name": "Opus"}
        rows = [meter("private-canary"), meter("Opus 4.5"), meter("opus"),
                meter("Opus", scope={"model": surface, "surface": surface}),
                meter(kind="weekly_scoped", scope={"surface": surface}),
                meter(kind="session"), meter("Opus", resets_at=None)]
        for data in (encode(rows), encode([])):
            self.assertEqual(self.project(data), {"limits": []})

    def test_ambiguous_meters_and_bad_types_fail_as_one_sample(self):
        for rows in ([meter(), meter(percent=0)], [meter("Haiku", resets_at=None), meter("Haiku")],
                     [meter(scope={"model": {"display_name": "Sonnet"}})],
                     [meter(), meter("Opus", scope={"model": False})],
                     [meter("Opus", scope={"model": {"display_name": "Opus", "other": "private-canary"}})],
                     [meter(percent=True)], [meter(percent=100.1)], [meter(percent=-1)], [meter(percent="0")],
                     [meter(kind="weekly_scoped", scope={})], [meter(resets_at=1797246000)]):
            with self.subTest(rows=rows):
                self.assert_rejected(encode(rows))

    def test_numeric_precision_rejects_underflow_and_does_not_round_to_endpoints(self):
        def sample(number):
            return b'{"limits":[{"kind":"weekly_all","percent":' + number + b',"resets_at":"2026-12-14T11:00:00Z"}]}'

        for number in (b"-1e-30", b"-1e-100", b"100.00000000000000000000000000001",
                       b"99.99999999999999999999999999999", b"1e-31", b"1e-18",
                       b"0.0000000000001", b"1.2345678901234", b"1.000000000000001e-12"):
            with self.subTest(number=number):
                self.assert_rejected(sample(number))
        for number in (b"99.999", b"99.999999999999", b"1e-12", b"0.000000000001"):
            with self.subTest(number=number):
                result = self.project(sample(number))["limits"][0]
                self.assertEqual(result["percent"], float(number))
                self.assertTrue(0 < result["percent"] < 100)

    def test_rejects_bad_calendar_time_and_precision_loss(self):
        for reset in ("2026-12-15", "2026-12-15T11:00:00", "2026-12-15T24:00:00Z",
                      "2026-12-15T12:00:00+01:99", "2026-12-15T11:00:00.12345678Z",
                      "2026-02-29T11:00:00Z", "2026-12-15T11:00:00-00:00"):
            with self.subTest(reset=reset):
                self.assert_rejected(encode([meter(resets_at=reset)]))

    def test_duplicate_keys_oversized_raw_messages_and_paths_rejected(self):
        for data in (b'{"limits":[],"limits":[]}', b'{"limits":[],"n":NaN}', b"\xff",
                     b'{"usage_report":{"rate_limits":{"limits":[]}},"session_id":"private-canary"}',
                     b'{"limits":[]}' + b" " * 262144, b"[" * 3000 + b"]" * 3000):
            self.assert_rejected(data)
        self.assert_rejected(encode([]), "private-canary")
