"""Synthetic response projections only; never read credentials or call APIs."""

import json
import subprocess
import sys
import unittest

from tools.preview_api_balances import preview


def sample(route, value):
    return preview(route, json.dumps(value).encode())


def key(**fields):
    return {"data": {"limit": 10, "limit_remaining": 4.5, "limit_reset": "monthly",
                     "include_byok_in_limit": False, "usage": 123, **fields}}


class BalanceTests(unittest.TestCase):
    def test_explicit_currencies_and_unavailable_service_are_not_inferred(self):
        rows = [{"currency": currency, "total_balance": "1.23000000000000001",
                 "granted_balance": "0", "topped_up_balance": "1.23000000000000001"}
                for currency in ("CNY", "USD")]
        result = sample("deepseek", {"is_available": False, "balance_infos": rows})
        self.assertIs(result["api_funds_sufficient"], False)
        self.assertEqual(result["balances"]["USD"]["total_balance"], "1.23000000000000001")
        self.assertEqual(result["balances"]["CNY"]["granted_balance"], "0")
        for bad in ([rows[0], rows[0]], [{**rows[1], "currency": "other"}],
                    [{**rows[0], "total_balance": "1e90"}], [{**rows[0], "granted_balance": 0}]):
            with self.assertRaises(ValueError):
                sample("deepseek", {"is_available": True, "balance_infos": bad})

    def test_credit_purchases_and_usage_do_not_imply_a_key_budget(self):
        result = sample("openrouter-credits", {"data": {"total_credits": 11, "total_usage": 20.25}})
        self.assertEqual(result["account_credits"], {"total_credits": "11", "total_usage": "20.25"})
        self.assertNotIn("remaining", str(result))
        with self.assertRaises(ValueError):
            sample("openrouter-key", {"data": {"total_credits": 1, "total_usage": 0}})

    def test_current_key_and_more_restrictive_workspace_are_distinct(self):
        budget = {"scope": "workspace", "limit_usd": 20, "spend_usd": 21.33,
                  "remaining_usd": -1.33, "reset_interval": "weekly",
                  "resets_at": "2026-03-09T00:00:00.000Z", "include_byok": True}
        result = sample("openrouter-key", key(effective_budget=budget,
                        free_model_daily_requests={"used": 4, "remaining": 1, "limit": 5}))
        self.assertEqual(result["key_credits"]["limit_remaining"], "4.5")
        self.assertEqual(result["key_credits"]["usage_all_time"], "123")
        self.assertEqual(result["effective_budget"]["scope"], "workspace")
        self.assertEqual(result["effective_budget"]["remaining_usd"], "-1.33")
        self.assertEqual(result["effective_budget"]["resets_at"], budget["resets_at"])
        self.assertEqual(result["free_model_daily_requests"]["remaining"], 1)
        for patch in ({"scope": "unknown"}, {"resets_at": "2026-03-09T00:00:00"},
                      {"reset_interval": None}, {"guardrail_id": "canary"}):
            with self.assertRaises(ValueError):
                sample("openrouter-key", key(effective_budget={**budget, **patch}))

    def test_missing_is_not_zero_and_unlimited_is_key_only(self):
        data = key(limit=None, limit_remaining=None, limit_reset=None)
        result = sample("openrouter-key", data)
        self.assertEqual(result["key_credits"]["cap"], "unlimited")
        self.assertNotIn("effective_budget", result)
        self.assertNotIn("free_model_daily_requests", result)
        self.assertEqual(sample("openrouter-key", key(limit_remaining=0))["key_credits"]["cap"], "bounded")
        del data["data"]["limit_remaining"]
        with self.assertRaises(ValueError):
            sample("openrouter-key", data)

    def test_invalid_or_identifying_input_is_rejected(self):
        for payload in (key(label="canary"), key(limit=None), key(usage=True),
                        key(limit_reset="soon"), key(limit=-3), key(usage=1e111),
                        key(free_model_daily_requests={"used": 0, "limit": 4, "remaining": 3.5})):
            with self.assertRaises(ValueError):
                sample("openrouter-key", payload)
        for raw in (b'{"data":{"total_usage":1,"total_\\u0075sage":2,"total_credits":4}}',
                    b'{"data":{"total_credits":NaN,"total_usage":0}}', b"x" * 65537, b"[" * 6000):
            with self.assertRaises(ValueError):
                preview("openrouter-credits", raw)

    def test_malformed_input_and_time_are_not_coerced(self):
        for raw in (b'\xff', b'{"data":{"total_credits":1e9999999999999999999999,"total_usage":0}}',
                    b'{"data":{"total_credits":"9","total_usage":0}}'):
            with self.assertRaises(ValueError):
                preview("openrouter-credits", raw)
        for reset in ("2026-02-29T00:00:00Z", "2026-03-09T15:00:00+05:00", "2026-03-09 00:00:00Z",
                      "2026-03-09T24:00:00Z", "2026-03-09T24:00:00.000000+00:00"):
            with self.assertRaises(ValueError):
                sample("openrouter-key", key(effective_budget={
                    "scope": "api_key", "limit_usd": 1, "spend_usd": 0, "remaining_usd": 1,
                    "reset_interval": "daily", "resets_at": reset, "include_byok": False}))

    def test_cli_errors_do_not_echo_inputs(self):
        run = subprocess.run([sys.executable, "-B", "tools/preview_api_balances.py", "openrouter-key"],
                             input=b'{"data":{"canary":"never-echo"}}', capture_output=True, timeout=5)
        self.assertEqual(run.returncode, 2)
        self.assertEqual(run.stdout, b"")
        self.assertEqual(run.stderr.strip(), b"Invalid or unsupported sanitized projection.")
