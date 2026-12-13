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
        mode = ["--version", version] if version is not None else ["--statusline"]
        run = subprocess.run([sys.executable, "-I", "-S", "-B", str(SCRIPT), *mode],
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

    def test_statusline_only_keeps_static_quota_fields(self):
        body = b"""{"product":"antigravity","version":"1.5.30","agent_state":"idle",
            "email":"canary","plan_tier":"canary","transcript_path":"canary","conversation_id":"canary",
            "context_window":{"remaining_percentage":98},"model":{"id":"canary"},"cost":{"total_usd":1234},
            "quota":{"gemini-weekly":{"remaining_fraction":0.9378,"reset_time":"2026-12-17T00:00:00Z",
                      "reset_in_seconds":3600,"name":"canary"},
                     "3p-weekly":{"remaining_amount":0},"3p-5h":{"remaining_amount":18},
                     "gemini-5h":{"disabled":true}}}"""
        expected = {"product": "antigravity", "version": "1.5.30", "quota": {
            "gemini-weekly": {"remaining_fraction": 0.9378, "reset_time": "2026-12-17T00:00:00Z"},
            "3p-weekly": {"remaining_amount": 0}, "3p-5h": {"remaining_amount": 18},
            "gemini-5h": {"disabled": True}}}
        self.assertEqual(expected, self.run_projection(body, version=None))

    def test_statusline_does_not_infer_dates_or_balance(self):
        body = b"""{"product":"antigravity","version":"1.5.29","agent_state":"working",
               "quota":{"gemini-5h":{"reset_in_seconds":900}}}"""
        self.assertEqual({"gemini-5h": {}}, self.run_projection(body, version=None)["quota"])
        self.run_projection(body, expected=2)
        self.run_projection(SAMPLE, version=None, expected=2)

    def test_statusline_rejects_ambiguous_stale_or_invalid_input(self):
        body = b"""{"product":"antigravity","version":"1.5.30","agent_state":"idle",
               "quota":{"3p-weekly":{"remaining_amount":18}}}"""
        for before, after in (
            (b"1.5.30", b"1.5.28"), (b"idle", b"authenticating"), (b"idle", b"initializing"),
            (b"idle", b"error"), (b"antigravity", b"unknown"), (b"3p-weekly", b"canary"),
            (b"3p-weekly", b"gemini-argon-wtu-weekly"), (b'"quota"', b'"quota":{},"quota"'),
            (b":18", b":true"), (b":18", b":-1"), (b":18", b":1.5"), (b":18", b":9223372036854775808"),
            (b":18", b":1e99999"), (b":18", b':0,"remaining_fraction":0.4'),
            (b":18", b':0,"disabled":2'), (b":18", b':0,"window":"5h"'),
        ):
            with self.subTest(case=after):
                self.run_projection(body.replace(before, after), version=None, expected=2)

    def test_both_filters_protect_percentage_endpoints(self):
        frame = b"""{"product":"antigravity","version":"1.5.30","agent_state":"idle",
               "quota":{"gemini-5h":{"remaining_fraction":0.25}}}"""
        for version, template in (("1.5.22", SAMPLE), (None, frame)):
            for bad in (b"1e-17", b"1e-23", b"9.9999e-16", b"0.9999999999999999", b"0.99999999999999999"):
                with self.subTest(version=version, bad=bad):
                    self.run_projection(template.replace(b"0.25", bad), version, expected=2)
            for good in (b"0", b"0e-23", b"1", b"1.00000000000000000000000", b"1e-15", b"0.999999999999999"):
                with self.subTest(version=version, good=good):
                    data = self.run_projection(template.replace(b"0.25", good), version)
                    row = (data["quota"]["gemini-5h"] if version is None
                           else data["command"]["data"]["groups"][0]["buckets"][0])
                    self.assertEqual(float(good), row["remaining_fraction"])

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
