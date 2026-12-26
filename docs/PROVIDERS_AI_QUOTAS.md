# AI Quota Provider Strategy

## Critical decision

The old WidgetOSD quota implementation is **not trusted and must not be ported**.

Cerith quota providers are implemented cleanly from zero.

Broader AI activity/token/cost telemetry is specified separately in `AI_TELEMETRY.md`. Quota remains a distinct semantic contract even when the same external reference application displays both.

D-024 expands M3 beyond the original post-Codex sequential plan. The current reference target is the 17-provider usage-limit catalog recorded in `AI_TELEMETRY.md`; every provider still requires source/identity/semantics validation before its metrics are accepted.

Default setup policy: first reuse a safe existing official local authorization when possible. If that cannot provide the desired quota, one explicit provider setup/authorization is acceptable. Once configured, ordinary Cerith restarts must not require repeated setup. Credential/refresh ownership remains provider-specific and must be documented; silent renewal is acceptable only when Cerith legitimately owns renewable authorization or an official client owns and maintains the session.

This broader policy does **not** retroactively change CER-M3-002 Codex: its accepted production path remains read-only and non-renewing. A provider-specific reconnect after genuine expiration/revocation is different from asking the user to repeat configuration on every Cerith startup.

### Dedicated Windows credentials

[OpenRouter free models](OPENROUTER_DAILY.md) reads just the reported daily
free-model request allowance. It is not a credit or a model-availability check.
The [Mistral API and Vibe Code](MISTRAL_BILLING.md) organization budget reader
uses a separate grant, credential, header and endpoint. Neither enables the other.

### Claude Code and Antigravity CLI

