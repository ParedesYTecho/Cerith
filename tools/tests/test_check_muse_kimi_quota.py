"""Synthetic, offline quota fixtures. No provider process or session."""
import io
import json
import unittest

from tools.check_muse_kimi_quota import inspect_snapshot, run


def muse():
    return {"usage": {
        "observedAtMs": 1900000000000, "tier": "synthetic-tier",
        "window": {"usedPercent": 0, "resetsAtMs": 1900010000000, "windowDurationMins": 300},
        "weekly": {"usedPercent": 103, "resetsAtMs": 1900300000000},
    }}


def kimi(**meters):
    return {"kind": "ok", "quota": {"usages": meters, "extraUsage": None}}


def check(source, sample):
    return inspect_snapshot(source, json.dumps(sample).encode())


class QuotaFixtureTests(unittest.TestCase):
    def test_muse_keeps_unrounded_overage_observation_and_actual_duration(self):
        sample = muse()
        sample["usage"]["window"]["windowDurationMins"] = 240
        result = check("muse", sample)
        self.assertEqual(result["observedAtMs"], 1900000000000)
        self.assertNotIn("synthetic-tier", str(result))
        short, week = result["meters"]["window"], result["meters"]["weekly"]
        self.assertEqual(short, {"usedPct": "0", "remainingPctComputed": "100",
                                 "durationMins": 240, "resetsAtMs": 1900010000000})
        self.assertEqual(week, {"usedPct": "103", "resetsAtMs": 1900300000000})

    def test_muse_reset_elapsed_at_observation_does_not_imply_a_refill(self):
        sample = muse()
        sample["usage"]["window"]["resetsAtMs"] = sample["usage"]["observedAtMs"]
        result = check("muse", sample)
        self.assertEqual(result["meters"]["window"], {"status": "reset_elapsed"})
        self.assertEqual(result["meters"]["weekly"]["usedPct"], "103")
        sample["usage"]["weekly"]["resetsAtMs"] = sample["usage"]["observedAtMs"] - 50
        self.assertEqual(check("muse", sample)["status"], "unavailable")

    def test_duplicate_after_unicode_decoding_cannot_override_a_valid_reading(self):
        raw = br'{"kind":"error","ki\u006ed":"ok","quota":{"usages":{"limit5h":{"usedRatio":1}}}}'
        with self.assertRaises(ValueError):
            inspect_snapshot("kimi", raw)

    def test_extra_precision_is_not_silently_rounded_to_zero(self):
        raw = b'{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":1e-900}}}}'
        with self.assertRaises(ValueError):
            inspect_snapshot("kimi", raw)

    def test_muse_missing_is_not_null_or_an_invented_zero(self):
        self.assertEqual(check("muse", {}), {"status": "unavailable"})
        for value in (None, {}, {"weekly": {}}, {"window": {}}):
            with self.subTest(value=value), self.assertRaises(ValueError):
                check("muse", {"usage": value})

    def test_muse_rejects_mixed_epoch_units_and_malformed_percent(self):
        for key, value in (("resetsAtMs", 1900010000), ("windowDurationMins", 0),
                           ("usedPercent", 1.5), ("usedPercent", True), ("usedPercent", -1)):
            sample = muse()
            sample["usage"]["window"][key] = value
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                check("muse", sample)

    def test_kimi_month_code_is_a_component_not_an_independent_allowance(self):
        sample = kimi(limit5h={"usedRatio": 0.145, "resetAt": "2030-07-14T05:10:01.002+02:00"},
                      monthTotal={"usedRatio": 0.5}, monthCode={"usedRatio": 0.25})
        result = check("kimi", sample)
        self.assertEqual(result["meters"], {
            "limit5h": {"usedPct": "14.5", "remainingPctComputed": "85.5",
                        "resetAt": "2030-07-14T05:10:01.002+02:00"},
            "monthTotal": {"usedPct": "50", "remainingPctComputed": "50"},
            "monthCode": {"usedPct": "25"},
        })
        self.assertNotIn("observedAtMs", result)

    def test_kimi_week_is_independent_and_wallet_is_not_allowance(self):
        sample = kimi(limit7d={"usedRatio": 1})
        sample["quota"]["extraUsage"] = {"currency": "synthetic-private", "balanceCents": 321}
        self.assertEqual(check("kimi", sample)["meters"],
                         {"limit7d": {"usedPct": "100", "remainingPctComputed": "0"}})
        self.assertEqual(check("kimi", kimi()), {"status": "unavailable"})
        self.assertEqual(check("kimi", {"kind": "error", "message": "synthetic-private"}),
                         {"status": "source_error"})

    def test_kimi_rejects_wrong_scale_types_and_local_time(self):
        for entry in ({"usedRatio": 20}, {"usedRatio": "0.5"}, {"usedRatio": False},
                      {"usedRatio": -0.1}, {"usedRatio": 0, "resetAt": "2030-01-01"},
                      {"usedRatio": 0.2, "resetAt": "2030-01-01T10:00:00"},
                      {"usedRatio": 0.3, "resetAt": "2030-11-31T10:00:00Z"}):
            with self.subTest(entry=entry), self.assertRaises(ValueError):
                check("kimi", kimi(limit5h=entry))

    def test_rejects_lookalikes_ambiguous_and_oversized_input_without_echo(self):
        for source, raw in (
            ("muse", b'{"allowance":null}'),
            ("muse", br'{"usage":{},"us\u0061ge":{}}'),
            ("kimi", b'{"kind":"error","message":NaN}'),
            ("kimi", b'{"kind":"ok","quota":{"usages":{"limit_5h":{"used_ratio":0.5}}}}'),
            ("kimi", b'{"kind":"error","message":"synthetic-private"}' + b' ' * 17000),
            ("muse", b"[" * 1500 + b"]" * 1500),
            ("muse", b"\xffsynthetic-private"),
        ):
            out = io.StringIO()
            with self.subTest(source=source, size=len(raw)):
                self.assertEqual(run(source, io.BytesIO(raw), out), 2)
                self.assertEqual(json.loads(out.getvalue()), {"status": "invalid"})

    def test_exit_codes_distinguish_measurement_from_missing(self):
        for raw, expected in ((muse(), 0), ({}, 1)):
            out = io.StringIO()
            self.assertEqual(run("muse", io.BytesIO(json.dumps(raw).encode()), out), expected)
            self.assertNotIn("synthetic-tier", out.getvalue())

    def test_native_muse_payload_redacts_the_tier_and_preserves_wire_integers(self):
        sample = muse()
        out = io.StringIO()
        self.assertEqual(run("muse-import", io.BytesIO(json.dumps(sample).encode()), out), 0)
        sample["usage"]["tier"] = "redacted"
        self.assertEqual(json.loads(out.getvalue()), sample)
        self.assertNotIn("synthetic-tier", out.getvalue())
        out = io.StringIO()
        self.assertEqual(run("muse-import", io.BytesIO(b"{}"), out), 1)
        self.assertEqual(json.loads(out.getvalue()), {})

    def test_native_muse_export_never_copies_extras_or_raw_identifiers(self):
        for target, key, value in (("usage", "email", "private-canary"),
                                   ("weekly", "extra", "private-canary"),
                                   ("window", "windowDurationMins", 2**63 - 1)):
            sample = muse()
            entry = sample["usage"] if target == "usage" else sample["usage"][target]
            entry[key] = value
            out = io.StringIO()
            self.assertEqual(run("muse-import", io.BytesIO(json.dumps(sample).encode()), out), 2)
            self.assertEqual(json.loads(out.getvalue()), {"status": "invalid"})
