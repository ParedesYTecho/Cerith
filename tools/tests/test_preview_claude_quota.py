import json
import subprocess
import sys
import unittest
from pathlib import Path

from tools.preview_claude_quota import preview

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = ROOT / "tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json"


class ClaudeQuotaPreviewTests(unittest.TestCase):
    def test_scoped_report_order_credits_and_redaction(self):
        result = preview("report", FIXTURE.read_bytes())
        self.assertEqual(result["windows"], [
            {"window": "weekly_scoped", "model": "Fable", "remaining_percent": 25.5,
             "reset_utc": "2030-01-03T00:00:00Z", "is_active": False, "severity": "warning"},
            {"window": "weekly_all", "remaining_percent": 0,
             "reset_utc": None, "is_active": True, "severity": "critical"},
            {"window": "weekly_scoped", "surface": "redacted", "remaining_percent": 100,
             "reset_utc": None, "is_active": False, "severity": "normal"},
        ])
        self.assertEqual(result["spend"], {"currency": "USD", "used_minor": 320,
                                           "cap_minor": None, "enabled": False})
        self.assertNotIn("synthetic-private", json.dumps(result))

    def test_empty_missing_and_null_are_not_zero(self):
        self.assertEqual(preview("report", b'{"limits":[]}')["windows"], [])
        for source, data in [
            ("report", b'{"limits":null}'),
            ("control", b'{"rate_limits_available":true,"rate_limits":null}'),
            ("statusline", b'{"spend_limit":{"used_percentage":127}}'),
            ("event", b'{"rateLimitType":"overage","utilization":0.5}'),
        ]:
            self.assertIsNone(preview(source, data)["windows"])
        event = preview("event", b'{"status":"rejected","rateLimitType":"seven_day_opus"}')
        self.assertIsNone(event["windows"][0]["remaining_percent"])
        self.assertEqual(event["status"], "rejected")

    def test_overage_is_not_a_subscription_limit_or_model_status(self):
        result = preview("event", b'{"rateLimitType":"overage","status":"allowed",'
                         b'"overageStatus":"allowed_warning","utilization":0.5,"overageDisabledReason":"canary"}')
        self.assertEqual(result, {"source": "event", "windows": None, "status": "allowed",
                                  "overage_status": "allowed_warning"})

    def test_percentage_and_fraction_are_not_interchangeable(self):
        status = preview("statusline", b'{"seven_day":{"used_percentage":0.75,"resets_at":1893456000}}')
        event = preview("event", b'{"status":"allowed","rateLimitType":"seven_day","utilization":0.75,"resetsAt":1893456000}')
        self.assertEqual(status["windows"][0]["remaining_percent"], 99.25)
        self.assertEqual(event["windows"][0]["remaining_percent"], 25)
        self.assertEqual(event["windows"][0]["reset_utc"], "2030-01-01T00:00:00Z")
        self.assertEqual(status["windows"][0]["reset_utc"], event["windows"][0]["reset_utc"])

    def test_control_uses_enforcement_field_not_display_or_session_cost(self):
        result = preview("control", b'{"rate_limits_available":true,"rate_limits":{"seven_day_sonnet":'
                         b'{"utilization":100,"utilization_precise":99.9,"resets_at":null}}}')
        self.assertEqual(result["windows"], [
            {"window": "seven_day_sonnet", "remaining_percent": 0, "reset_utc": None}])

    def test_control_scopes_never_override_named_windows(self):
        data = {"rate_limits_available": True, "rate_limits": {
            "seven_day_oauth_apps": {"utilization": 1.5, "resets_at": None},
            "model_scoped": [{"display_name": "private-canary", "utilization": 80}],
        }}
        result = preview("control", json.dumps(data).encode())
        self.assertEqual(result["scoped_rows_omitted"], 1)
        self.assertEqual(result["windows"], [
            {"window": "seven_day_oauth_apps", "remaining_percent": 98.5, "reset_utc": None}])
        self.assertNotIn("private-canary", json.dumps(result))

    def test_control_unreadable_is_not_inapplicable(self):
        for available in (True, False):
            data = json.dumps({"rate_limits_available": available, "rate_limits": None}).encode()
            self.assertIs(preview("control", data)["rate_limits_available"], available)

    def test_private_model_names_and_reordered_rows_cannot_claim_a_known_model(self):
        sample = json.loads(FIXTURE.read_bytes())
        sample["limits"][0]["scope"]["model"]["display_name"] = "Fable-personal-canary"
        sample["limits"].reverse()
        result = preview("report", json.dumps(sample).encode())
        self.assertEqual(result["windows"][2]["model"], "redacted")
        self.assertEqual(result["windows"][2]["remaining_percent"], 25.5)
        self.assertNotIn("personal-canary", json.dumps(result))

    def test_scoped_report_requires_named_object_for_each_non_null_scope(self):
        for kind in ("model", "surface"):
            for value in (False, 0, "private-canary", [], {}, {"display_name": None},
                          {"display_name": 1}, {"display_name": ""}, {"display_name": "  "}):
                row = {"kind": "weekly_scoped", "percent": 1, "scope": {kind: value}}
                with self.subTest(kind=kind, value=value), self.assertRaisesRegex(ValueError, "^invalid scope$"):
                    preview("report", json.dumps({"limits": [row]}).encode())

    def test_invalid_units_ambiguous_values_and_oversize_are_rejected(self):
        for source, data in [
            ("statusline", b'{"five_hour":{"used_percentage":false}}'),
            ("statusline", b'{"five_hour":{"used_percentage":1,"used_percentage":2}}'),
            ("statusline", b'{"five_hour":{"used_percentage":101}}'),
            ("statusline", b'{"five_hour":{"used_percentage":1,"resets_at":1893456000000}}'),
            ("event", b'{"status":"allowed","rateLimitType":"five_hour","utilization":1.1}'),
            ("report", b'{"limits":[{"kind":"session","percent":0,"resets_at":"2030-01-01T00:00:00"}]}'),
            ("report", b'{"limits":[{"kind":"session","percent":NaN}]}'),
            ("report", b'{"limits":[{"kind":"weekly_scoped","percent":1}]}'),
            ("report", b'{"limits":[{"kind":"unknown","percent":1}]}'),
            ("report", b'{"limits":[{"kind":"weekly_all","percent":null}]}'),
            ("report", b'{"limits":[],"extra_usage":{"currency":"USD","used_credits":-1,"is_enabled":true}}'),
            ("report", b'{"limits":[]}' + b' ' * 65536),
        ]:
            with self.subTest(data=data[:120]), self.assertRaises(ValueError):
                preview(source, data)

    def test_malformed_input_does_not_echo_private_data(self):
        p = subprocess.run([sys.executable, "-I", "-B", str(ROOT / "tools/preview_claude_quota.py"), "report"],
                           input=b'{"limits":"private-canary"}', capture_output=True, timeout=5)
        self.assertNotEqual(p.returncode, 0)
        self.assertEqual(p.stdout, b"")
        self.assertNotIn(b"private-canary", p.stderr)
        self.assertNotIn(b"Traceback", p.stderr)
