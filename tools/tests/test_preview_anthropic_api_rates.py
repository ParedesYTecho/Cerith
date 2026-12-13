import json
import subprocess
import sys
import unittest
from pathlib import Path

from tools.preview_anthropic_api_rates import preview


class ApiRateTests(unittest.TestCase):
    def test_requests_replenishment_and_retry_are_different(self):
        sample = {
            "Anthropic-Ratelimit-Requests-Limit": "200",
            "anthropic-ratelimit-requests-remaining": "0",
            "anthropic-ratelimit-requests-reset": "2030-01-03T02:00:00+02:00",
            "retry-after": "8",
        }
        self.assertEqual(preview(json.dumps(sample).encode()), {
            "rates": {"requests": {"limit": 200, "remaining": 0, "remaining_resolution": 1,
                                    "replenishes_at": "2030-01-03T02:00:00+02:00"}},
            "retry_after_seconds": 8,
        })

    def test_priority_standard_and_aggregate_are_independent(self):
        sample = {
            "anthropic-ratelimit-tokens-remaining": "0",
            "anthropic-ratelimit-input-tokens-remaining": "5000",
            "anthropic-priority-input-tokens-remaining": "2000",
            "anthropic-ratelimit-output-tokens-limit": "12000",
        }
        rates = preview(json.dumps(sample).encode())["rates"]
        self.assertEqual(rates, {
            "tokens": {"remaining": 0, "remaining_resolution": 1000},
            "input-tokens": {"remaining": 5000, "remaining_resolution": 1000},
            "priority-input-tokens": {"remaining": 2000, "remaining_resolution": 1000},
            "output-tokens": {"limit": 12000},
        })

    def test_rounded_remaining_is_not_clamped_and_reset_precision_survives(self):
        sample = {"anthropic-priority-output-tokens-limit": "1700",
                  "anthropic-priority-output-tokens-remaining": "2000",
                  "anthropic-priority-output-tokens-reset": "2030-07-14T08:30:45.123456789Z"}
        row = preview(json.dumps(sample).encode())["rates"]["priority-output-tokens"]
        self.assertEqual(row, {"limit": 1700, "remaining": 2000, "remaining_resolution": 1000,
                               "replenishes_at": "2030-07-14T08:30:45.123456789Z"})

    def test_replenishment_uses_rfc3339_hours_and_a_real_calendar_date(self):
        for instant in ("2030-01-01T24:00:00Z", "2030-01-01T24:00:00+02:00",
                        "2030-01-01T23:59:59+24:00", "2030-01-01T23:59:59-01:60",
                        "2030-02-29T00:00:00Z"):
            data = json.dumps({"anthropic-ratelimit-requests-reset": instant}).encode()
            with self.subTest(instant=instant), self.assertRaises(ValueError):
                preview(data)
        for instant in ("2032-02-29T23:59:59Z", "2030-01-01T00:00:00-03:30"):
            data = json.dumps({"anthropic-ratelimit-requests-reset": instant}).encode()
            self.assertEqual(preview(data)["rates"]["requests"]["replenishes_at"], instant)

    def test_absence_does_not_invent_zero_or_replenishment(self):
        self.assertEqual(preview(b'{}'), {"rates": {}})
        self.assertEqual(preview(b'{"retry-after":"11"}'), {"rates": {}, "retry_after_seconds": 11})

    def test_ambiguous_malformed_and_unrelated_input_fails_closed(self):
        for data in [
            b'{"retry-after":"2","Retry-After":"3"}',
            b'{"anthropic-ratelimit-to\\u212Aens-remaining":"0"}',
            b'{"anthropic-ratelimit-requests-remaining":"4","anthropic-ratelimit-requests-limit":"3"}',
            b'{"anthropic-priority-output-tokens-remaining":"1.0"}',
            b'{"anthropic-ratelimit-input-tokens-limit":true}',
            b'{"anthropic-ratelimit-tokens-reset":"2030-01-05T05:10:00"}',
            b'{"anthropic-ratelimit-tokens-reset":"2030-02-31T05:10:00Z"}',
            b'{"retry-after":"-1"}', b'{"retry-after":null}',
            b'{"anthropic-workspace-id":"private-canary"}',
            b'{"rate_limits":{"five_hour":{"used_percentage":15}}}',
            b'{}' + b' ' * 8192,
        ]:
            with self.subTest(data=data[:120]), self.assertRaises(ValueError):
                preview(data)

    def test_cli_never_echoes_a_rejected_header(self):
        tool = Path(__file__).resolve().parents[1] / "preview_anthropic_api_rates.py"
        run = subprocess.run([sys.executable, "-I", "-B", str(tool)], capture_output=True,
                             input=b'{"private-canary":"synthetic-private-value"}', timeout=5)
        self.assertEqual(run.returncode, 1)
        self.assertEqual(run.stdout, b"")
        self.assertEqual(run.stderr.strip(), b"Invalid or unsupported rate projection.")
