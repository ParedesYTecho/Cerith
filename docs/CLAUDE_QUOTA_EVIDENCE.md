# Claude subscriptions: which windows can we actually read?

Checked 2026-12-13. **[Optional local callback](CLAUDE_STATUSLINE_CALLBACK.md), manual status line and [weekly report](CLAUDE_REPORT_IMPORT.md) imports, plus offline previews.**
No account was sampled. None of these rows establishes model availability, a token
balance or continuous coverage. A model can have allowance left while a shared
limit blocks it. Do not sum windows, copy a shared percentage to each model or
turn a missing row into unlimited access.

## Reproduce without a login

From the repository root with Python 3.11+ (standard library only):

```powershell
Get-Content -Raw tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json | python -I -B tools/preview_claude_quota.py report
python -B -m unittest tools.tests.test_preview_claude_quota
```

The [fixture](../tests/Cerith.Telemetry.Tests/Fixtures/Claude/usage.synthetic.fixture.json)
has an invented weekly Fable meter at 25.5% remaining, a weekly shared meter
at 0%, and a surface at 100%. The 320 USD cents are **spend**, not credit left.
The [preview](../tools/preview_claude_quota.py) reads one projected JSON object
from stdin (64 KiB maximum). It never launches a client, contacts a provider,
loads a profile or writes a cache. Do not pipe raw assistant messages, session
files, status line envelopes or account data into it. Output describes a sample,
not a fresh observation. A reset in the past does not imply a refill.

## Manual Claude Code status line import

Use the [payload filter](../tools/project_claude_statusline.py) only with a
status line event you deliberately supply. This synthetic example is local:

```powershell
'{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1797168600}}}' | python -I -S -B tools/project_claude_statusline.py
python -B -m unittest tools.tests.test_project_claude_statusline
```

The filter reads **one** UTF-8 object (up to 256 KiB) on stdin, never installs
a hook and does not read files, call Claude or write settings. Its stdout is
only the `payload` for `claude-statusline`, not the complete import file. It
keeps only the two shared windows and their percentage used and reset. Do not
save or log the original status line: it may contain private session or path
information. Do not use a transcript or credentials.

The [native projection](../src/Cerith.TelemetryService/Providers/AI/ClaudeStatusline/ClaudeStatuslineProjection.cs)
requires the separate opt-in importer, original UTC observation time and an
opaque scope. Use the actual observation, never the redraw or import time.
If unknown, do not import. This example at 2026-12-13T11:00:00Z represents
**76.5% remaining** until 13:30 UTC, not a current reading. The 7d window is
absent. Rereading a file cannot prove a refill. Each window must include
both fields, with a reset no later than its length after observation. A
passed reset removes that pair. The importer may expire the entire sample
sooner. Values are always **Stale** and identified as imports, not verified
live account state. An opaque scope separates series; it does not prove
account ownership. Never reuse one across account switches.

Both this projection and the [weekly report](CLAUDE_REPORT_IMPORT.md) accept
percentages with up to 12 fractional decimal places. They normalize trailing
zeros before subtraction, rejecting excess precision rather than turning a
nonzero remainder into an empty window or showing more than 100%.

## Four inputs: percentages, fractions and separate spend

