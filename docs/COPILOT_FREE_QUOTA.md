# Copilot Free: automatic quota compatibility

Checked 2026-12-13. This extends [the existing GitHub CLI reader](PROVIDERS_AI_QUOTAS.md) rather than registering another source. It needs the same explicit opt-in and pre-existing signed-in owner. No additional CLI calls, tokens, exports or prompts are needed. An absent account ID or changed owner still invalidates the response.

## Contract and precedence

[VS Code's entitlement types](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/base/common/defaultAccount.ts#L8-L58) declare the account billing flag optional. The [first-party reader](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/workbench/services/chat/common/chatEntitlementService.ts#L977-L1047) also reads legacy Free counters. Cerith does the following:

1. Report the account's `token_based_billing` only if explicitly present. Absence clears a prior value without hiding current quotas. A bucket flag is not an account flag. Malformed or contradictory flags still fail closed.
2. Prefer each modern `quota_snapshots` bucket. Its presence blocks legacy substitution, including unlimited, unallocated and incomplete snapshots. A direct percentage is `Measured` only if it lies between 0 and 100 and survives conversion to the metric number without changing its JSON value. A percentage that would round to a different number is unavailable; the other category values and resets remain independent.
3. Only for the [explicit Free SKU](https://github.com/microsoft/vscode/blob/b282b1ac7d9ade659e4789603d808dba7598f7d8/src/vs/workbench/services/chat/common/chatEntitlementService.ts#L1054-L1059), without affirmative token billing, accept the matching legacy chat or completion pair. Both counts must be JSON integers, with a positive monthly limit and remaining count in range. Compute `100 × limited_user_quotas[category] / monthly_quotas[category]`. The numerator is already a source-reported remaining count, not a local usage estimate. Reject out-of-range data rather than clamping it.
4. Only the existing category percentage is populated from that ratio. For example, 1 of 4 yields 25%, and 1 of 3 yields the nearest `Double` to 33.3…%. The snapshot is `Estimated` to distinguish a calculated figure from the provider's direct percentage; it keeps a separate opaque history scope from the direct series. No premium-interactions ratio, allowance flag, reset timestamp, model availability, billing mode, credit or token quantity is inferred. A general account reset is not a per-bucket reset.

## Verification boundary

`CopilotQuotaParserTests` and `CopilotQuotaProviderTests` exercise synthetic CLI responses through owner verification, caching and publication. They cover missing and conflicting billing flags, zero and full remaining counts, incomplete and invalid pairs, modern snapshot precedence, and transitions between calculated and measured points. This verifies the alternate shapes with fixtures, not a live Free entitlement. Prior live comparison of direct percentages does not qualify this fallback.
