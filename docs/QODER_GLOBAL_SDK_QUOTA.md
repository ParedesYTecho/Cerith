# Qoder International: SDK account usage candidate

**Test double only.** This does not register a provider, import, grant or fallback.
It neither calls the [separate CN integration](PROVIDERS_AI_QUOTAS.md#cer-m3-004--qoder-cn-credits)
nor drives a desktop application's private IPC. No real account or interval was verified.

## Contract checked on 2026-12-13

- The [Agent SDK usage guide](https://docs.qoder.com/cli/sdk/cost-usage)
  demonstrates a TypeScript query with empty, held-open input, awaiting
  initialization and then `q.getUsageInfo()` without an Agent turn. It also
  documents the Python method. Java token totals are not equivalent.
- [SDK authentication](https://docs.qoder.com/cli/sdk/authentication) documents
  `qodercliAuth()` for an existing local CLI sign-in. The
  [TypeScript reference](https://docs.qoder.com/cli/sdk/references-typescript)
  shows this option with `getUsageInfo()`. These are distinct examples,
  not a tested combination here. Do not copy tokens or start login.
- Pinned [@qoder-ai/qoder-agent-sdk 1.0.62](https://registry.npmjs.org/@qoder-ai%2fqoder-agent-sdk/1.0.62):
  checked the public archive in memory against registry SHA-512 integrity,
  without installing, importing or executing it. Archive SHA-256:
  `3fa3e8a3094f2f2348641e6c3970e32f7f41c8ebf93b3fdef7490f7ee99223dc`.
  Under `dist/`, see `types/options.d.ts:107-108,657-662` for local auth and
  the query result, `protocol/common.d.ts:157-221` for the buckets, and
  `protocol/control.d.ts:367-375` for the **different** CLI envelope.
  The latter may carry an account error alongside session Credits.

## What the double accepts

The [reader](../tests/Cerith.Telemetry.Tests/Providers/AI/QoderGlobal/QoderGlobalQuotaCandidate.cs)
expects exactly one serialized **SDK result**, not a transcript or control
response. Only an independently authorized, already initialized International
query is represented. The same opaque grant must still be active after the
call and after projection. Even though the SDK allows a missing `userId`,
this candidate requires an exact owner check before accepting a meter. No
ID, tier, URL, session, model or error text goes into the observations.

| Result field | Conservative treatment |
| --- | --- |
| `userQuota` | Included Credits: explicit total, used and remaining only. |
| `addOnQuota` | Purchased Credits in a separate pool; missing is not zero. |
| `orgResourcePackage` | Shared Credits: cap, used and remaining only when explicitly available. Not personal allocation. |
| `expiresAt` | Plan/quota expiry in Unix milliseconds. Reject an expired observation; never infer a reset, window or renewal. |
| `session`, missing account data or null | Session spend can survive an account failure. It is never a quota. |
| `dedicatedResourcePackages` | Present in the package types, outside these three pools. Do not collapse distinct packages into a single series. |

No aggregate balance, deduction order, context tokens, pricing or permission
to spend is inferred. Only explicit `credits` units are accepted. Each
number uses a nonnegative fixed-point subset (at most 28 characters, at
most 2^53 − 1). The reader rejects contradictory remaining values, duplicate
properties, extra envelope fields and responses over 32 KiB. Known private
metadata is ignored. Receipt time is local, **Stale / Unknown**, not a
backend timestamp. A five-second wait bounds the cooperative double, not an
actual transport. Failed and cancelled reads never replay a previous value.

## Why this is not automatic

The [SDK starts a CLI process](https://docs.qoder.com/cli/sdk/how-it-works).
A no-turn query is not proof of side-effect-free startup. No verified local
Global client was available to test initialization, account and tenant
binding, endpoint selection, cancellation or behavior after sign-out.
`daemon/start-daemon.d.ts:228` also declares a usage method; this does not
establish a supported way to attach to an existing desktop session.
Keep both routes out of production until a trusted client, read-only
bootstrap, separate opt-in and same-account comparison are established.
Do not install a client, fall back to another region or launch automation
on the strength of the [synthetic tests](../tests/Cerith.Telemetry.Tests/Providers/AI/QoderGlobal/QoderGlobalQuotaCandidateTests.cs).
