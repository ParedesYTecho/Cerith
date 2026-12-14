# Claude Code: cooperating SDK host, not a Desktop listener

**Test double only (2026-12-13).** No new grant, fallback, process, SDK
dependency or storage path. A program already controlling a permitted
Agent SDK query could read its own limits without submitting another prompt.
That does not give Cerith a passive subscription to Claude Desktop.

## Which signal?

| Existing source | What it can tell us |
| --- | --- |
| [Status line](https://code.claude.com/docs/en/statusline) | Independent 5h / 7d percentages used after an API response. A redraw need not be a new observation. Gateway spend is separate. |
| [Mod usage event (Claude Code v2.1.346)](https://github.com/anthropics/claude-code/blob/v2.1.346/mods/types/claude-code.d.ts#L17541-L17556) | `session.measure` and `$.session.usage()` report the same kinds from the last response: shared 5h / 7d and optional gateway spend. No per-model readings. No Cerith mod or account-bound transport is qualified. |
| [SDK rate-limit event](https://code.claude.com/docs/en/agent-sdk/python#ratelimitinfo) | A change on the host's own stream. Window, reset (Unix seconds) and utilization (**fraction**) are optional. A rejection is not a numeric balance. Neither a full snapshot nor a plugin hook. |
| [Structured report](https://code.claude.com/docs/en/agent-sdk/typescript#sdkusagereport) | A response to an existing `/usage` request. Weekly rows may be shared or scoped to models or surfaces. [Manual import](CLAUDE_REPORT_IMPORT.md) is not automatic. |
| Experimental control in a cooperating host | Explicit named weekly keys for Opus, Sonnet and OAuth apps in addition to shared windows. Utilization is a used **percentage**. No account binding or observation time in this subset. |
| [StopFailure](https://code.claude.com/docs/en/hooks#stopfailure), [CLI attach/logs](https://code.claude.com/docs/en/cli-reference), transcript and context usage | Failure category, interactive session or private content, not a quota feed. Session costs, token totals, context occupancy, model availability and extra spend cannot substitute for a plan meter. |

## Pinned contract and synthetic coverage

Checked [@anthropic-ai/claude-agent-sdk 0.3.346](https://registry.npmjs.org/@anthropic-ai%2fclaude-agent-sdk/0.3.346)
in memory against registry SHA-512 integrity. In `sdk.d.ts:3542–3561,4867–4999`
the experimental Query method is
`usage_EXPERIMENTAL_MAY_CHANGE_DO_NOT_RELY_ON_THIS_API_YET({skipBehaviors:true})`.
The corresponding `sdk.mjs` implementation sends `get_usage` with
`skip_behaviors: true`, avoiding the default scan of local transcripts. The full
response still includes private fields. Never forward the whole object.

The [double](../tests/Cerith.Telemetry.Tests/Providers/AI/ClaudeControl/ClaudeControlQuotaCandidate.cs)
requires one continuous, separately authorized owner/workspace grant. It asks for
the skip flag and accepts **only** a reduced response of at most 4 KiB:
`rate_limits_available` and `rate_limits`, with just `seven_day_opus`,
`seven_day_sonnet` and `seven_day_oauth_apps` when present. OAuth apps are not a
model. No session text or identifiers, dynamic labels, costs or tokens. The SDK
may not expose limits (including API-key, cloud or missing-profile-scope cases);
that differs from an unavailable answer, no rows or an exhausted window.

Only an explicit `utilization` in 0–100 with a future UTC `resets_at` ending
in Z (up to seven fractional digits) within a week yields a pair. The display
hint `utilization_precise` never overrides it. Use the same percentage validator
as the [manual route](CLAUDE_QUOTA_EVIDENCE.md) and compare model values against
that projection in [tests](../tests/Cerith.Telemetry.Tests/Providers/AI/ClaudeControl/ClaudeControlQuotaCandidateTests.cs).
Keep separate IDs and **Stale/Unknown** at local receipt; no promise of
freshness, no implied refill and no combined balance. The five-second wait
is for the cooperative double, not a guarantee of upstream cancellation.

## Why an empty input stream is not a passive read

- The pinned `sdk.d.ts:2025–2032,2507–2512,2546–2548,2563–2573,2616–2622`
  and `sdk.mjs` distinguish disabling transcripts (`persistSession:false`),
  user/project/local settings (`settingSources:[]`) and external MCP discovery
  (`strictMcpConfig:true`). Supplying no plugins or hook callbacks does not
  disable machine policy. None guarantees no startup writes or token refresh.
- `sdk.d.ts:3125–3139,3773–3787,11437–11454`: even a prewarmed process
  initializes configuration and authentication before a prompt. A waiting
  generator is not evidence that hooks, scheduled work or other side effects
  cannot run. Closing a query cannot undo them. `bridge.d.ts:100–107,250–266`
  describes a credentialed remote bridge, not a quota-only Desktop event tap.
- The [Agent SDK rules](https://code.claude.com/docs/en/agent-sdk/overview) and
  [credential policy](https://code.claude.com/docs/en/legal-and-compliance)
  do not authorize a new third-party subscription login or credential relay.
  A CLI installation alone proves neither SDK compatibility nor permission.
  No authorized host bridge, live refresh, revocation or account-switch
  evidence has been established. Do not start a query to poll this endpoint.
