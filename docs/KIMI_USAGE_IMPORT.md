# Kimi Code: an imported observation is not live quota

**CER13Q-B, 2026-12-13.** `KimiUsageProjection` accepts a deliberately reduced
form of the first-party managed result. It never signs in, calls KAP, reads an
account or guesses remaining credits. Source `Kimi.Usage.Import.v1` identifies
the format, not a verified workspace. The separate `kimi-snapshot` import
grant must be enabled for collection. A file alone grants nothing.

## Input and ownership

The signed-in [usage view](https://moonshotai.github.io/kimi-code/en/reference/slash-commands.html)
is a manual cross-check. The pinned [2.10.0 client contract](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/oauth/src/managed-usage.ts#L53-L128)
and [KAP test](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/packages/kap-server/test/oauthUsage.test.ts#L95-L144)
establish the camelCase object. They do **not** establish authorization to
attach to a live session. See [the source comparison](MUSE_KIMI_QUOTA_EVIDENCE.md)
for the raw API, tracker and wallet distinctions.

For an authorized, already sanitized observation, pass only this shape in
the import envelope's `payload`. This example is synthetic:

```json
{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.23,"resetAt":"2026-12-13T15:00:00Z"},"monthTotal":{"usedRatio":0.4},"monthCode":{"usedRatio":0.25}}}}
```

Use the actual capture time for `observedAt`, not the time of copying. The
managed result has no owner or timestamp. Use a new random import epoch on
any account or workspace change or if continuity is uncertain. Never place
a name, account ID, key, workspace, error message or full response in the
file. Only omitted or null `extraUsage` is accepted. The Python checker's
output is a report, not this payload.

## Optional offline reduction

From the repository root, pipe a **sanitized** managed result into the helper.
This synthetic example is safe to run offline. It prints only the reduced
payload, not a file, envelope, epoch, account, capture time or settings change.

```powershell
'{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.23}},"extraUsage":null}}' | python -B -S -m tools.project_kimi_snapshot
python -B -m unittest tools.tests.test_project_kimi_snapshot
```

The helper has a 16 KiB UTF-8 limit, drops `extraUsage`, preserves exact
fractions and emits no payload on source failure or missing data (exit 1)
or invalid input (exit 2). Don't supply credentials or a wallet. A successful
conversion doesn't check ownership, age or whether two monthly readings
are consistent. The native reader checks the envelope, elapsed resets and
monthly relationships; only the person providing the observation can
confirm its source and capture time.

## Native output

Each slot under `ai.kimi-snapshot.quota.` has a decimal `used_percent`
and an optional timestamp `reset`. The reader passes in the original time
and opaque history scope. The mapper preserves each supplied figure as
Stale/Measured. Before publication the common import reader always changes
confidence to **Unknown**. The UI shows an **unverified manual import**,
never fresh account data. Values are not included in live statistics.

| Input | Slot | Meaning |
| --- | --- | --- |
| `limit5h` | `5h` | Rolling five-hour limit. |
| `limit7d` | `7d` | Seven days, only when supplied. |
| `monthTotal` | `month_total` | Monthly pool shared across products. No assumed day count. |
| `monthCode` | `month_code_component` | Code's part of that pool. Never a separate allowance. |

[Membership rules](https://www.kimi.com/en/help/membership/membership-update-rules)
distinguish legacy weekly limits from newer plans. Lack of a field says
nothing about entitlement. Following the [CLI breakdown](https://github.com/MoonshotAI/kimi-code/blob/ea3d32b960946cd654cc6f387ca257a72998855a/apps/kimi-code/src/utils/usage/usage-format.ts#L55-L77),
Code is shown only alongside a usable monthly total. An active component
larger than the total or with a conflicting explicit reset rejects the
projection. The component never borrows the total's reset.

Use plain JSON fractions from 0 to 1 with up to 18 decimal places. Resets
require ISO date and time through seconds, at most six fractional digits
and an explicit zone. Each elapsed row is dropped at read time. An absent
reset stays absent. Unknown fields, duplicates, wallet data and malformed
values fail closed. No remaining tokens, balances or model access are inferred.

```powershell
dotnet test --project tests/Cerith.Telemetry.Tests/Cerith.Telemetry.Tests.csproj -c Release -- --filter "FullyQualifiedName~KimiUsageProjectionTests"
```

The tests cover synthetic imports, including history writes in an isolated
temporary database. There was no live Kimi comparison or real account access.
