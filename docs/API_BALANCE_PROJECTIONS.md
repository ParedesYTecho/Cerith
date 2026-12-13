# Offline API balance projections

`tools/preview_api_balances.py` validates **one synthetic, field-reduced sample**
on standard input. It has no access to a provider, produces no Cerith metrics,
and cannot tell whether an account is current. No installation or developer
credential is needed. Never paste an API key, identifier or raw response.
Use only these fields. Unknown keys, duplicates, malformed values or more than
64 KiB of input return a fixed error and exit 2. Amounts are emitted as decimal
strings. This is intentionally narrower than a live adapter.

## Contracts checked 2026-12-13

- **[DeepSeek, GET /user/balance](https://api-docs.deepseek.com/api/get-user-balance/)**:
  the API-funds flag is reported independently. Total, unexpired grant and
  top-up balances stay in the reported currency. No FX, addition, remaining
  requests, context length, or inference about the chat product.
- **[OpenRouter, GET /api/v1/credits](https://openrouter.ai/docs/api/api-reference/credits/get-remaining-credits)**:
  management access would be required for account purchases and usage. Neither
  field is the current key's remaining credit. Do not copy management keys into Cerith.
- **[OpenRouter, GET /api/v1/key](https://openrouter.ai/docs/api_reference/limits)**:
  the cap is key-specific; null limit **and** null remaining mean no key cap.
  That does not grant unlimited service. `usage` covers all time; don't subtract
  it from a periodic cap. `limit_reset` is a cadence, not a timestamp.
  Optional `effective_budget` is the provider's controlling budget in USD;
  keep scope, BYOK treatment, reported UTC reset and negative overrun. Exclude
  identifiers and never recompute the winner from a partial list.
  Optional `free_model_daily_requests` counts requests during the UTC day,
  not money or per-minute throughput. Missing optional objects are not zero.

## Reproduce from the repository root

```powershell
'{"is_available":true,"balance_infos":[{"currency":"CNY","total_balance":"6.75","granted_balance":"0.75","topped_up_balance":"6.00"}]}' | python -B tools/preview_api_balances.py deepseek
'{"data":{"total_credits":80,"total_usage":23.25}}' | python -B tools/preview_api_balances.py openrouter-credits
'{"data":{"limit":8,"limit_remaining":5,"limit_reset":"weekly","include_byok_in_limit":false,"usage":82}}' | python -B tools/preview_api_balances.py openrouter-key
python -B -m unittest tools.tests.test_preview_api_balances
```

[Fixtures and tests](../tools/tests/test_preview_api_balances.py) exercise
multi-currency values, free-model counts, stricter workspace caps, negative
budget remaining, scoped unlimited, schema drift and invalid input. A live
integration still needs an opt-in credential owner, stable identity for each
account/key/budget, bounded polling and same-scope comparison. The preview
does not use a clock: an old fixture stays historical even if its reset has passed.
