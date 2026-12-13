# CER-M8-001 · Codex activity qualification

**Evidence only. No reader, permission, totals or history migration.** This is a release-specific
decision aid for [AI telemetry](AI_TELEMETRY.md), not a claim about a user's installed version.
The [synthetic vectors](../tests/Cerith.Telemetry.Tests/Fixtures/Codex/activity.v1.synthetic.fixture.json)
describe a scalar projection, not real JSONL or parser fixtures.

## First-party evidence

[Codex 0.177.4](https://github.com/openai/codex/releases/tag/rust-v0.177.4), commit
`50c90d2e9294930c2a5ee77eb106498f1e2a096e`:

- [Persistence](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/rollout/src/policy.rs#L30-L64)
  keeps the top-level [`token_usage_record`](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/history/src/rollout_payload.rs#L48-L78).
  Only [`payload.usage`](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/core/src/state/session.rs#L262-L300)
  is per response. Never sum turn/thread accumulators, [compaction copies](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/history/src/rollout_payload.rs#L525-L532)
  or [`token_count`](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/core/src/session/mod.rs#L6386-L6418): estimates and quota refreshes can generate the latter.
- [Incomplete responses](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/core/src/session/mod.rs#L6142-L6159)
  can reach the [same writer](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/core/src/session/mod.rs#L6195-L6248).
  Missing usage can produce no record. The [UTC timestamp](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/rollout/src/recorder.rs#L2096-L2123)
  is write time in milliseconds, not completion time, order or identity. Neither success nor completeness is established.
- The [record](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/protocol/src/protocol.rs#L2626-L2661)
  gives no per-response account. The [creator account](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/protocol/src/protocol.rs#L3601-L3620)
  is not updated on resume. Never infer ownership from a root, current login or quota. Keep account unknown.
  [Missing cache and reasoning details can become zero upstream](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/codex-api/src/sse/responses.rs#L121-L154);
  leave these dimensions unqualified. Never add them to reported totals or infer billing.

## Synthetic oracle and remaining gates

Read the vectors in order. Integers stand for opaque labels; `origin` is the record's original
thread, not the file containing it. Case names describe the test setup, never observable status.
Only the top-level record qualifies. Require bounded nonempty identity fields, a valid write
time and three nonnegative signed 64-bit counts. Retain the reported total, not a reconstruction.

An installation-keyed, domain-separated HMAC over source and length-framed response ID is a
**candidate** lookup key, not proof of provider-wide uniqueness. Compare protected origin
and turn tags and counts. A matching replay contributes nothing regardless of path, time,
rotation or fork. Different responses at the same millisecond stay distinct. Conflicting
evidence quarantines the entire key, including past and future copies; do not pick a winner.
A fork rewriting lineage is ambiguous. Never store or log raw IDs, paths, model aliases,
prompts, tool output, messages or whole records. Keep private tags out of IPC and diagnostics.

The [test-only reducer](../tests/Cerith.Telemetry.Tests/CodexActivityReplayCandidate.cs)
evaluates one synthetic batch for this version. Its only output is a pair of decisions per
input position: at ingestion and after all conflicts. It does not expose tags or token totals.
The [tests](../tests/Cerith.Telemetry.Tests/CodexActivityReplayTests.cs) use positive integer
tags and nonnegative Unix milliseconds through year 9999. The 1,024-row and 256-key caps
are test limits, not provider limits. Ignored rows count toward the row cap; quarantined
keys still occupy slots. Overflow discards the entire result. Independent runs do not
deduplicate across batches. Neither the reducer nor the fixture ships with the service.

Before production implementation: establish explicit activity consent separate from quota, version and
source qualification, bounded streaming projection, partial-line recovery and replay across
[plain and compressed rollouts](https://github.com/openai/codex/blob/50c90d2e9294930c2a5ee77eb106498f1e2a096e/codex-rs/rollout/src/compression.rs#L62-L92).
Test key loss, retention, unknown account boundaries, copied roots and fork conflicts. The
current [OpenCode writer](../src/Cerith.Core/History/HistoryStore.Activity.cs) requires model,
provider and all counters; its `(source, at)` key loses same-millisecond events. Do not reuse
it unchanged. Require reviewed schema migration, nullable fields, privacy canaries and a
consumer that distinguishes observed usage from successful completions and quota.
