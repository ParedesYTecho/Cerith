# Claude Code: weekly report import

Checked 2026-12-13. This is a **manual, stale projection**, not a live reader.
The adapter and filter require a separate opt-in registration for
`claude-usage-report`. Neither starts Claude, calls the SDK, changes a hook
or reads a session. No account or real report was used in testing.

## Input and availability

The [TypeScript SDK assistant message](https://code.claude.com/docs/en/agent-sdk/typescript#sdkassistantmessage)
can carry an experimental structured `usage_report` for `/usage` from SDK
0.3.273 onward. It requires a claude.ai session with a recognized plan or
profile scope, outside usage-based billing. An API-key session, an
inference-only credential or an older SDK may not supply the field.
A text report alone is not an import. Do not copy tokens or parse transcripts.

The [SDKUsageReport contract](https://code.claude.com/docs/en/agent-sdk/typescript#sdkusagereport)
and the [versioned SDK evidence](CLAUDE_QUOTA_EVIDENCE.md) distinguish
plan meters from session costs and extra usage. Supply **only**
`usage_report.rate_limits` on stdin, not an assistant message or a complete
report. The [filter](../tools/project_claude_usage_report.py) accepts one
UTF-8 value up to 256 KiB. This synthetic example exercises its stdout
payload without reading any local Claude state:

```powershell
Get-Content -Raw tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json | python -I -S -B tools/project_claude_usage_report.py
python -B -m unittest tools.tests.test_project_claude_usage_report
```

The example keeps one explicitly scoped Fable row, 74.5% used. The shared
row has no reset and the surface is not a model. The fixture is **not** a
current sample; never re-date it. The output is only the sanitized payload,
not an import envelope. The filter does not write or activate anything.

## What the adapter accepts

- A `weekly_all` row has no scope. A `weekly_scoped` row must name only
  a model, with the exact public display name Opus, Sonnet, Fable or Haiku.
  These are **labels supplied for a meter**, not stable model IDs or a
  catalog. Never match a prefix, expand a family to versions or use the
  session model to fill gaps. Model + surface, surface-only, unrecognized
  labels, other meter kinds and extra usage do not enter this projection.
- A server percentage is **used**, 0 through 100. To preserve both endpoints
  in double-valued metrics, this import accepts up to 12 fractional decimal
  places, rejecting finer values instead of rounding. This is a local limit,
  not a claim about the API's precision. The
  [adapter](../src/Cerith.TelemetryService/Providers/AI/ClaudeUsageReport/ClaudeUsageReportProjection.cs)
  publishes its complement and reset in source order. A model can have
  allowance when the shared meter has none. Do not add, distribute or
  choose the active row as a replacement for another one. Spend and model
  availability are not quota. Two rows mapping to one series invalidate
  the sample, even if one has already reset.
- Missing and empty lists yield no numbers. A null reset omits the row.
  An offset-bearing reset is normalized to UTC with up to seven fractional
  digits. A reset outside the following seven days is not accepted as a
  future weekly reset. At reset, the pair disappears; no refill is assumed.
- Series use `Claude.UsageReport.Import.v1`, a local opaque scope and
  `ai.claude-usage-report.quota.weekly_<meter>.remaining` or `.reset`.
  Never reuse a scope across an owner change or combine it with status-line
  or API data. The scope is not an authenticated user ID.

## Why this is not live

There is no trustworthy account ID or server observation timestamp in the
report. The outer assistant-message timestamp is local generation time,
not proof of a quota check. Import only with an independent, known original
UTC observation from an authorized, non-replayed capture. Unknown time or
owner means **do not import**. Neither reset nor import time can stand in for
observation. Replaying a sample preserves its timestamp; the projection
rejects future observations and expires at 15 minutes or each reset, whichever
comes first. A caller could misdate a file, so a valid envelope cannot prove
freshness. Automatic collection, live parity and immutable model identity
remain unverified. For session rows, surfaces and extra spend, see the
[separate offline preview](CLAUDE_QUOTA_EVIDENCE.md).
