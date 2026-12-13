# Tools

## Offline quota and balance checks

Run these examples from the repository root with PowerShell and Python 3.11+
(standard library). Each preview reads one synthetic JSON object from standard
input. It does not contact a provider or publish telemetry. Never supply real
identifiers, credentials, session files or unfiltered responses.

- [Claude](../docs/CLAUDE_QUOTA_EVIDENCE.md): shared and scoped windows, separate spend.
- [Anthropic API](../docs/CLAUDE_API_CAPACITY.md): requests and rounded token counts, not subscription windows.
- [Google Cloud](../docs/GOOGLE_QUOTA_ROUTES.md): a synthetic test series with three requests in one interval, not a balance. [Google account limits](../docs/GOOGLE_ACCOUNT_METERS.md) are separate.
- [Muse and Kimi](../docs/MUSE_KIMI_QUOTA_EVIDENCE.md): reported percentages versus fractions. The Muse example exceeds 100%; the Kimi example has no weekly meter.
- [DeepSeek and OpenRouter](../docs/API_BALANCE_PROJECTIONS.md): currency balances, account totals and key limits are different quantities.
- [Cline and other IDEs](../docs/IDE_QUOTA_EVIDENCE.md): the Cline preview checks a synthetic owner and keeps a reported zero balance.

```powershell
Get-Content -Raw tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json | python -I -S -B tools/preview_claude_quota.py report
'{"usage":{"tier":"test","observedAtMs":1900000000000,"window":{"usedPercent":23,"windowDurationMins":300,"resetsAtMs":1900010000000},"weekly":{"usedPercent":102,"resetsAtMs":1900200000000}}}' | python -I -S -B tools/check_muse_kimi_quota.py muse
'{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.2}},"extraUsage":null}}' | python -I -S -B tools/check_muse_kimi_quota.py kimi
'{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"6.75","granted_balance":"0.75","topped_up_balance":"6.00"}]}' | python -I -S -B tools/preview_api_balances.py deepseek
'{"data":{"total_credits":80,"total_usage":23.25}}' | python -I -S -B tools/preview_api_balances.py openrouter-credits
'{"data":{"limit":8,"limit_remaining":5,"limit_reset":"weekly","include_byok_in_limit":false,"usage":82}}' | python -I -S -B tools/preview_api_balances.py openrouter-key
'{"scope":"user","expected":"sample-A","response":{"success":true,"data":{"userId":"sample-A","balance":0}}}' | python -I -S -B tools/preview_cline_balance.py
'{"anthropic-ratelimit-requests-remaining":"4","anthropic-ratelimit-tokens-remaining":"1000"}' | python -I -S -B tools/preview_anthropic_api_rates.py
python -B -S -c "import json; from tools.tests.test_google_quota_export import series; print(json.dumps(dict(timeSeries=[series(value='3')])))" | python -I -S -B tools/check_google_quota_export.py
python -B -m unittest discover -s tools/tests -p "test_*.py"
```

## Grok binary qualification

`check_grok_billing_protocol.py` qualifies an explicitly pinned Windows Grok binary
using synthetic credentials, an isolated profile and a loopback billing backend.
It checks `_x.ai/billing` rejection before backend access and whether auth/info
observes a synthetic owner switch within three seconds. It never exports a bearer
or sends a model/session request. The admitted xAI-issuer OIDC fixture must also acquire the loopback mock quota.
Exit zero requires the class and owner checks for all three auth cases;
a nonzero exit is a failed qualification, not a live-account result.

```powershell
python tools/check_grok_billing_protocol.py --binary <official-grok.exe> --sha256 <verified-sha256> --version <exact-version>
```

This manual development probe needs only Python's standard library and the
explicitly selected binary; neither is a new Cerith runtime dependency.
Version/hash verification and synthetic fixtures do not prove signed-in quota
semantics, renewal, persistence safety or safe termination during refresh.