An AI card asks the signed-in client by itself while it is on screen, and **Refresh** asks at once; see
[Claude Code](CLAUDE_STATUSLINE_CALLBACK.md#refresh-on-request),
[Antigravity](ANTIGRAVITY_STATUSLINE_IMPORT.md#refresh-on-request) and D-045. No long run with real accounts has
checked this. The status line is a second, optional way in.

The optional [Claude Code callback](CLAUDE_STATUSLINE_CALLBACK.md) accepts
shared 5h and 7d windows after separate setup. It timestamps receipt, not
an authenticated account check. The callback itself never polls Claude or reads import files.
The [Antigravity callback](ANTIGRAVITY_STATUSLINE_IMPORT.md#passive-callback-boundary)
uses another endpoint and grant for explicit CLI group buckets, not desktop
or account polling. An existing import or retired RPC grant enables neither.

### Manual observations are separate from account checks

See [manual import coverage](QUOTA_IMPORT_COVERAGE.md) for the exact grants,
source versions, supported fields, filters and widget IDs. Claude shared
windows and explicitly scoped weekly reports have separate sources. So do
Antigravity CLI and status line groups. Muse and Kimi report consumption;
DeepSeek reports money by currency, not an allowance. Do not combine
overlapping meters. These routes never use account credentials and do not
satisfy the live comparison gate. A missing, rejected or expired observation
is not a zero, an inferred refill or permission to try a different transport.

### Validation outcomes

Provider coverage is independent of the validation host's subscriptions. Claude remains a required subscription-quota target: a compatible signed-in subscriber must be eligible for discovery/acquisition even when the development host has no subscription or token. Missing local authorization yields a truthful valueless state on that host, not a global provider disablement or proof that the source is unusable elsewhere. Same-account live comparison may need another compatible host; deterministic coverage must still exercise valid subscriber acquisition, absent credentials, expired credentials and owner transitions. This requirement does not waive the provider's source, identity or credential-ownership gates.

Keep live access, implementation evidence and human action as separate outcomes. `LIVE_VERIFIED` requires a real Cerith acquisition compared with the official product for the same compatible account/workspace. `LIVE_NOT_AVAILABLE_ON_THIS_HOST` applies only after relevant safe local, CLI and browser routes are exhausted and the missing compatible host session is the remaining comparison barrier; it says nothing about accounts elsewhere and does not establish credential renewal. Synthetic tests, manually rewritten credentials and RPC-schema observations do not prove live equality or silent future startup. `EVIDENCE_BLOCKED` is for unresolved implementation-critical route, product, scope, auth/renewal, units, reset or source-authority questions; do not use it to disguise absent host access. `HUMAN_GATE_PENDING` requires a plausible compatible session and a specific irreducible user action such as MFA or consent. Do not create accounts, spend paid quota/credits, trigger artificial inference, or mutate credentials/security settings solely to obtain validation evidence.

## Reference hierarchy

For each provider compare:

1. official documented API/UI/CLI behavior when available;
2. official local application/CLI structured sources;
3. CodexBar;
4. OpenUsage;
5. TokenTracker;
6. other active open-source implementations;
7. our own sanitized live fixtures and observations.

Reference projects are evidence and implementation research, not unquestioned truth.

## Provider result contract

Every provider must make available:

```text
provider_id
account_identity_hash
source
auth_source
observed_at
metric_kind
window
reset_at
state
confidence
error_code
error_detail
```

Never persist raw credentials.

### CER-M3-001 contract audit

This subsection records the **historical CER-M3-001 contract audit** before provider implementation. It is a documentary acquisition/normalization contract, not an existing DTO or a reason to change Core/IPC. Evidence and upstream revisions live in [AI_QUOTA_REFERENCE_MATRIX.md](AI_QUOTA_REFERENCE_MATRIX.md). At the time of that audit no AI provider was implemented; CER-M3-002 subsequently implemented Codex, and D-024 now governs future expansion.

The original fields are necessary but insufficient to distinguish multiple quota buckets, units and cache policy. Define them as follows and add only the four metadata entries below:

| Field | Meaning / constraint |
| --- | --- |
| `provider_id` | Stable provider name; never an account or model identity. |
| `account_identity_hash` | Private installation-scoped pseudonym of provider + authenticated user + selected workspace/organization. Not an email hash, token hash, installation path or public identifier. Unknown identity cannot reuse another account's cache. |
| `source` | Versioned adapter/source label and evidence class (documented, official-observed, external, local observation). No URL query, account identifier or credentials in public snapshot Source. |
| `auth_source` | Mechanism only, e.g. official CLI file, OS credential store, official app local RPC; never credential content or personal path. |
| `observed_at` | UTC time at which this response was acquired; a source event uses its event timestamp. Republishing cache preserves the original timestamp. Not reset time or cache-load time. |
| `metric_kind` | Distinguishes quota, balance, credits, subscription and activity. Explicit unlimited applies only to the dimension the source actually declares unlimited. |
| `window` | Original slot/key plus reported duration and model/group scope when supplied. Unknown duration/rolling-vs-fixed stays unknown. Never infer five hours or seven days from primary/secondary alone. |
| `reset_at` | Optional authoritative source timestamp, converted to DateTimeOffset preserving the instant. Never synthesize it from duration, billing date or local midnight. |
| `state` / `confidence` | Exactly the existing MetricSnapshot rules in [METRICS.md](METRICS.md). Measured means directly reported or exact unit/complement normalization of reported data; it does not certify upstream accuracy or endpoint stability. Missing values have Unknown confidence. |
| `error_code` | Short allowlisted code; no server body or exception text. |
| `error_detail` | Optional fixed, sanitized local diagnostic category. Not sent in v1 IPC; never a raw provider message. |
| **`value` / `unit` (added)** | Typed normalized value and explicit unit; bounded remaining quota percent is 0–100, fraction is 0–1, credits are not assumed USD. A source spend-overrun ratio may exceed 100 and must remain a separate semantic metric, not be clamped into remaining quota. Null is absence, never zero. |
| **`limit_id` (added)** | Source quota bucket/metered feature, separate from provider and window. Missing is unknown; additional buckets must not overwrite the ordinary Codex bucket. |
| **`fresh_until` / `expires_at` (added)** | Local policy timestamps: when a cached value becomes stale and when it becomes unusable. They do not change observed_at or source reset. |

The additions are two field pairs and two individual fields; they specify metadata only. Core snapshots already carry value, timestamp, state, confidence and source. Reset/duration can be separate MetricIds without a new wire protocol. Account/auth/bucket/cache metadata remains acquisition-internal for this first slice.

Identity strategy: HMAC-SHA-256 over a length-delimited tuple `(provider, stable user subject, selected account/workspace)` with an installation key protected by Windows credential facilities. Keep the pseudonym out of ordinary logs/history/IPC; normalized cache is in-memory only for CER-M3-002. Reinstallation/key rotation invalidates continuity. Use only the minimum subject/workspace claims in memory; decoding an official local token is identity partitioning, not independent signature validation or permission to contact arbitrary URLs. Compare response account and user identifiers when present and reread the auth owner before publication; mismatches/unknown ownership discard the response. If a source cannot supply a stable identity, no cross-session cache is allowed. Never hash the access/refresh token as account identity: rotation is not account switching.

Provider disposal cancels in-flight polling/publication and clears cached quota values and auth references; no normalized cache is written to disk.

## Semantic distinctions

Never merge:

```text
quota
balance
credits
subscription
activity
unlimited
```

Examples:

- `$8.43 balance` is not `84.3% quota`;
- “Pro active” is not a usage percentage;
- message count is not necessarily rate-limit usage.

## Initial provider priority

### P0

- Claude
- Codex
- Antigravity

### P1

- GitHub Copilot
- Cursor
- Grok

### P2

- Gemini CLI if independently measurable
- OpenRouter
- Kimi
- other balance providers

## Conformance tests

Every quota provider must prove:

```text
absent values are never invented
remaining values stay in valid range
used/remaining are coherent
source reset timestamp is preserved
401/403 do not become 0%
timeouts do not fabricate values
stale cache exposes age
account change invalidates incompatible cache
source is identified
quota/balance/activity remain distinct
```

## Golden fixtures

```text
tests/Cerith.Telemetry.Tests/Fixtures/
  Claude/
  Codex/
  Antigravity/
  ...
```

Fixtures should be sanitized and include:

```text
origin
date
sanitization notes
expected normalized metrics
```

## Cross-validation

During provider development compare:

```text
Official UI/source
CodexBar
OpenUsage
Cerith
```

A mismatch is investigated.

Never average disagreeing sources.

## Cache rule

Cache identity includes:

```text
provider
account identity
metric window
source
observed_at
TTL
```

Account/source changes invalidate incompatible cache.

## CER-M3-002 — Codex first vertical slice (DONE; merged via PR #43)

D-023 selects a single read-only acquisition lifecycle in TelemetryService for the ordinary ChatGPT-backed Codex bucket. Use `GET https://chatgpt.com/backend-api/wham/usage`, an **official-client-observed, undocumented backend endpoint**, with the existing official local access token and selected account header held only in memory. The public official app-server schema is the semantic cross-check, not a production dependency on this chat's tools. The choice and rejected alternatives are substantiated in the reference matrix.

Initial capability is standard ChatGPT file auth under the effective official `CODEX_HOME`; no scan of other users, WSL profiles, browser cookies or backups. Bound the file read and response to 1 MiB. Read only the saved access token, selected account and minimum subject/routing claims. Read-only means no login, refresh, logout, reset-credit consumption, auth writes or copied auth directories. Expired/rejected credentials require the official client to repair its own session. Keyring-only/ephemeral auth, missing identity and nonstandard/region-restricted/FedRAMP routing are explicit unsupported capabilities until separately validated; do not force a credential-store migration or send such accounts to the standard host. Disable redirects and arbitrary configured endpoint overrides. Use TLS and a fixed source host. These limits are intentional, not universal provider support claims.

The [Codex rust-v0.177.4 identity claims](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/login/src/token_data.rs#L103-L114) and [routing check](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/login/src/auth/manager.rs#L718-L728) distinguish a FedRAMP workspace from an ordinary account. Before any usage request, Cerith rejects a true `chatgpt_account_is_fedramp` claim as `route_unsupported`. Absent follows the upstream default (false); malformed values or duplicate properties in the identity claims or auth envelope fail closed. No alternate host is attempted. Synthetic transport tests cover zero requests, diagnostic redaction and invalidation during a routing switch. No live restricted workspace was probed.

The built-in [model base](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/model-provider-info/src/lib.rs#L591-L596) does not select the [ChatGPT account backend](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor/backend_client.rs#L21-L39). Cerith accepts one bare root `openai_base_url` with a simple quoted HTTPS or loopback HTTP address, without credentials, query or fragment. It never uses that address for quota. An explicit root `model_provider = "openai"` names the same [reserved default provider](https://developers.openai.com/codex/config-reference/#model_provider) as an omitted selector. Only this literal is accepted, once; custom providers and ambiguous routing still fail closed. A configured [provider usage route](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor.rs#L1241-L1267), account override, managed configuration, profile, environment redirect or [credential broker](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/core/src/config/network_config.rs#L94-L111) does not qualify for this exception. The figures describe the selected ChatGPT account's ordinary Codex quota, not a model gateway or a specific thread. Identical windows alone do not prove account identity.

An explicit [runtime authentication mode](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/runtime-agent-instance/src/auth.rs#L111-L129) may require an assertion instead of, or alongside, a bearer token. Cerith does not emulate it. Before file authentication, it also checks the 64-bit [Windows requirements policy](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/config/src/loader/mod.rs#L897-L909). A `RequirementsPath` entry or an unreadable policy prevents the request. Its value and the file it names are not read.

### Minimum MetricIds

`primary` and `secondary` refer to the source slots **of the ordinary Codex bucket**, never all models or every ChatGPT feature. The raw top-level rate_limit is bound to the ordinary `codex` bucket by the pinned official client mapping, not by guessing a missing field; additional_rate_limits use their own metered feature. No fixed session/week naming or dynamically imported external metric ID. A source duration change changes the window identity, invalidates prior cached family values and is visible through the duration metric.

| MetricId | Value kind / unit / semantic type | Meaning and exact input |
| --- | --- | --- |
| `ai.codex.quota.primary.remaining` | double / % / quota_remaining | `100 - rate_limit.primary_window.used_percent`. The HTTP parser requires the source and its complement to be exact in .NET Decimal, then sends the nearest Double. If a partial balance would become 0 or 100, this percentage is unavailable; reset and sibling readings remain independent. |
| `ai.codex.quota.secondary.remaining` | double / % / quota_remaining | Same complement of `secondary_window.used_percent`. |
| `ai.codex.quota.primary.reset` | DateTimeOffset / no unit / timestamp | `primary_window.reset_at`, Unix **seconds**, UTC instant. |
| `ai.codex.quota.secondary.reset` | DateTimeOffset / no unit / timestamp | Corresponding secondary reset. |
| `ai.codex.quota.primary.duration` | TimeSpan / no unit / duration | Positive integral `primary_window.limit_window_seconds`. No minutes default. |
| `ai.codex.quota.secondary.duration` | TimeSpan / no unit / duration | Corresponding secondary duration. |
| `ai.codex.quota.ordinary_usage_allowed` | Boolean / no unit / quota_source_flag | `rate_limit.allowed` with both matching account and user. No duration or percentage. |
| `ai.codex.quota.banked_resets.available` | Int64 / no unit / count | `rate_limit_reset_credits.available_count` with both matching account and user. Not spendable credits. |

All eight use snapshot Source `Codex.Usage.ReadOnly.v1`; measured valid fields are Fresh/Measured. A verified source percentage is sufficient for its complement; an absolute token/message denominator is neither provided nor invented. Zero remaining is real exhaustion, not Error. No numeric clamping, no slot swapping, no fallback 300/10080 minutes, no extrapolation of consumption. Optional fields are independent: absent reset/duration is Unavailable/Unknown for that metric, while a valid percentage can remain Fresh. A malformed supplied field is Error/Unknown for that metric. An absent window makes its family Unavailable/Unknown. Invalid container/schema makes affected families Error/schema_invalid. Duplicate JSON properties anywhere in the Codex response or malformed Unicode in a decoded identity invalidate all Codex metrics with `schema_invalid`, evict cached values and leave the next scheduled poll available for recovery. Invalid percent is Error/invalid_quota; invalid timestamp or duration uses invalid_reset / invalid_duration. Do not reuse a previous field to fill a missing field in a newly successful response.

Reset is a reported future boundary, not proof of a sliding-window algorithm, local midnight or an automatic refill. A supplied valid reset already elapsed at acquisition makes that window family Unavailable/reset_elapsed pending a new valid observation. Crossing reset invalidates cached family values; never publish an assumed 100%. If reset_after_seconds disagrees with reset_at, preserve reset_at and flag source_disagreement; do not silently reconstruct it from the countdown. The implementation allows only request round-trip duration plus one second for countdown quantization; larger disagreement remains flagged for investigation, never averaged.

A malformed reset_after_seconds does not replace or erase a valid reset_at; the reset metric retains that expiry boundary and reports invalid_reset_after.

`plan_type` is subscription metadata; credits.has_credits, credits.balance and credits.unlimited concern credits only. Additional metered buckets, spend controls, usage activity and individual reset details are recorded as out-of-slice capabilities, not exported as window metrics. Remaining percentage alone does **not** promise a request can run: `rate_limit.allowed`, `limit_reached`, spend-control restrictions and additional limits can block usage. This slice is informational quota telemetry, not admission control. In particular credits.unlimited cannot yield quota Unlimited.

### Account permission and scope (CER13Q, 2026-12-13)

The [official rust-v0.177.4 usage reader](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/backend-client/src/client/rate_limit_resets.rs#L22-L81) maps the ordinary flag directly. The [app-server account gate](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor.rs#L1322-L1349) checks active account and user again. Cerith uses the same opted-in GET, owner recheck and opaque history scope as the windows. Older responses missing either identity can still supply windows, not the flag. Missing/null is Unavailable, a non-Boolean is Error, and an identity mismatch invalidates the response. A stated false can coexist with positive remaining. Neither a reset nor a percentage restores permission. Crossing either reset evicts the cached flag; a fresh reading is required. This is the provider's report about ordinary included use, not a model entitlement or a guarantee of inference. Only the windows have the original live comparison below; the flag is source-checked with synthetic transport, SQLite and IPC, not live-verified.

The [raw summary](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/backend-client/src/types.rs#L20-L28) can arrive on the same usage response even without ordinary windows. Cerith accepts only its nonnegative Int64 count, never [the number of optional detail rows](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/schema/typescript/v2/RateLimitResetCreditsSummary.ts#L6-L14). A reported zero is real. Missing/null, including absent identity, is Unavailable; malformed summary/count is Error. The count follows the same owner, freshness and age limits but has no quota duration and does not change just because a window resets. No extra GET, redemption, credit ID, purchase or inferred expiry. Synthetic only; offer eligibility, effective scope and expiration still require the same account's usage screen.

[OpenAI distinguishes automatic, banked and paid resets](https://help.openai.com/en/articles/20001498-how-resets-work-in-codex). Automatic grants apply to selected limits, whereas a banked reset is saved until redeemed or expired. Coverage varies: the cited full reset covers Go monthly, Plus and Business Standard 5-hour and weekly, and Pro 100/200/500 weekly as of this check. Already-full windows need not restart. Never infer a grant, redemption, plan or future reset from a percentage change.

| Other route | Evidence and boundary |
| --- | --- |
| App-server / CLI | [Account RPCs](https://developers.openai.com/codex/app-server/) separate `account/rateLimits/read` and updates from `account/usage/read` activity. The [client mapping](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/backend-client/src/client.rs#L704-L775) keeps the ordinary bucket separate from metered features. Use raw seconds, not assumed weekly/5h slots or rounded protocol minutes. Do not copy model aliases or arbitrary group names into history. The app-server can refresh auth, so it remains a comparison route, not a passive fallback. |
| SDK and platform | [TypeScript turn usage](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/sdk/typescript/src/events.ts#L20-L37) and [Python results](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/sdk/python/README.md#L20-L29) report token activity. API [rate-limit headers](https://developers.openai.com/api/docs/guides/rate-limits/) and [organization usage](https://developers.openai.com/api/reference/resources/admin/subresources/organization/subresources/usage) are not ChatGPT subscription balances. Do not run turns to test quota. |
| Work, ChatGPT and Codex | [OpenAI's shared allowance rollout](https://help.openai.com/en/articles/20001625-understanding-chatgpt-and-codex-usage-limits) covers Plus, Pro and Business, excluding Instant. [Plan-specific guidance](https://help.openai.com/en/articles/11369540-using-codex-with-your-chatgpt-plan) distinguishes workspace controls, extra credits and shared usage. Verify in Settings → Usage or CLI `/status` for the same workspace. No assumption of rollout per account, per-model balance, additive buckets or automatic browser access. |
| Credits and spend controls | [Credit balance](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/schema/typescript/v2/CreditsSnapshot.ts) is nullable text. [Member spend caps](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/schema/typescript/v2/SpendControlLimitSnapshot.ts) require their own units; unlimited can carry a compatibility percentage. Neither is mapped to remaining. No validated same-workspace live comparison for these separate signals. |

### Refresh, state and cache policy

On a connected but silent pipe, the widget enforces the same observation-age bounds for the ordinary primary and secondary remaining percentages. At two minutes it labels the last observation stale; at fifteen minutes it no longer shows a value. A repeated receipt does not renew either deadline. A standalone percentage frame carries no reset timestamp; earlier reset or owner invalidation still requires the collector notification.

A received withdrawal clears the percentage immediately, even if its timestamp is now in the future (for example, if it was queued before a backward UTC correction). The widget keeps only a timestamp fence for that connection: a replacement must postdate the last accepted reading and any withdrawal that was not future-dated when received. A future-dated withdrawal cannot advance the fence. A new measured reading can therefore appear before UTC catches up with that withdrawal, but not until its timestamp is strictly beyond the fence and no later than current UTC. Reconnecting starts a new fence.

The collector serializes publications and clears invalidated readings from its cache. The pipe preserves the order of the frames it delivers. The widget's check is for this stream, not a replay guarantee for forged timestamps. This is display-side protection, not polling or a new quota reading. The local pipe tests use a virtual clock and no account.

These are Cerith design defaults, **not upstream polling guarantees**. One request feeds all metrics. Poll once per 60 seconds while enabled; deadline 10 seconds; no immediate retry loop. Record successful acquisition time once for the response. Freshness TTL 120 seconds; hard expiry 15 minutes or known reset, whichever comes first. Both are measured from original acquisition. Use monotonic elapsed time for cadence/TTL/deadline; retain UTC observed_at/reset_at for source instants and age display. Test wall-clock jumps and conservatively invalidate if a clock correction makes reset/age uncertain. Cache key includes provider, private identity, source version, ordinary bucket, slot and reported duration. Only normalized in-memory values are cached; no raw payload, token or private identity is persisted.

| Outcome | Publication and recovery |
| --- | --- |
| Fresh valid response | Publish each valid field Fresh/Measured; evict cached fields replaced by missing/invalid data and publish their truthful valueless state. A later timeout cannot resurrect the older evicted field. |
| Offline, timeout, HTTP 5xx | With eligible same-owner cache, immediately Stale/Measured with original observed_at and sanitized offline / timeout / upstream_unavailable code. Otherwise Unavailable for known offline, Error for timeout/5xx. |
| Age >= 120 seconds | Stale/Measured even before another response; age must remain inspectable. |
| Age >= 15 minutes or reset crossed | Valueless Unavailable/cache_expired or reset_elapsed; no refill assumption. |
| HTTP 401/403 | Immediately discard account cache and publish valueless Error/auth_required or auth_forbidden. Suspend requests until official credentials change or explicit user retry; do not rotate tokens or try another account. |
| HTTP 429 | Eligible cache becomes Stale/rate_limited; otherwise Error/rate_limited. Honor valid Retry-After (seconds or HTTP date). Without it use 60, 120, 240… seconds capped at 15 minutes with bounded jitter. A server delay longer than that cap is still respected. The endpoint deadline and backoff survive token rotation, transient credential loss and owner changes within a running provider. An obsolete request can extend the deadline without publishing its result. Restart clears this in-memory deadline. |
| Other HTTP failure / redirects / oversized response | Valueless Error/http_failure, redirect_rejected or response_too_large. No raw body logging or alternate-host credential forwarding. |
| Schema/invalid data | Affected metrics Error; no stale masking of a successful but invalid response. Other valid independent fields remain valid. |
| Owner/workspace/source change or removal | Clear all prior families immediately, cancel obsolete request, discard late response; publish new-owner Unavailable until success. Same-owner token rotation rereads the credential without claiming a new account. |
| Disabled/shutdown | Stopped/Unknown without values; clear in-memory cache. |

MetricBus v1 has bounded subscriber queues but no retract or acknowledgement. A snapshot accepted into a queue before the provider observes an account change can still be read afterward; it is a pre-transition publication. A blocked publication and any in-flight response are canceled after the change is observed, and no old-owner result is queued afterward. Consumers that require a hard account boundary must reset their subscription when the selected owner changes.

Errors/backoff are acquisition policy, not widget polling. Do not claim durable account metadata already exists on the v1 wire. WidgetHost continues to depend only on MetricId.

### Tests required before implementation acceptance

Create hand-built sanitized fixtures with origin URL/revision, capture date, synthetic identities and sanitization notes. No live account percentage, identifier, token, email, header or raw payload enters Git. Required cases:

- Typical two-window response; primary-only weekly duration; secondary-only; neither; swapped/unknown durations; additional metered bucket with different limits; supported ordinary bucket isolated from model buckets.
- Null/missing individual fields and containers; zero/100 used; decimals; negative/>100/NaN/infinite/text used; invalid or overflowing Unix seconds/duration; unknown additive fields; invalid JSON and oversized response.
- Epoch seconds versus milliseconds, UTC conversion, missing reset, already elapsed reset, boundary crossing and countdown disagreement. No computed midnight/refill; reset is preserved exactly.
- Credits-only, credits unlimited, plan-only, activity-only and denied allowed flag alongside positive remaining: none becomes numeric quota/unlimited or evidence that requests are admitted.
- Normalization + descriptor/state conformance through the existing MetricRegistry/MetricBus/Named Pipe tests; widgets subscribe by ID, including the independent Boolean flag. Exact complement is coherent and all absence/error states are valueless/Unknown.
- Controllable-time tests for 60-second cadence, 120-second Fresh/Stale boundary, 15-minute expiry, known reset expiry, forward/backward clock jumps, offline with/without cache, recovery, valid→missing/invalid→timeout without resurrection, no fabricated observation time and no disk cache.
- Fake transport/credential input tests for 401/403 suppression, no refresh/login/auth writes, timeout cancellation, 429 Retry-After/backoff, TLS host/redirect restriction, response bound and no secret-bearing diagnostics. A harness recording requests must prove only the permitted GET occurs.
- Account A→B, workspace change, auth removal, same-owner token rotation, owner change while request is in flight, response/local identity disagreement and late completions; no A value may reach B's subscription or cache. Scope/source/duration changes invalidate incompatible families.
- Source disagreement is a failure to investigate, not a tolerance that averages two percentages. Fixtures exercise percentage/reset/identity disagreement with explicit sanitized outcome.

Automated conformance and live validation for CER-M3-002 are complete. The same-account/workspace near-simultaneous official usage-UI comparison remains required and was completed. The second live implementation-level corroboration was a bounded, read-only terminal call to the already-installed official Codex app-server `account/rateLimits/read`, compared with one Cerith acquisition for the same selected account. The official UI and app-server matched the reported ordinary-window duration, used/remaining direction (within documented display/integer rounding) and `reset_at`. The `reset_after_seconds` versus `reset_at` disagreement remains visible as `source_disagreement`; do not average values or silently choose a side.

The current Gengchou, TokenTracker and AI Limits public Codex implementations were inspected as separate codebases. Each, and the official app-server path, ultimately reads the same `/wham/usage` upstream; none is an independent upstream oracle. No third-party quota-monitor software needs to be installed or run merely to repeat that same upstream read when an already-installed official terminal surface can safely provide equivalent implementation-level corroboration. This approach and exception are specific to CER-M3-002 and do not change future Claude or Antigravity acceptance gates. Keep all disagreements and their provenance explicit. Record only sanitized timestamps/version and comparison evidence. Source or identity mismatch blocks acceptance until explained. Never generate paid workload, consume reset credits or refresh credentials on Cerith's behalf. A screenshot containing private data is not a fixture. The M3-001 HTTP 200 probe establishes access/shape on one Windows host only; it does not satisfy this live cross-validation gate or validate all plans/auth modes.

## CER-M3-004 — Cursor first integration wave

Cursor FINAL PASS commit 24ca7027e204fb1361cb79f573ddf132c9490994 and Antigravity FINAL PASS 8889e4b34da1445c2bafe08093c11dc8c63fd1e3 are preserved in the staging history; no canonical-main merge. The provider uses fixed HTTPS routes observed in Cursor client behavior, without a public API stability guarantee: https://cursor.com/api/usage-summary, https://api2.cursor.sh/aiserver.v1.DashboardService/GetSandAccessStatus, and https://api2.cursor.sh/aiserver.v1.DashboardService/GetSandUsageStatus.

The read-only auth path reads the current user's Cursor `state.vscdb` `cursorAuth/accessToken` and optional `.cursor/cli-config.json` `authInfo.authId`, verifies their normalized subject, and holds the session material only in memory. It does not refresh, write, or copy credentials. Plan quota comes only from the individual plan's direct used percentages; team usage, on-demand usage, and currency amounts are excluded. Grok Bot quota is a separate period and is read only when its access/grant status permits it; a zero included limit does not create a quota value.

Silent-startup auth acceptance is DEFERRED/UNRESOLVED, distinct from live UI comparison. The official [Cursor download page](https://cursor.com/download) redirected to the versioned Windows x64 user installer [Cursor 3.22.12](https://downloads.cursor.com/production/3a92974361033b2051526321308c2740fe5912c5/win32/x64/user-setup/CursorUserSetup-x64-3.22.12.exe). Product version was 3.22.12; Authenticode status was Valid for Anysphere, Inc.; artifact SHA-256 was 0B76176E54FCD9B51302968AEEBCE3EE708E93DA61071ECC2FCD50F79C1C3E79. The installer was not run or installed. A versioned official-upstream innoextract 1.10-dev Windows build, verified against its [official SHA-256 manifest](https://constexpr.org/innoextract/files/snapshots/innoextract-1.10-dev-2025-01-07/SHA256SUMS) (package digest 8c472a72b944e9848f75c4fb1f47b4907f0a7924ad226cac1beb51d31621abd2), advertises support through Inno Setup 6.3.3, detected this payload as Inno Setup 6.4.0.1, and failed parsing its setup headers. No auth/session code was extracted; this trace establishes neither lifetime/renewability of state.vscdb cursorAuth/accessToken nor a supported owner-renewal operation. First-party [CLI authentication](https://prod.cursor.com/docs/cli/reference/authentication) and [ACP](https://prod.cursor.com/docs/cli/acp) docs do not establish the desktop credential lifecycle. No user session, credential, auth state, or client execution was involved. Do not claim silent Cerith-only startup after renewable-token expiry until evidence shows either a nonrenewable long-lived desktop credential (with exceptional-expiry reconnect) or a safe supported official-owner renewal path. The synthetic RenewableTokenReplacementIsReadSilentlyOnTheNextPoll test proves reread/recovery only, not automatic renewal. A subsequent sanitized observation found the official browser UI accessible but no local Cursor desktop database/config; classify it as UI_ONLY. This proves neither same-account quota equality nor credential lifetime/renewal. The separate live UI/quota comparison remains NOT RUN. Cursor remains deferred from full product acceptance, but that provider-specific gate does not block other exact FINAL PASS imports.

| MetricId | Kind / unit / semantic type | Source meaning |
| --- | --- | --- |
| `ai.cursor.quota.plan.total.used_percent` | double / % / quota_used | Direct `individualUsage.plan.totalPercentUsed`. |
| `ai.cursor.quota.plan.auto.used_percent` | double / % / quota_used | Direct `individualUsage.plan.autoPercentUsed`. |
| `ai.cursor.quota.plan.api.used_percent` | double / % / quota_used | Direct `individualUsage.plan.apiPercentUsed`. |
| `ai.cursor.quota.plan.reset` | DateTimeOffset / none / quota_reset | Explicit `billingCycleEnd`, not a confirmed quota reset. |
| `ai.cursor.quota.plan.duration` | TimeSpan / duration | Explicit billing-cycle end minus start. |
| `ai.cursor.quota.grok_bot.period.used_percent` | double / % / quota_used | Reported Sand usage percentage. |
| `ai.cursor.quota.grok_bot.period.reset` | DateTimeOffset / none / quota_reset | Reported Sand period reset. |
| `ai.cursor.quota.grok_bot.period.duration` | TimeSpan / duration | Reported Sand period end minus start. |

Percentages remain used percentages in the finite 0–100 range; they are never inverted into remaining capacity. Missing values publish valueless `Unavailable`, malformed values publish sanitized `Error`, and an elapsed reset invalidates that quota family. The provider bounds polling to 60 seconds, requests to 10 seconds, response bodies to 64 KiB, and cached values to 15 minutes.

An ambiguous usage summary ([duplicate JSON fields](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.jsondocumentoptions.allowduplicateproperties?view=net-10.0)) or an undecodable billing timestamp invalidates the five plan readings and their cache, not the separate Sand response. An explicitly malformed cycle end also invalidates the plan: its percentages could already have expired. An absent end remains unknown. The next valid poll can restore the plan.

A malformed Sand [reset timestamp](https://protobuf.dev/reference/protobuf/google.protobuf/#timestamp) invalidates all three bot readings and clears their cache, without invalidating the individual plan. If the timestamp is absent, the reported bot percentage remains usable without an inferred reset or duration. A Cursor-reported Grok Bot period is not proof of an independent [Grok subscription pool](https://docs.grok.com/build/agents-window/help/models-and-usage/usage-limits) or an API team balance.

Deterministic tests cover parser and descriptor semantics, synthetic local auth, identity changes, missing auth without network access, HTTP/auth failures, cancellation, timeouts, cache expiry, and bounded publication/shutdown. No same-account Cursor UI comparison or live quota request was performed. The offline tests and provider FINAL PASS do not establish live-account agreement.

## CER-M3-004 — ZCode coding-plan quota

The accepted ZCode implementation is staged with its original provider commits preserved. The provider reads the locally selected coding-plan family and configured API-key identity without writing credentials, then issues bounded read-only requests to the fixed Z.ai or BigModel quota endpoint. Ambiguous provider/account selection is rejected; credentials are not renewed or persisted by Cerith. No real-account quota comparison is claimed.

| MetricId | Kind / unit / semantic type | Source meaning |
| --- | --- | --- |
| `ai.zcode.coding_plan.level` | string / none / plan_id | Selected plan level. |
| `ai.zcode.coding_plan.five_hour.remaining_percent` | double / % / quota_remaining | `TOKENS_LIMIT` 5-hour bucket; `100 - percentage` where the source percentage is used. |
| `ai.zcode.coding_plan.five_hour.reset_at` | DateTimeOffset / timestamp | Explicitly zoned reset timestamp for that bucket. |
| `ai.zcode.coding_plan.five_hour.bucket_metadata` | string / JSON / quota_bucket_metadata | Source type/unit, actual bucket `number`, and bounded model details. |
| `ai.zcode.coding_plan.weekly.remaining_percent` | double / % / quota_remaining | `TOKENS_LIMIT` weekly bucket; `100 - percentage` where the source percentage is used. |
| `ai.zcode.coding_plan.weekly.reset_at` | DateTimeOffset / timestamp | Explicitly zoned reset timestamp for that bucket. |
| `ai.zcode.coding_plan.weekly.bucket_metadata` | string / JSON / quota_bucket_metadata | Source type/unit, actual bucket `number`, and bounded model details. |
| `ai.zcode.coding_plan.tools.remaining_percent` | double / % / quota_remaining | `TIME_LIMIT` tools bucket; `100 - percentage` where the source percentage is used. |
| `ai.zcode.coding_plan.tools.reset_at` | DateTimeOffset / timestamp | Explicitly zoned reset timestamp for that bucket. |
| `ai.zcode.coding_plan.tools.bucket_metadata` | string / JSON / quota_bucket_metadata | Source type/unit, actual bucket `number`, and bounded model details. |

Before caching or publishing, the reader accepts only the exact labels covered by synthetic fixtures after trimming whitespace. Plan levels are `pro` and `zcode-coding-plan-pro`. Any other nonempty bounded plan is Unavailable with `plan_id_unrecognized`. Model display names are `Coding`, `Weekly` and `Tools`. Codes are `glm-5` and `mcp-tool`. An unlisted field becomes null and a detail with neither field is omitted. The input limit still applies before filtering. This conservative list can hide genuine labels. It does not identify a model or change previously recorded data.

Buckets are selected by source type, unit, and documented number where the family requires it; the parser does not infer reset units or rewrite the source bucket number. A numeric reset value is Unavailable because its unit is unverified. Invalid or ambiguous source values fail closed to valueless Error; absent fields are Unavailable.

## CER-M3-004 — GitHub Copilot quota

The [entitlement URL used by VS Code](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/product.json#L142) is an internal GitHub endpoint, not a public REST contract. Cerith sets [GitHub CLI environment flags](https://cli.github.com/manual/gh_help_environment) on each child process to disable prompts, CLI telemetry and CLI/extension update notices. It does not change the user's CLI configuration.

The accepted provider reuses the official GitHub CLI owner for bounded read-only authentication-status, user-identity, and Copilot quota requests, and accepts the github.com account route only. It checks that the authenticated identity is unchanged around acquisition. A bounded live check used the built production provider constructor and `PollOnceAsync` with the existing official CLI credential owner, without synthetic transport/parser substitutions, and compared available remaining-percent fields against the same account's official included-usage UI; those percentages agreed. This is `LIVE_VERIFIED` for those comparable observations only. The live source omitted per-bucket reset instants, which remain valueless `Unavailable`; a general UI billing reset is not assigned to individual buckets. Credential class/lifetime and automatic renewal remain UNKNOWN, and this evidence does not validate every bucket, entitlement, billing mode, or plan.

On 2026-12-13, a separate production poll with GitHub CLI 2.95.0 and those flags supplied by the harness verified a stable account and a fresh, directly reported percentage. `LIVE_VERIFIED` here covers the provider, `MetricBus` and an in-memory `MetricIpcProtocol` round trip. All 13 descriptors arrived without errors or stale samples. The codec preserved the values and states without transmitting the history scope. This check did not validate a running pipe, widget, persisted history, workspace membership or the legacy Free fallback. Child flag overrides are tested separately with synthetic environments.

**Account reset.** [VS Code's entitlement contract](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/base/common/defaultAccount.ts#L29-L41)
distinguishes the account timestamp from two date-only fields. Its
[reset resolver](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/workbench/services/chat/common/chatEntitlementService.ts#L839-L862)
gives individual category clocks precedence. Cerith displays the account reset on a separate row in **New quota readings**, in local time with the UTC offset. It uses only an explicit UTC instant with seconds from the same entitlement request. It never substitutes this value for a missing category reset, derives a clock from a calendar date, or treats a [billing date](https://docs.github.com/en/copilot/reference/copilot-billing/license-changes#included-monthly-allowance-reset) as renewal of the allowance.

An elapsed account clock disappears independently of the category percentages. A missing or malformed clock in a successful response clears the previous one without discarding valid percentages. No extra request, grant or settings change is needed. The timestamp is eligible for raw history under the existing optional history grant, not a numeric balance chart.

If an owner check during backoff or a poll just starting a slow request
observes an expiry first, the next local validity check can still publish
the current account state without shortening that account's `Retry-After`.
A detected owner change invalidates the previous values; the check can
publish an empty state before the next request finishes. These cases use
a synthetic clock and transport, not a live account.

| MetricId | Kind / unit / semantic type | Source meaning |
| --- | --- | --- |
| `ai.github_copilot.billing.token_based` | boolean / none / billing_mode | Direct, optional account `token_based_billing` indicator. |
| `ai.github_copilot.quota.account.reset_at` | DateTimeOffset / timestamp | Account-level `quota_reset_date_utc`, independent of category clocks. |
| `ai.github_copilot.quota.chat.percent_remaining` | double / % / quota_percent_remaining | Direct chat `percent_remaining` or the explicit Free counter ratio below. |
| `ai.github_copilot.quota.chat.reset_at` | DateTimeOffset / timestamp | Direct chat `quota_reset_at`. |
| `ai.github_copilot.quota.chat.unlimited` | boolean / none / quota_unlimited | Direct chat `unlimited` flag. |
| `ai.github_copilot.quota.chat.has_quota` | boolean / none / quota_source_flag | Raw chat `has_quota`; not an admission decision. |
| `ai.github_copilot.quota.completions.percent_remaining` | double / % / quota_percent_remaining | Direct completions `percent_remaining` or the explicit Free counter ratio below. |
| `ai.github_copilot.quota.completions.reset_at` | DateTimeOffset / timestamp | Direct completions `quota_reset_at`. |
| `ai.github_copilot.quota.completions.unlimited` | boolean / none / quota_unlimited | Direct completions `unlimited` flag. |
| `ai.github_copilot.quota.completions.has_quota` | boolean / none / quota_source_flag | Raw completions `has_quota`; not an admission decision. |
| `ai.github_copilot.quota.premium_interactions.percent_remaining` | double / % / quota_percent_remaining | Direct premium-interactions `percent_remaining`; no amount is inferred. |
| `ai.github_copilot.quota.premium_interactions.reset_at` | DateTimeOffset / timestamp | Direct premium-interactions `quota_reset_at`. |
| `ai.github_copilot.quota.premium_interactions.unlimited` | boolean / none / quota_unlimited | Direct premium-interactions `unlimited` flag. |
| `ai.github_copilot.quota.premium_interactions.has_quota` | boolean / none / quota_source_flag | Raw premium-interactions `has_quota`; not an admission decision. |

The [legacy Free counter path](COPILOT_FREE_QUOTA.md) is fixture-verified only. If a chat or completions snapshot is absent, the matching remaining and monthly counts can supply a calculated percentage with `Estimated` confidence and a distinct history scope. A missing account billing flag is unavailable, not false; it does not hide current quotas.

`token_based_billing`, `quota_remaining`, and `credits_used` retain separate source meanings. Entitlement and legacy premium-request fields also remain distinct; amount fields are parser-only until their units and semantics are verified. `has_quota` is not authoritative under token-based billing. No credential-renewal class or silent future renewal is claimed.

For all three buckets, the percentage is unavailable on an explicitly unlimited or zero entitlement. Neither has a finite positive denominator. A missing entitlement alone does not invalidate a directly reported percentage. This follows the first-party VS Code handling of [uncapped seats](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/workbench/services/chat/common/chatEntitlementService.ts#L878-L897) and [unallocated categories](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/workbench/services/chat/common/chatEntitlementService.ts#L1000-L1026). The reset, unlimited flag and raw has-quota flag remain independent. A new snapshot replaces the previous percentage, including after a budget change on the same account.

A [shared organization pool](https://docs.github.com/en/copilot/concepts/billing-and-usage/organizations-and-enterprises/budgets) is not an individual seat balance. The [Copilot SDK](https://github.com/github/copilot-sdk/blob/7c74ceaef6dfd3fcd8936f03d24540c6aeef7cfe/java/sdk/src/generated/java/com/microsoft/copilot/generated/rpc/CopilotUserResponseQuotaSnapshotsPremiumInteractions.java#L23-L47) distinguishes included percentage, additional use and permission to incur overages. A zero remaining percentage can coexist with enabled overages. The signed-in account alone does not establish trial eligibility, a trial end, a model-specific allowance or a spending limit. Do not infer these from the plan name, credit activity or reset date.

## CER-M3-004 — OpenCode Go quota

See [automatic refresh and transport evidence](OPENCODE_GO_REFRESH.md). A response spanning a clock discontinuity cannot repopulate invalidated quota windows; server throttling and credential rejections still apply.

The provider makes bounded bearer GET requests only to `https://opencode.ai/inference/go/v1/usage`, the [official Go usage API](https://github.com/anomalyco/opencode/blob/7aceb4b1c581962b247f9696f409ca2eb7726dd8/services/site/src/docs/content/console/go.mdx) checked 2026-12-13. It does not follow redirects or try the earlier `/zen` path. A non-empty `OPENCODE_AUTH_CONTENT` is the selected source; otherwise the reader uses `XDG_DATA_HOME/opencode/auth.json` or its built-in user-profile store. An invalid selected source, including a document with duplicate JSON properties, fails closed without selecting the last key or falling back to an older store. Only the API-key auth type is supported. A source or key change clears incompatible cache and cancels in-flight acquisition and pending publication. Setup and live-account validation remain pending; no MFA was encountered.

| MetricId | Kind / unit / semantic type | Source meaning |
| --- | --- | --- |
| `ai.opencode-go.quota.rolling.used` | double / % / quota_used | 5-hour `usage.rolling.percent`; used percentage. |
| `ai.opencode-go.quota.weekly.used` | double / % / quota_used | Direct weekly `usage.weekly.percent`; used percentage. |
| `ai.opencode-go.quota.monthly.used` | double / % / quota_used | Direct monthly `usage.monthly.percent`; used percentage. |
| `ai.opencode-go.quota.rolling.reset` | DateTimeOffset / timestamp | Reported 5-hour `resetsAt`, including before first use. |
| `ai.opencode-go.quota.weekly.reset` | DateTimeOffset / timestamp | Explicit-offset weekly `resetsAt`. |
| `ai.opencode-go.quota.monthly.reset` | DateTimeOffset / timestamp | Explicit-offset monthly `resetsAt`. |

This API reports whole percentages used against each shared limit, not a balance per model. The reader preserves bounded fractional measurements for compatibility without rounding or inverting them. Go and Go Plus admit covered personal or service keys; Go Teams uses a member key. A key does not establish a plan, a workspace-wide pool, or permission to read other members' usage. Only source reset instants are shown; the five-hour window begins on first use, so its reported pre-use reset can move. Do not extrapolate resets or model availability from these values.

Missing fields stay Unavailable and malformed fields fail independently. Duplicate JSON properties or unreadable strings during decoding invalidate the response, evict its cached values and leave the next scheduled poll eligible. Balance, billing, and service-status fields do not become quota metrics. Verification uses a synthetic transport, not a signed-in account.

## CER-M3-004 — Kiro credits

**Owner check.** The usage response must contain one explicit `userId` or `user_id`, either at the root or in `userInfo` / `user_info`. Its keyed fingerprint must match both `whoami` observations exactly. Missing, ambiguous or different users yield `identity_unavailable`; an email, account ID or profile ARN cannot stand in for the user. Account and profile still partition the series after a match. The reader rejects user, account or profile identifiers split between the root and a nested identity object. This is a conservative check tested with synthetic data, not evidence that the CLI and ACP guarantee a shared user namespace or that a pooled balance belongs to one seat.

The provider brackets the [CLI V3 ACP](https://kiro.dev/docs/cli/v3/acp-migration/) `_kiro/account/getUsage` operation with [whoami](https://kiro.dev/docs/cli/reference/cli-commands/) observations. It sends the query only when the server advertises it in `agentCapabilities._meta.kiro.extensionMethods`. The client rejects duplicate JSON properties in identity, protocol and credit data. An invalid protocol envelope, malformed usage schema or unverifiable usage owner discards the entire cached reading and breaks series continuity. A transient timeout alone retains the original cache age. The public ACP guide establishes the method, not every field below. Synthetic tests validate this mapping, not live parity, renewal or the CLI's own side effects.

[Kiro CLI v3](https://kiro.dev/docs/cli/v3/acp-migration/) negotiates optional extension methods. Cerith requires an advertised `_kiro/account/getUsage`; the migration guide documents negotiation, not a stable response schema. No method means unsupported, not zero credits. [Kiro's plan rules](https://kiro.dev/pricing/) distinguish expiring trial credits from subscriptions and pooled seats from individual overages. A pool is not a per-user allocation. Do not multiply by seat count, infer a trial from a bonus, infer charge permission from exhaustion or use a plan reset for bonus expiry. For comparison use the matching subscription or pool dashboard, not a model turn.

**Launch compatibility (2026-12-13).** Kiro ACP requires [CLI 3.9.0 or later](https://kiro.dev/docs/cli/acp/) for `--workspace-trust=untrusted`. Cerith sends the flag unconditionally, keeps `--auth-method=cli` and never retries without it. Older clients are unsupported, even if they advertise usage. Untrusted mode suppresses hooks and workspace agents, but CLI 3.6+ can still migrate agent files before the first RPC. Each ACP process gets a new empty [agent scan directory](https://kiro.dev/docs/cli/v3/upgrade-agent/) via child-only `KIRO_AGENT_CONFIG_DIR`; this replaces the global scan and skips the workspace scan without changing user settings or the credential location. Setup failure never falls back to user agents. Cleanup removes only an empty directory; files left by the child are not deleted, and a cleanup failure does not mask the ACP result or cancellation. Synthetic children verify the override, not a particular installed CLI's compliance or lack of other CLI-managed writes.

| MetricId | Kind / unit / semantic type | Exact source meaning |
| --- | --- | --- |
| `ai.kiro.credits.included.remaining` | decimal / credits / quota_remaining | `usageBreakdownList[]` entry with `resourceType=CREDIT`: `usageLimitWithPrecision - currentUsageWithPrecision` (legacy numeric aliases are accepted by the parser). |
| `ai.kiro.credits.included.reset` | DateTimeOffset / timestamp | `subscriptionInfo.nextDateReset`, Unix seconds. |
| `ai.kiro.credits.addon.remaining` | decimal / credits / quota_remaining | `addOnMetadata.addOnTotalLimit - addOnTotalUsage`. |
| `ai.kiro.credits.bonus.remaining` | decimal / credits / quota_remaining | Sum of `freeTrialInfo.bonuses[]` `usageLimit - currentUsage` for allocations not expired at observation time. |

**Late readers.** While enabled, Kiro republishes its current state every five seconds so a widget opened after a poll need not wait for the next one. This does not run `whoami` or ACP again, refresh the observation time or verify an account change sooner. A slow reader can delay delivery. The included balance and its reset expire together when elapsed time or the UTC clock reaches the reported reset. Moving the clock back cannot restore that cached period. These checks use synthetic clients and a local named pipe.

Included, add-on and bonus balances remain separate. Missing source pools remain Unavailable; invalid or ambiguous pools are valueless errors. The bounded official-client/account checks on the validation host found no compatible signed-in Kiro session, so same-account comparison is `LIVE_NOT_AVAILABLE_ON_THIS_HOST`; this does not imply the user has no Kiro account elsewhere. No MFA, registration, agreement acceptance or paid usage was attempted.

## CER-M3-004 — Command Code quota and subscription

The accepted provider makes bounded read-only requests to the fixed Command Code API using the existing environment-key or official local auth-file owner. It does not write credentials or claim automatic renewal.

After each existing five-second local credential check, the provider requests
publication for widgets that subscribed after a poll. This reuses the original
observation time and checks expiry again, without polling the API or rechecking
the organization remotely. The [5-hour and weekly caps](https://commandcode.ai/docs/resources/usage-limits)
pace included credits, not extra pay-as-you-go credit. Reset metrics use only
reported timestamps; the local check does not advance either window.

| MetricId | Kind / unit / semantic type | Exact source meaning |
| --- | --- | --- |
| `ai.commandcode.quota.5h.used_percent` | double / % / quota_used | `windowLimits.fiveHour.used / cap × 100`. |
| `ai.commandcode.quota.5h.reset` | DateTimeOffset / none / quota_reset | `windowLimits.fiveHour.resetAt`, Unix milliseconds. |
| `ai.commandcode.quota.weekly.used_percent` | double / % / quota_used | `windowLimits.weekly.used / cap × 100`. |
| `ai.commandcode.quota.weekly.reset` | DateTimeOffset / none / quota_reset | `windowLimits.weekly.resetAt`, Unix milliseconds. |
| `ai.commandcode.subscription.status` | string / none / subscription_status | Validated source `status` value. |
| `ai.commandcode.subscription.plan` | string / none / subscription_plan | Exact known `planId` after trimming, folding case and replacing underscores with hyphens. Unknown suffixes remain Unavailable, including new plan versions. |

Used is not inverted into remaining quota; subscription status/plan are not quota. The auth-file, environment, CLI and browser checks on the validation host found no compatible signed-in account/session, so same-account comparison is `LIVE_NOT_AVAILABLE_ON_THIS_HOST`. This does not imply the user has no account elsewhere. No login, registration, agreement acceptance, credential mutation or paid usage was attempted, and no renewal behavior is claimed.

## CER-M3-004 — Qoder CN credits

The accepted regional provider uses the existing Qoder CN CLI when its signed executable is present on `PATH`. It verifies the executable before launch, applies a bounded read-only usage request and shuts down the child within fixed limits; Cerith does not install the CLI or write its credentials. Qoder CN remains a distinct provider from Qoder International.

The [CN usage panel](https://docs.qoder.cn/en/cli/usage) separates account credits from session statistics. In the [CN SDK 1.0.62](https://www.npmjs.com/package/@qodercn-ai/qodercn-agent-sdk/v/1.0.62), `dist/protocol/control.d.ts` defines `SDKControlGetUsageInfoResponse.usage_error` as an account lookup failure; `session` may still report credits. Even in a successful control frame, a reported lookup failure yields valueless `Error/usage_lookup_failed` rather than a balance or the raw error. A non-string error is invalid. With no error and null usage, account values are unavailable. Duplicate keys invalidate the frame before any owner or quota is selected. No session or model consumption is used to infer account quota.

The bounded validation host had no compatible local CLI/session or official browser session for a same-account comparison, so live comparison is `LIVE_NOT_AVAILABLE_ON_THIS_HOST`. This does not imply an account is absent elsewhere and does not establish quota/UI equality. No login, registration, account creation, consent, paid usage or credential mutation was performed.

| MetricId | Kind / unit / semantic type | Exact source meaning |
| --- | --- | --- |
| `ai.qoder-cn.quota.included.total` | double / Credits / quota_limit | Direct `usage.userQuota.total`. |
| `ai.qoder-cn.quota.included.used` | double / Credits / quota_used | Direct `usage.userQuota.used`. |
| `ai.qoder-cn.quota.included.remaining` | double / Credits / quota_remaining | Direct `usage.userQuota.remaining`. |
| `ai.qoder-cn.quota.add_on.total` | double / Credits / quota_limit | Direct `usage.addOnQuota.total`. |
| `ai.qoder-cn.quota.add_on.used` | double / Credits / quota_used | Direct `usage.addOnQuota.used`. |
| `ai.qoder-cn.quota.add_on.remaining` | double / Credits / quota_remaining | Direct `usage.addOnQuota.remaining`. |
| `ai.qoder-cn.plan.expires_at` | DateTimeOffset / none / timestamp | `usage.expiresAt`, Unix milliseconds. |
| `ai.qoder-cn.org_resource_package.cap` | double / Credits / quota_limit | Reserved for `usage.orgResourcePackage`; remains unavailable while scope/units are unverified. |
| `ai.qoder-cn.org_resource_package.used` | double / Credits / quota_used | Reserved for `usage.orgResourcePackage`; remains unavailable while scope/units are unverified. |
| `ai.qoder-cn.org_resource_package.remaining` | double / Credits / quota_remaining | Reserved for `usage.orgResourcePackage`; remains unavailable while scope/units are unverified. |

Missing CLI/source fields remain valueless `Unavailable`; invalid signatures or malformed fields remain sanitized errors. Organization-package values are deliberately not published as quota until their ownership, unit and semantics are verified. No reset instant or same-account live agreement is claimed.

## CER-M3-004 — Qoder International (deferred)

Qoder International remains distinct from Qoder CN. Current first-party documentation describes the CLI `/usage` panel and the Agent SDK `getUsageInfo()` account-quota method ([CLI usage](https://docs.qoder.com/cli/usage), [SDK cost and usage](https://docs.qoder.com/cli/sdk/cost-usage)). The SDK documentation describes a JSONL stdio control protocol ([SDK transport](https://docs.qoder.com/cli/sdk/how-it-works)).

The preserved `codex/CER-M3-004-qoder` branch instead queries the signed desktop process over local named-pipe methods `auth/status` and `credit/usage`. I found no first-party contract for those desktop IPC methods, so their support/versioning remains unresolved. Switching to the documented SDK would require a separate SDK/runtime integration and is outside this low-dependency reconciliation. The branch remains preserved at `7a1a89e9f88ea1de57f5bf180f4e8bfd382c88fb`, is not registered or imported, and has no candidate MetricIds. The Qoder CLI/process was not found on this validation host; no local or same-account live comparison was run.

## CER-M3-004 — Volcengine Ark Agent Plan

Only a control-plane viewer with `sso`, `aksk` or `sts` can establish ownership here. The [v1.0.37 auth contract](https://github.com/volcengine/ark-cli/blob/fb5b7bef87fe10792b6581cef30549f4046dea36/skills/arkcli-auth/references/auth-modes.md) also recognizes profile-bound STS, omitted from the usage example. A data-plane API key, unauthenticated mode or unknown mode does not verify the personal plan, even if an account ID is present.

The opted-in provider reads `usage plan --product agent-plan --format json` twice on the active Ark CLI profile. Between reads, the registered `api usage.get_afp_usage --params {} --format json --profile=<viewer.profile>` action supplies the missing daily period for a subscribed plan with a valid profile. Only this call pins the profile. A change of viewer (including tenant when reported), plan tier or subscription invalidates the poll. Publish the **second** verified snapshot, never fill missing periods from the first. Its 5-hour, weekly and monthly readings are plan-level, not a balance per model. The [personal plan rules](https://docs.volcengine.com/docs/ark/agent-plan-personal-plan-overview?lang=zh) distinguish which windows apply to different workloads.

Duplicate JSON keys invalidate the affected response. A selected bucket carrying an error, a non-personal edition or a seat ID cannot contribute any personal value, even if it also carries numbers. A malformed daily response alone does not invalidate independent periods. Tenant contributes only to the in-memory owner check and opaque series separation. The [v1.0.37 Windows x64 release](https://github.com/volcengine/ark-cli/releases/tag/v1.0.37) matches the executable digest pinned in Cerith. The [v1.0.77 usage contract](https://github.com/volcengine/ark-cli/blob/b16731d20d84dcd169dbf61124bc7e274132a265/skills/arkcli-usage/references/arkcli-usage-plan.md) still distinguishes these fields, but its executable has a different hash and is not approved by this check. No real session or upgrade was tested.

The official [personal `GetAFPUsage` API](https://docs.volcengine.com/docs/ark/get-afp-usage-api?lang=zh) defines rolling 5-hour, daily, weekly and monthly Agent Plan windows. `Quota` and `Used` are AFP, and `ResetTime` is Unix milliseconds. The pinned [Ark CLI v1.0.37 usage-plan contract](https://github.com/volcengine/ark-cli/blob/v1.0.37/skills/arkcli-usage/references/arkcli-usage-plan.md) identifies the personal product projection and its omitted daily field; the pinned [API Explorer contract](https://github.com/volcengine/ark-cli/blob/v1.0.37/skills/arkcli-api-explorer/references/arkcli-api.md) documents registered control-plane API actions. Official [auth-mode documentation](https://github.com/volcengine/ark-cli/blob/main/skills/arkcli-auth/references/auth-modes.md) assigns SSO/STS renewal to the Ark CLI/Go SDK, which may refresh expired STS credentials. Cerith delegates that ownership to the official CLI and does not invoke a separate auth command. Custom data-plane API-key/base-URL overrides and ambient proxy variables are removed from the child environment.

The preserved provider branch `codex/CER-M3-004-ark-agent` is accepted for staging at `0c9ba1c04b1899a502f5fc554a7dc8196a41dd5f`; its history is imported in merge `1d5cb488e56600124ced8e6e8b3cf537ff3783e2`. No compatible CLI/profile or authenticated session exists on this host, and the official console showed its login page. Live validation is `LIVE_NOT_AVAILABLE_ON_THIS_HOST`. Evidence otherwise used: first-party API/CLI/auth documentation, pinned CLI route and profile behavior, a network-blocked dry-run of the registered action, deterministic parser/identity/lifecycle tests, and source inspection. This does not imply that the user lacks an account elsewhere. The Ark CLI does not expose the HTTP `Retry-After` header to Cerith; Cerith adds no transport retry and does not claim header-aware behavior. Provider polling is one minute.

| MetricId | Kind / unit / semantic type | Exact source meaning |
| --- | --- | --- |
| `ai.ark.agent_plan.5h.used` | decimal / AFP / quota_used | `periods[label=5h].used`. |
| `ai.ark.agent_plan.5h.total` | decimal / AFP / quota_limit | `periods[label=5h].total`. |
| `ai.ark.agent_plan.5h.used_percent` | decimal / % / quota_used_percent | `periods[label=5h].percent`, used percentage. |
| `ai.ark.agent_plan.5h.reset` | DateTimeOffset / none / timestamp | `periods[label=5h].reset_at`. |
| `ai.ark.agent_plan.daily.used` | decimal / AFP / quota_used | `Result.AFPDaily.Used`. |
| `ai.ark.agent_plan.daily.total` | decimal / AFP / quota_limit | `Result.AFPDaily.Quota`. |
| `ai.ark.agent_plan.daily.used_percent` | decimal / % / quota_used_percent | `Used / Quota × 100`; unavailable when either input is absent or quota is zero. |
| `ai.ark.agent_plan.daily.reset` | DateTimeOffset / none / timestamp | `Result.AFPDaily.ResetTime`, Unix milliseconds. |
| `ai.ark.agent_plan.weekly.used` | decimal / AFP / quota_used | `periods[label=weekly].used`. |
| `ai.ark.agent_plan.weekly.total` | decimal / AFP / quota_limit | `periods[label=weekly].total`. |
| `ai.ark.agent_plan.weekly.used_percent` | decimal / % / quota_used_percent | `periods[label=weekly].percent`, used percentage. |
| `ai.ark.agent_plan.weekly.reset` | DateTimeOffset / none / timestamp | `periods[label=weekly].reset_at`. |
| `ai.ark.agent_plan.monthly.used` | decimal / AFP / quota_used | `periods[label=monthly].used`. |
| `ai.ark.agent_plan.monthly.total` | decimal / AFP / quota_limit | `periods[label=monthly].total`. |
| `ai.ark.agent_plan.monthly.used_percent` | decimal / % / quota_used_percent | `periods[label=monthly].percent`, used percentage. |
| `ai.ark.agent_plan.monthly.reset` | DateTimeOffset / none / timestamp | `periods[label=monthly].reset_at`. |

## CER-M3-004 — Volcengine Ark Coding Plan

The provider uses the official Ark CLI `usage plan --product coding-plan --profile <profile> --env prod --format json` route, with `auth whoami` before and after acquisition. The parser accepts the personal Coding Plan product only, compares the profile/account/user identity across the read, and currently accepts `auth_method=sso`; other auth methods remain unavailable. Official [usage-plan documentation](https://github.com/volcengine/ark-cli/blob/main/skills/arkcli-usage/references/arkcli-usage-plan.md) defines Coding Plan as a quota snapshot with session, weekly and monthly windows. The official [auth-mode documentation](https://github.com/volcengine/ark-cli/blob/main/skills/arkcli-auth/references/auth-modes.md) assigns SSO/STS renewal to the CLI/SDK. Cerith does not read or persist credentials; the official CLI remains their owner and may renew its own session.

The validation host has no `arkcli` command on `PATH`, so no live command, account comparison or credential-side-effect probe was run. Live validation is `LIVE_NOT_AVAILABLE_ON_THIS_HOST`; this does not imply an account is absent elsewhere. No login, consent, credential mutation, account creation or paid usage was attempted.

| MetricId | Kind / unit / semantic type | Exact source meaning |
| --- | --- | --- |
| `ai.ark-coding-plan.quota.session.used` | double / % / quota_used | `items[product=coding-plan].periods[label=session].percent`; used percentage. |
| `ai.ark-coding-plan.quota.weekly.used` | double / % / quota_used | `items[product=coding-plan].periods[label=weekly].percent`; used percentage. |
| `ai.ark-coding-plan.quota.monthly.used` | double / % / quota_used | `items[product=coding-plan].periods[label=monthly].percent`; used percentage. |
| `ai.ark-coding-plan.quota.session.reset` | DateTimeOffset / none / timestamp | `periods[label=session].reset_at`, explicit UTC or numeric offset. |
| `ai.ark-coding-plan.quota.weekly.reset` | DateTimeOffset / none / timestamp | `periods[label=weekly].reset_at`, explicit UTC or numeric offset. |
| `ai.ark-coding-plan.quota.monthly.reset` | DateTimeOffset / none / timestamp | `periods[label=monthly].reset_at`, explicit UTC or numeric offset. |

The percentages are used values and are not inverted into remaining. Missing fields remain `Unavailable`; invalid percentages or reset timestamps are valueless errors. An elapsed reset makes both metrics for that period unavailable. Team products and unsupported auth methods are not inferred or substituted. The preserved provider branch is `codex/CER-M3-004-ark-coding-plan` at `c5841bf2ee6140d61ee517db62d8b176a996ce21`; integration and automated validation are recorded in `.agent/TASKS.md` and `.agent/WORKLOG.md`.

Missing values remain unavailable; malformed values are errors. Values are not rounded or clamped, and account/profile transitions fail closed before publication. No direct API request, account creation, login, credential mutation, or paid usage was performed.

## CER-M3-004 — Antigravity internal RPC retired

The legacy `antigravity` grant remains valid so older settings do not disable unrelated sources. It now publishes only `Unavailable` / `unsupported_internal_rpc` for the eight existing IDs, without discovering processes, inspecting credentials or contacting a server. Late subscribers receive the same fixed observation. Historical series retain their old identities. No permissions are transferred to other sources.

[Google's FAQ](https://antigravity.google/docs/faq/) describes supported interfaces. A [project collaborator](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602) specifically advises against internal language-server requests or credential reads and recommends the local [statusLine](https://antigravity.google/docs/cli/statusline/) during interactive sessions. It can contain private session data: only a separately authorized, field-reduced observation may be imported. Do not configure hooks automatically or poll the usage command.

The following table describes **historical** values, not a supported acquisition route.

| MetricId | Kind / unit / semantic type | Exact source field |
| --- | --- | --- |
| `ai.antigravity.quota.3p-weekly.remaining` | double / % / quota_remaining | `response.groups[].buckets[]` where `bucketId` is `3p-weekly`; `remainingFraction × 100`. |
| `ai.antigravity.quota.3p-5h.remaining` | double / % / quota_remaining | Same `remainingFraction` mapping for `3p-5h`. |
| `ai.antigravity.quota.gemini-weekly.remaining` | double / % / quota_remaining | Same mapping for `gemini-weekly`. |
| `ai.antigravity.quota.gemini-5h.remaining` | double / % / quota_remaining | Same mapping for `gemini-5h`. |
| `ai.antigravity.quota.3p-weekly.reset` | DateTimeOffset / timestamp | `resetTime` for `3p-weekly`. |
| `ai.antigravity.quota.3p-5h.reset` | DateTimeOffset / timestamp | `resetTime` for `3p-5h`. |
| `ai.antigravity.quota.gemini-weekly.reset` | DateTimeOffset / timestamp | `resetTime` for `gemini-weekly`. |
| `ai.antigravity.quota.gemini-5h.reset` | DateTimeOffset / timestamp | `resetTime` for `gemini-5h`. |

Historical values are Stale/Measured, not proof of backend freshness. The old wire checks now run only with injected test fixtures. An absent value must never become an available balance or a zero.

Google's [quota panel](https://antigravity.google/docs/cli/commands/usage/) describes model **groups** sharing weekly and five-hour limits. [Entitlements vary by plan](https://antigravity.google/docs/plans/); a weekly-only account need not have a five-hour bucket. Model availability, [AI credit overages](https://antigravity.google/docs/cli/commands/credits/) and a personal API key's project limits are not subscription quota. Never derive the shorter window from the longer one, sum them, or split them by model.

## UI contract

Prefer:

```text
Claude
5 h remaining: 62%
reset in 1h 42m
source: OAuth
```

over an ambiguous:

```text
Claude 62%
```
