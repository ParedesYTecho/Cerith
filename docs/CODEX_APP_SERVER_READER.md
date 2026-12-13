# Codex app-server: one bounded read on a preauthorized connection

**2026-12-13 · [Reader](../src/Cerith.TelemetryService/CodexAppServerQuotaReader.cs) ·
[Synthetic tests](../tests/Cerith.Telemetry.Tests/CodexAppServerQuotaReaderTests.cs) · EVIDENCE_BLOCKED for production.**

This is an isolated reader, not a second live provider. No registration,
login, process launch, endpoint lookup, client attachment or credential file
access. The existing Codex grant still selects the separate
[read-only backend reader](PROVIDERS_AI_QUOTAS.md). It does not grant use
of an app-server. No fallback between the two.

## What is verified

- Pinned [Codex rust-v0.177.4](https://github.com/openai/codex/tree/50c90d2e9294930c2a5ee77eb106498f1e2a096e)
  [method](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/src/protocol/common.rs#L1500-L1504)
  and [parameters](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/src/protocol/v2/account.rs#L353-L396).
  One correlated `account/rateLimits/read` frame, only
  `excludeResetCreditDetails:true`. No thread, model request, reserve
  exposure, detail lookup, redemption or spend. The client must already be
  initialized. It owns framing, correlation routing and bounded buffering.
  The reader checks the response ID, size (1 MiB), depth and duplicates,
  and waits at most ten seconds for the asynchronous exchange.
- [Active identity](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor.rs#L1294-L1349):
  require the same revocable lease on both sides, an exact workspace match
  and an explicit Boolean `ordinaryUsageAllowed`. At this revision only a
  Boolean proves the server rechecked **both** workspace and user. False is
  valid. Null can mean older or incomplete service metadata; this reader
  withholds the entire observation rather than claiming owner continuity.
  Revoke the lease even for switches inside the same workspace.
- Require the ordinary `codex` bucket in both response views, with no alias
  and no disagreement. The [server](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor.rs#L1294-L1311)
  can otherwise return the first bucket. Do not copy model, plan, balance,
  account, upsell, reset detail or error text into the observation.
- Return the eight existing typed Codex point slots, not shared cache data.
  [Windows](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/src/protocol/v2/account.rs#L933-L946)
  contain integer percentage **used**, Unix seconds and nullable whole
  minutes, [rounded up by Codex](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/backend-client/src/client.rs#L915-L923).
  Keep the protocol duration, not a reconstructed raw interval. Never
  assume 5 h or 7 d. Elapsed resets clear their own family and the flag;
  the available banked count is independent. Zero is not absence.
  Caller must distinguish `Codex.AppServer.RateLimits.v2` from the backend
  and honor the opaque scope. No cache or inferred refill.
- [`account/rateLimits/updated`](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server-protocol/src/protocol/v2/account.rs#L831-L840)
  is sparse and lacks this identity proof. It can hint at a future full
  read under the normal poll/backoff policy, never become a response,
  advance the observation time or expire another slot.

## Why automatic startup is not enabled

A host must independently verify a supported official channel, its
first-party route, opt-in and active user/workspace epoch, and guarantee
read-only operation before issuing a lease. An installed package, a
process name or an old grant does not establish those facts. At the pinned
revision [startup](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/lib.rs#L600-L688)
initializes authentication and SQLite including corruption recovery.
[Reading limits](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/app-server/src/request_processors/account_processor.rs#L1243-L1287)
can use a configured usage URL and [refresh authentication](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/login/src/auth/manager.rs#L2748-L2775).
No safe, non-renewing provider binding was established. No real RPC
was sent. Before hookup, independently test same-owner comparison, bounded
transport cancellation, reset invalidation and late replies at publication.

[T3 Code](https://github.com/pingdotgg/t3code/blob/5e0bf72c0bf3218455d1d5ca92d733eba3b88489/apps/server/src/provider/codexUsageLimits.ts#L59-L156)
uses app-server windows and plan-based duration defaults. This reader
does not fill missing durations. [TokenTracker](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/usage-limits.js#L1804-L1854)
uses the usage backend and a separate credit detail lookup. Their
agreement is not independent confirmation of the underlying balance.
