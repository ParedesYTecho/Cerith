"""Synthetic, offline Google Monitoring REST cases. No provider setup required."""

import json
from pathlib import Path
import subprocess
import sys
import unittest


SCRIPT = Path(__file__).resolve().parents[1] / "check_google_quota_export.py"
END = "2026-12-01T10:01:00Z"
START = "2026-12-01T10:00:00Z"


def series(name="generate_content_free_tier_requests", field="usage", value="0"):
    vertex = name.startswith("online_prediction")
    domain = "aiplatform.googleapis.com" if vertex else "generativelanguage.googleapis.com"
    labels = {"limit_name": "canary-rule", "base_model" if vertex else "model": "canary-model"}
    if field == "usage":
        labels["method"] = "canary-method"
    interval = {"endTime": END}
    if field != "limit":
        interval["startTime"] = START
    return {
        "metric": {"type": f"{domain}/quota/{name}/{field}", "labels": labels},
        "resource": {"type": f"{domain}/Location",
                     "labels": {"resource_container": "canary-project", "location": "canary-region"}},
        "metricKind": "GAUGE" if field == "limit" else "DELTA",
        "valueType": "INT64", "unit": "1",
        "points": [{"interval": interval, "value": {"int64Value": value}}],
    }


class CloudQuotaExportTests(unittest.TestCase):
    def run_export(self, data, expected=0):
        body = data if isinstance(data, bytes) else json.dumps(data).encode()
        result = subprocess.run([sys.executable, "-I", "-S", "-B", str(SCRIPT)], input=body,
                                capture_output=True, timeout=5, check=False)
        self.assertEqual(expected, result.returncode)
        self.assertEqual(b"", result.stderr)
        self.assertNotIn(b"canary", result.stdout)
        self.assertNotIn(b"remaining", result.stdout)
        output = json.loads(result.stdout)
        if expected:
            self.assertEqual({"error": "invalid_or_unsupported_export"}, output)
        return output

    def test_usage_retains_zero_and_exact_interval_per_series_not_a_project_total(self):
        first, second = series(), series(value="500")
        second["resource"]["labels"]["resource_container"] = "canary-other"
        first["points"].append({"interval": {"startTime": "2026-12-01T09:59:00Z", "endTime": START},
                                "value": {"int64Value": "20"}})
        result = self.run_export({"timeSeries": [first, second]})
        self.assertEqual(["0", "500"], [row["value"] for row in result])
        self.assertEqual([0, 1], [row["series_index"] for row in result])
        self.assertEqual("interval_usage", result[0]["observation"])
        self.assertEqual("requests", result[0]["unit"])
        self.assertEqual({"startTime": START, "endTime": END}, result[0]["interval"])

    def test_vertex_limit_is_not_usage_and_preserves_int64(self):
        record = series("online_prediction_input_tokens_per_minute_per_base_model", "limit", "9007199254740993")
        point = self.run_export({"timeSeries": [record]})[0]
        self.assertEqual("9007199254740993", point["value"])
        self.assertEqual("sampled_limit", point["observation"])
        self.assertEqual("input_tokens", point["unit"])
        self.assertEqual({"endTime": END}, point["interval"])

    def test_project_request_and_token_units_are_not_interchangeable(self):
        for name, unit in (
            ("generate_requests_per_model", "requests"),
            ("generate_content_free_tier_input_token_count", "input_tokens"),
            ("online_prediction_requests_per_base_model", "requests"),
            ("online_prediction_output_tokens_per_minute_per_base_model", "output_tokens"),
        ):
            with self.subTest(name=name):
                result = self.run_export({"timeSeries": [series(name)]})
                self.assertEqual(unit, result[0]["unit"])

    def test_token_quota_exceeded_counts_attempts_not_tokens(self):
        record = series("generate_content_paid_tier_input_token_count", "exceeded", "3")
        record["points"][0]["interval"]["endTime"] = "2026-12-01T10:00:00.000000001Z"
        point = self.run_export({"timeSeries": [record]})[0]
        self.assertEqual("attempts", point["unit"])
        self.assertEqual("exceeded", point["observation"])
        self.assertEqual("2026-12-01T10:00:00.000000001Z", point["interval"]["endTime"])

    def test_rejects_bad_shape_partial_response_and_mixed_metrics(self):
        for data in (
            {"timeSeries": []},
            {"timeSeries": [series()], "nextPageToken": "canary-page"},
            {"timeSeries": [series() | {"description": float("nan")}]},
            {"timeSeries": [series()], "executionErrors": [{"message": "canary-message"}]},
            {"timeSeries": [series(), series(field="limit")]},
            {"timeSeries": [series(), series()]},
            {"timeSeries": [series("unsupported")]},
            {"timeSeries": [series() | {"metricKind": "GAUGE"}]},
            {"timeSeries": [series() | {"resource": {"type": "canary-id"}}]},
            {"timeSeries": [series() | {"points": []}]},
            b'{"timeSeries":[],"timeSeries":[' + json.dumps(series()).encode() + b']}',
            b" " * (256 * 1024) + json.dumps({"timeSeries": [series()]}).encode(),
        ):
            with self.subTest():
                self.run_export(data, 2)

    def test_rejects_invalid_counts_without_echoing_input(self):
        for invalid in [True, 1, None, "01", "-1", "3.14", "9223372036854775808", "canary-private"]:
            with self.subTest():
                self.run_export({"timeSeries": [series(value=invalid)]}, 2)

    def test_rejects_missing_ambiguous_and_overlapping_intervals(self):
        for end in (START, "2026-12-01", "2026-12-01T10:01:00", "2026-02-31T12:00:00Z",
                    "2026-12-01T24:00:00Z", "2026-12-01T24:00:00.000000001Z"):
            record = series()
            record["points"][0]["interval"]["endTime"] = end
            self.run_export({"timeSeries": [record]}, 2)
        record = series()
        record["points"].append(record["points"][0])
        self.run_export({"timeSeries": [record]}, 2)
        self.run_export({"timeSeries": [series(field="limit") | {"points": series()["points"]}]}, 2)
