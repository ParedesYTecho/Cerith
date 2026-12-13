"""Synthetic, independent of any Antigravity installation, session or home."""

import json
from pathlib import Path
import subprocess
import sys
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "project_antigravity_cli.py"
SAMPLE = b"""{"status":"SUCCESS","user":"canary","command":{"name":"usage","data":{
    "credits":999,"groups":[{"name":"canary","buckets":[
      {"name":"canary","id":"gemini-5h","window":"5h","remaining_fraction":0.25,
       "reset_time":"2026-12-13T13:00:00Z"}]}]}}}"""


class AntigravityProjectionTests(unittest.TestCase):
    def run_projection(self, body, version="1.5.22", expected=0):
        run = subprocess.run([sys.executable, "-I", "-S", "-B", str(SCRIPT), "--version", version],
                             input=body, capture_output=True, timeout=5, check=False)
        self.assertEqual(expected, run.returncode)
        self.assertNotIn(b"canary", run.stderr + run.stdout)
        if expected:
            self.assertEqual(b"", run.stdout)
            self.assertEqual(b"invalid_or_unsupported_antigravity_capture", run.stderr.strip())
            return None
        self.assertEqual(b"", run.stderr)
        return json.loads(run.stdout)

    def test_only_literal_group_window_and_quota_fields_survive(self):
        expected = {"version": "1.5.22", "status": "SUCCESS", "command": {"name": "usage", "data": {
            "groups": [{"buckets": [{"id": "gemini-5h", "window": "5h", "remaining_fraction": 0.25,
                                     "reset_time": "2026-12-13T13:00:00Z"}]}]}}}
        self.assertEqual(expected, self.run_projection(SAMPLE))

    def test_distinct_optional_weekly_bucket_and_explicit_zero(self):
        raw = SAMPLE.replace(b"gemini-5h", b"gemini-argon-wtu-weekly").replace(
            b'"5h"', b'"weekly"').replace(b"0.25", b"0")
        row = self.run_projection(raw, "1.6.1")["command"]["data"]["groups"][0]["buckets"][0]
        self.assertEqual("gemini-argon-wtu-weekly", row["id"])
        self.assertEqual(0, row["remaining_fraction"])

    def test_no_invented_fraction_or_reset(self):
        body = SAMPLE.replace(b'"remaining_fraction":0.25,', b'"remaining_amount":500,')
        row = self.run_projection(body)["command"]["data"]["groups"][0]["buckets"][0]
        self.assertNotIn("remaining_fraction", row)
        self.assertNotIn("remaining_amount", row)
        self.assertEqual("2026-12-13T13:00:00Z", row["reset_time"])
        body = SAMPLE.replace(b',\n       "reset_time":"2026-12-13T13:00:00Z"', b',"disabled":true')
        row = self.run_projection(body)["command"]["data"]["groups"][0]["buckets"][0]
        self.assertTrue(row["disabled"])
        self.assertNotIn("reset_time", row)

    def test_bad_version_or_oversized_input_never_produces_a_file_payload(self):
        for version in ("1.5.21", "1.5.22-alpha", "canary", "1.5.22.1", "1.6.01"):
            self.run_projection(SAMPLE, version, 2)
        for body in (b"", b"\xff", b"[]" * 3, SAMPLE.ljust(256 * 1024 + 1), b"[" * 4000):
            self.run_projection(body, expected=2)

    def test_negative_signals_are_not_serialized_as_good_observations(self):
        for before, after in (
            (b"SUCCESS", b"FAILURE"), (b"usage", b"account"),
            (b"gemini-5h", b"canary"), (b'"5h"', b'"weekly"'),
            (b"0.25", b"0.25," + b'"remaining_fraction":0.4'),
            (b"0.25", b"true"), (b"0.25", b"NaN"), (b"0.25", b"1e-500"),
            (b"0.25", b"12e-29"), (b"0.25", b"0.1234567890123456789012345"),
            (b"0.25", b"1.000000000000000000000000000000001"),
            (b"0.25", b'-0.1'), (b"0.25", b'0.5,"disabled":0'),
            (b"13:00:00Z", b"24:00:00Z"), (b"13:00:00Z", b"13:00:00"),
            (b"13:00:00Z", b"13:00:00+05:80"), (b"13:00:00Z", b"13:00:00+14:30"),
            (b'"buckets":[', b'"buckets":[{"id":"gemini-5h","window":"5h"},'),
        ):
            with self.subTest(case=after):
                self.run_projection(SAMPLE.replace(before, after), expected=2)
