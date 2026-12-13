"""Check one unaggregated Cloud Monitoring v3 JSON response on stdin, offline.

Print only the latest point in each series. Never print labels, combine series,
contact Google or turn a project's sample into a subscription balance.
"""

import datetime
import json
import re
import sys


MAX_BYTES = 256 * 1024
GEMINI = "generativelanguage.googleapis.com"
VERTEX = "aiplatform.googleapis.com"
METRICS = {
    (GEMINI, "generate_content_free_tier_requests"): "requests",
    (GEMINI, "generate_content_free_tier_input_token_count"): "input_tokens",
    (GEMINI, "generate_requests_per_model"): "requests",
    (GEMINI, "generate_content_paid_tier_input_token_count"): "input_tokens",
    (VERTEX, "online_prediction_requests_per_base_model"): "requests",
    (VERTEX, "online_prediction_input_tokens_per_minute_per_base_model"): "input_tokens",
    (VERTEX, "online_prediction_output_tokens_per_minute_per_base_model"): "output_tokens",
}
OBSERVATIONS = {"limit": "sampled_limit", "usage": "interval_usage", "exceeded": "exceeded"}


def unique_fields(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError
    return fields


def reject_nonfinite(_):
    raise ValueError


def utc_key(text):
    # Keep protobuf nanoseconds and reject ISO 24:00, which RFC 3339 disallows.
    match = re.fullmatch(r"([0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9])"
                         r"(?:\.([0-9]{1,9}))?Z", text)
    if not match:
        raise ValueError
    return datetime.datetime.fromisoformat(match[1]), (match[2] or "").ljust(9, "0")


def latest(points, gauge):
    if not isinstance(points, list) or not points:
        raise ValueError
    previous_start = None
    for point in points:
        interval = point["interval"]
        end = utc_key(interval["endTime"])
        start = utc_key(interval["startTime"]) if "startTime" in interval else end
        if set(interval) - {"startTime", "endTime"} or (start != end if gauge else start >= end):
            raise ValueError
        if previous_start is not None and (end >= previous_start if gauge else end > previous_start):
            raise ValueError
        previous_start = start
        value = point["value"]["int64Value"]
        if (set(point["value"]) != {"int64Value"} or not re.fullmatch(r"0|[1-9][0-9]{0,18}", value)
                or int(value) >= 2**63):
            raise ValueError
    return points[0]["interval"], points[0]["value"]["int64Value"]


def check(data):
    if len(data) > MAX_BYTES:
        raise ValueError
    report = json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique_fields, parse_constant=reject_nonfinite)
    if set(report) - {"timeSeries", "nextPageToken", "executionErrors", "unit"}:
        raise ValueError
    rows = report["timeSeries"]
    if (not isinstance(rows, list) or not 1 <= len(rows) <= 64 or report.get("unit", "1") != "1"
            or report.get("nextPageToken", "") != "" or report.get("executionErrors", []) != []):
        raise ValueError

    metric_type = rows[0]["metric"]["type"]
    if not isinstance(metric_type, str):
        raise ValueError
    domain, prefix, name, field = metric_type.split("/")
    unit = METRICS[domain, name]
    observation = OBSERVATIONS[field]
    if prefix != "quota":
        raise ValueError
    gauge = field == "limit"
    dimensions = {"limit_name", "model" if domain == GEMINI else "base_model"}
    if field == "usage":
        dimensions.add("method")

    seen = set()
    result = []
    for index, row in enumerate(rows):
        metric, resource = row["metric"], row["resource"]
        if (metric["type"] != metric_type or resource["type"] != domain + "/Location"
                or row["metricKind"] != ("GAUGE" if gauge else "DELTA")
                or row["valueType"] != "INT64" or row.get("unit", "1") != "1"):
            raise ValueError
        labels, scope = metric["labels"], resource["labels"]
        if set(labels) != dimensions or set(scope) != {"resource_container", "location"}:
            raise ValueError
        key = tuple(labels[k] for k in sorted(dimensions)) + (scope["resource_container"], scope["location"])
        if any(not isinstance(v, str) or not v.strip() for v in key) or key in seen:
            raise ValueError
        seen.add(key)
        interval, value = latest(row["points"], gauge)
        result.append({"series_index": index, "metric_type": metric_type, "observation": observation,
                       "unit": "attempts" if field == "exceeded" else unit, "interval": interval, "value": value})
    return result


if __name__ == "__main__":
    try:
        if sys.stdin.isatty():
            raise ValueError
        print(json.dumps(check(sys.stdin.buffer.read(MAX_BYTES + 1))))
    except (ValueError, KeyError, TypeError, OSError, RecursionError):
        print('{"error":"invalid_or_unsupported_export"}')
        sys.exit(2)