| Preview input | First-party evidence and interpretation |
| --- | --- |
| `report`: only `usage_report.rate_limits` from an existing `/usage` result | [SDKUsageReport](https://code.claude.com/docs/en/agent-sdk/typescript#sdkusagereport), experimental since TypeScript SDK 0.3.273. `limits[].percent` is used percentage, reset is ISO 8601. A null array means no reportable rows; an empty array means the server reported none. Preserve order and distinguish `session`, `weekly_all`, `weekly_scoped` by kind, not text. The latter can name a model **or a surface**. No fixed duration inferred for `session`. `is_active` selects a headline, not model availability. `extra_usage` contains spend and cap in minor currency units, not a balance. No personal cap does not imply unlimited team spend. |
| `control`: only `rate_limits_available` and `rate_limits` | [Official TypeScript package 0.3.346](https://registry.npmjs.org/@anthropic-ai%2fclaude-agent-sdk/0.3.346), SHA-512 integrity verified against registry metadata. In `sdk.d.ts` lines 3542–3561 and 4867–4993, experimental `get_usage` names 5h, 7d, weekly OAuth apps, Opus and Sonnet. `utilization` is used percent; `utilization_precise` is display-only, not an enforcement signal. Resets are ISO 8601. False availability differs from true with null data. `model_scoped` may be absent due to filtering or cache. The preview counts omitted entries if present and uses the report path above for labeled rows with an explicit percent contract. |
| `statusline`: only `rate_limits` | [Claude Code status line](https://code.claude.com/docs/en/statusline) supplies independent `five_hour` and `seven_day` used percentages and Unix-second resets after a response. Not the context window or gateway spend (which may exceed 100%). [2.1.80 introduced the fields](https://github.com/anthropics/claude-code/blob/2c55fe5e315d38e9e8c85c6858621949471dbddf/CHANGELOG.md#L11029); [2.1.243 fixed idle reset display](https://github.com/anthropics/claude-code/blob/2c55fe5e315d38e9e8c85c6858621949471dbddf/CHANGELOG.md#L7650). The [2.1.251 addition](https://github.com/anthropics/claude-code/blob/2c55fe5e315d38e9e8c85c6858621949471dbddf/CHANGELOG.md#L7383) was gateway spend. |
| `event`: only the wire `rate_limit_info` object | [Python SDK 0.2.192 types](https://github.com/anthropics/claude-agent-sdk-python/blob/fbab8c5abe4a66b2059db7210ac15158f542d6b6/src/claude_agent_sdk/types.py#L2042-L2086), [wire parser](https://github.com/anthropics/claude-agent-sdk-python/blob/fbab8c5abe4a66b2059db7210ac15158f542d6b6/src/claude_agent_sdk/_internal/message_parser.py#L362-L379) and [fixture](https://github.com/anthropics/claude-agent-sdk-python/blob/fbab8c5abe4a66b2059db7210ac15158f542d6b6/tests/test_message_parser.py#L1007-L1027). A transition may report one `rateLimitType` (5h, 7d, weekly Opus or Sonnet). Optional `utilization` is a **fraction**, `resetsAt` Unix seconds. Event status and overage status stay separate. A rejection alone supplies no numeric value. Overage, unnamed or unknown buckets cannot be assigned to a model. |

The preview retains exact public family labels Fable, Opus, Sonnet and Haiku
only if supplied. It replaces other labels and surface names, never coalesces
redacted rows and emits spend only for whole minor units of USD, EUR or GBP.
Unrecognized report meters fail closed. These labels are not a list of plans
or a promise that a specific product exposes those buckets.

## What to compare, and why collection stays off

- Use [Settings > Usage](https://support.claude.com/en/articles/12429409-manage-usage-credits-for-paid-claude-plans)
  and [the interactive /usage view](https://code.claude.com/docs/en/commands) for the same signed-in plan, organization and instant. A verified Ultra account can lack the 5h meter. Max and Ultra can have a separate weekly Fable limit.
  [Shared seat limits and model-specific denials](https://code.claude.com/docs/en/costs) are different.
  [Auth status](https://code.claude.com/docs/en/cli-reference) reports login, not quota. No headless inference probe.
- [T3 Code](https://github.com/pingdotgg/t3code/blob/5e0bf72c0bf3218455d1d5ca92d733eba3b88489/apps/server/src/provider/claudeUsageLimits.ts#L166-L224)
  already has a client session and combines events with the control response.
  Its mapping of dynamic labels is not proof of account or model identity.
  [Prior monitor research](AI_QUOTA_REFERENCE_MATRIX.md#claude--documented-observation-versus-external-endpoint)
  and the old OAuth prototype do not grant permission to reuse a bearer.
  [Anthropic's credential rules](https://code.claude.com/docs/en/legal-and-compliance)
  preclude collecting or intermediating Claude.ai session credentials. No cookie scraping, token reads or direct private usage endpoint.
- [API rate headers](https://platform.claude.com/docs/en/api/rate-limits) describe request/token throughput.
  [Organization analytics](https://platform.claude.com/docs/en/manage-claude/analytics-api),
  [usage and costs](https://platform.claude.com/docs/en/manage-claude/usage-cost-api) and
  [Claude Code OpenTelemetry](https://code.claude.com/docs/en/monitoring-usage)
  concern activity, spend or estimates, not personal subscription allowance.
  A [StopFailure hook](https://code.claude.com/docs/en/hooks) can signal rejection, not a running balance.

**Verified account integration gate:** a cooperating SDK host could project only the
structured report or use
`skipBehaviors: true` on a permitted control query to avoid scanning transcripts.
No such bridge is installed. Require trusted producer and owner/workspace binding,
original observation time, expiry and reset invalidation, re-login/switch tests,
revocation without retained samples and same-window live comparison first.
A session ID, display label, login check or repeated status redraw does not
prove owner or freshness. Do not publish these as live account readings.
