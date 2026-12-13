# Muse Code and Kimi Code: checking subscription snapshots

**2026-12-13 · Imported observations are not live meters.** Both live adapters remain **EVIDENCE_BLOCKED**.
The [checker](../tools/check_muse_kimi_quota.py) reads one sanitized result from standard input.
It does not launch a CLI, connect to a session, request inference, discover credentials,
change a profile, record history or register a Cerith provider. A result is neither current
quota nor proof that a particular user or workspace owns it.

## Meta Muse Code

[Meta's subscription guide](https://dev.meta.ai/docs/muse-code/subscriptions) documents
`muse usage` without starting a turn. A subscription covers coding, image generation and 3D
creation together. The short and weekly allowances both constrain that work. Neither is
the monthly billing cycle. Use the signed-in usage display for comparison, not session
tokens or the list of models.

The structured reference is [@muse-code/sdk 1.4.28](https://github.com/meta-models/muse-code-sdk/blob/98e9647d51652e3cc0a8cffc28b360617f14fe2c/clients/sdk-ts/package.json#L1-L9)
([MIT](https://github.com/meta-models/muse-code-sdk/blob/98e9647d51652e3cc0a8cffc28b360617f14fe2c/LICENSE#L1-L9), [stable MSP v1](https://github.com/meta-models/muse-code-sdk/blob/98e9647d51652e3cc0a8cffc28b360617f14fe2c/schema/msp/stable/manifest.json)).
This is the SDK version, not an installed CLI version. The [generated Rust contract](https://github.com/meta-models/muse-code-sdk/blob/98e9647d51652e3cc0a8cffc28b360617f14fe2c/rust/clients/sdk-rs/src/msp/method/usage.rs#L6-L60)
and [TypeScript contract](https://github.com/meta-models/muse-code-sdk/blob/98e9647d51652e3cc0a8cffc28b360617f14fe2c/schema/msp/msp.d.ts#L3467-L3495) describe the same observation:

- Input: the result object of `usage/read`, not the complete protocol message or CLI
  `allowance` output. An empty object means nothing observed. Explicit null is invalid.
  `usage/changed` carries the inner observation, not the result wrapper.
- `window` and `weekly` have independent integer `usedPercent` and epoch-millisecond
  `resetsAtMs`. Preserve the returned `windowDurationMins`; a value of 300 means five
  hours. No duration field is supplied for the weekly block.
- `observedAtMs` is the host timestamp, not proof of backend freshness. A reset already
  elapsed then suppresses that row. A value above 100 is valid consumption, not a
  negative balance. The checker omits the complement for overages.
- [T3 Code](https://github.com/pingdotgg/t3code/blob/5e0bf72c0bf3218455d1d5ca92d733eba3b88489/packages/provider-muse/src/server/usageLimits.ts#L9-L32) uses a [bounded display percentage](https://github.com/pingdotgg/t3code/blob/5e0bf72c0bf3218455d1d5ca92d733eba3b88489/packages/provider-core/src/server/usageLimits.ts#L16-L17).
  [TokenTracker](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/muse-limits.js#L75-L79) also clamps, and its
  [idle fallback](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/muse-limits.js#L635-L686) can display zero plus a cached weekly value.
  Neither projection is the MSP wire contract.

**Blocker:** the snapshot carries a tier, not a verified account or seat. Before automatic
reads, establish a documented non-mutating session attachment, source version, stable
owner before and after each read, and behavior on owner switch, disconnect and reset.
Do not start a session, renew a login or generate activity just to obtain a sample.

### Native Muse import: an observation, not an account connection

The [projection](../src/Cerith.TelemetryService/Providers/AI/Muse/MuseUsageProjection.cs)
consumes a **field-reduced** MSP v1 `usage/read` result. Never save a raw protocol frame,
session log or account information in Cerith. For an existing observation, keep only
the two numeric blocks and `observedAtMs` exactly as supplied; replace `tier` with
the literal `redacted`. This is a complete synthetic payload:

```json
{"usage":{"observedAtMs":1797159600000,"tier":"redacted","window":{"usedPercent":23,"windowDurationMins":300,"resetsAtMs":1797170400000},"weekly":{"usedPercent":102,"resetsAtMs":1797246000000}}}
```

To prepare a payload locally, pipe **only** an existing `usage/read` result, not a
JSON-RPC envelope, into `python -I -S -B tools/check_muse_kimi_quota.py muse-import`.
This optional filter reads at most 16 KiB plus one overflow byte. It replaces the
tier and rejects extra fields. Exit 0 means the payload is structurally usable,
**not** that it is recent. Exit 1 means no observation (`{}`), 2 invalid input.
It writes only to stdout and never enables a source.

Use source `muse-import` in the shared import workflow. Its `observedAt` must match
the host's millisecond timestamp exactly (here `2026-12-13T11:00:00Z`); the fixture
is for tests, not today's reading. Do not refresh it by editing the time. The shared
reader enforces a 15-minute limit and an opaque epoch. Start a new epoch on an
account or workspace change. The epoch separates local observations but does **not**
prove that they belong to the same person. No registration or live connection is
made by the projection itself.

- `ai.muse-import.quota.{window,weekly}.used_percent`: reported consumption,
  including zero and values above 100. No balance or availability is inferred.
- `ai.muse-import.quota.{window,weekly}.reset`: the matching source instant.
  Drop both values of that window when it resets, independently of the other.
- The projection labels direct readings **Stale / Measured**. Because a manual
  import cannot verify ownership, the shared reader publishes **Stale / Unknown**
  ("Unverified") at the original host time. The current
  window's duration accompanies both metrics in IPC and separates history
  series. The weekly block has no reported duration. Check the
  [synthetic IPC and history tests](../tests/Cerith.Telemetry.Tests/Providers/AI/Muse/MuseUsageProjectionTests.cs).

## Moonshot Kimi Code

[Membership rules](https://www.kimi.com/en/help/membership/membership-update-rules)
distinguish new eligible memberships (rolling 5h, no weekly cap) from legacy memberships
(5h and weekly). Go excludes Code. Monthly membership credits can be shared across
products and reset on the subscription cycle. Do not infer the plan from missing windows.
The [CLI usage display](https://moonshotai.github.io/kimi-code/en/reference/slash-commands.html)
also shows session and context tokens. Those are not subscription allowances.

The [2.10.0 CLI](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/apps/kimi-code/package.json#L1-L7) and
[private 0.6.1 OAuth package](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/oauth/package.json#L1-L7) are
[MIT](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/LICENSE#L1-L9) at the pinned revision. These are first-party source contracts,
not a public third-party authorization grant.

- Input: the [managed result](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/kap-server/test/oauthUsage.test.ts#L95-L144) in the `data` field of the
  [KAP usage response](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/kap-server/src/routes/oauth.ts#L275-L293). Its
  [domain shape](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/oauth/src/managed-usage.ts#L53-L98) differs from
  [raw provider data](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/oauth/src/managed-usage.ts#L101-L128). A source error yields no meters or error text.
- Each of `limit5h`, `limit7d`, `monthTotal` and `monthCode` is optional.
  `usedRatio` is a fraction; `resetAt` is optional. The
  [CLI](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/apps/kimi-code/src/utils/usage/usage-format.ts#L55-L77) and [desktop](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/app-core/src/lib/planUsage.ts#L12-L37) treat
  `monthCode` as part of the monthly total, not a fourth pool. No complement is
  calculated for that component. Missing data does not become zero.
- The separate [wallet normalization](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/oauth/src/managed-usage.ts#L148-L177) can supply defaults for
  missing amounts or currency. This checker does not project money or spend caps.
  [TokenTracker’s slot mapper](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/usage-limits.js#L2056-L2084) and
  [its T3 bridge](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/t3-quota-source.js#L6-L10) label legacy slots by position.
  They cannot establish a weekly entitlement for a new plan.

**Blocker:** the managed result has neither a source timestamp nor an owner. The
[workspace contract](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/kap-server/src/protocol/rest-oauth.ts#L96-L130) distinguishes personal and business scopes.
Verify the selected workspace and billing owner independently, without changing either;
a business workspace does not establish a per-seat balance. Do not import a browser
session, assume refresh rights or combine readings across workspaces. Use the
[official console](https://www.kimi.com/en/help/kimi-code/benefits) as a human cross-check.

## Offline check

Use only synthetic or pre-sanitized JSON. The checker accepts UTF-8 up to 16 KiB, rejects
duplicate fields and non-finite numbers, and emits only fixed labels, numeric values and
validated timestamps. It checks projected fields, not every extension in the vendor schema.
It accepts Muse epoch milliseconds from 2000 onward, Kimi ratios from 0 to 1 with up to 18
decimal places, and optional Kimi ISO resets through seconds with a zone and up to six
fractional digits. These are local acceptance bounds, not vendor guarantees.

```powershell
'{"usage":{"observedAtMs":1900000000000,"tier":"test","window":{"usedPercent":23,"windowDurationMins":300,"resetsAtMs":1900010000000},"weekly":{"usedPercent":102,"resetsAtMs":1900200000000}}}' | python -I -S -B tools/check_muse_kimi_quota.py muse
'{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.2},"monthTotal":{"usedRatio":0.3},"monthCode":{"usedRatio":0.1}},"extraUsage":null}}' | python -I -S -B tools/check_muse_kimi_quota.py kimi
python -B -m unittest tools.tests.test_check_muse_kimi_quota
```

Exit 0: at least one reported meter. Exit 1: unavailable or upstream error. Exit 2:
invalid input. Percentage outputs are decimal strings; `remainingPctComputed` means
100 minus that meter's used percent, not remaining tokens, extra spend or model availability.
The Muse example preserves 102% weekly usage. The Kimi example shows no weekly window.
[Regression fixtures](../tools/tests/test_check_muse_kimi_quota.py) also cover an elapsed
reset, absent vs zero, precision loss, malformed inputs and output privacy.
No reference product was installed or queried against a live account.
