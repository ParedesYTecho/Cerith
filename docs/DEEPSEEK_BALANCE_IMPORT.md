# DeepSeek API balance: a private, manual observation

**CER13Q-B, checked 2026-12-13.** This is money on the developer account,
not a chat subscription, an allowance, a number of tokens, or a model's
availability. The [official GET /user/balance contract](https://api-docs.deepseek.com/api/get-user-balance/)
reports a string `total_balance` for each currency. That figure already
includes the applicable grants and top-ups. Never add those figures again,
combine different currencies, convert them or turn the total into a percent.
The separate `is_available` flag is not an amount.

The optional [offline filter](../tools/project_deepseek_balance.py) accepts
one pre-sanitized UTF-8 sample (64 KiB maximum) on stdin. It reuses the
[API projection checks](API_BALANCE_PROJECTIONS.md). Only the supplied
currency and total can reach stdout. No endpoint, provider CLI or credential
is needed. No grant, file or observation timestamp is created by the filter.

## Synthetic example

From the repository root in PowerShell, with Python 3.12+:

```powershell
$sample = '{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"110.00","granted_balance":"10.00","topped_up_balance":"100.00"}]}'
$payload = $sample | python -B -S -m tools.project_deepseek_balance
if ($LASTEXITCODE -ne 0) { throw 'Balance rejected' }
```

The example reduces to the following native payload, not a full response
or a stored envelope:

```json
{"balance_infos":[{"currency":"CNY","total_balance":"110.00"}]}
```

| Exact MetricId | Native type | Unit |
| --- | --- | --- |
| `ai.deepseek-balance-import.balance.cny.total` | Decimal / balance | CNY |
| `ai.deepseek-balance-import.balance.usd.total` | Decimal / balance | USD |

One or two distinct currencies are required. Absence isn't zero. The amount
must be a plain signed or unsigned decimal string: at most 24 digits on
each side of the optional point, 28 digits in total. This conservative
limit avoids rounding. A malformed row, duplicate or unrecognized field
rejects the whole projection. No reset or time window is inferred.

## Privacy and integration boundary

`deepseek-balance-import` is a separate, off-by-default route. Follow the
[manual import workflow](QUOTA_IMPORT_COVERAGE.md) only on a build that
lists this exact option. Preview the reduced payload privately. It contains
the **actual amount**, unlike a subscription percentage. Keep it out of
screenshots, shell history, support logs and shared widgets. Never supply
a token, URL, account label, browser output or complete account record.

Use the original UTC capture time. The common reader rejects future or
expired imports (age at least 15 minutes). It does not authenticate the
owner. Publication is **Stale / Unknown**, source `DeepSeek.Balance.Import.v1`.
Enabling local history separately can retain the private amount beyond
that time. Disabling collection is not deletion. Currency-specific IDs
and opaque scopes separate observations; the display must not join them
into live statistics.

Synthetic tests exercise exact decimal values, row reordering, isolated
SQLite history and invalid inputs. No account or real balance was queried.

```powershell
python -B -m unittest tools.tests.test_project_deepseek_balance
dotnet test --project tests/Cerith.Telemetry.Tests/Cerith.Telemetry.Tests.csproj -c Release -- --filter "FullyQualifiedName~DeepSeekBalanceProjectionTests"
```
