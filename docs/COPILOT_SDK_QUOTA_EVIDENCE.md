# GitHub Copilot SDK: account quota qualification

**Test double only, 2026-12-13.** No new provider, grant, SDK dependency, account read,
history write or fallback. The [existing GitHub CLI route](PROVIDERS_AI_QUOTAS.md#cer-m3-004--github-copilot-quota)
stays separate. Its account checks, billing flags, field names and live evidence do not carry over.

## Candidate read

GitHub documents [account quota](https://docs.github.com/en/copilot/how-tos/copilot-sdk/features/usage-and-billing#account-quota-and-premium-interactions)
separately from session activity. In Microsoft.Copilot.SDK v2.0.12
([protocol 4](https://github.com/microsoft/copilot-sdk/blob/04645ce13c6ccc80738c7db89706bacc9c04ae30/dotnet/src/SdkProtocolVersion.cs#L10-L20)),
the [argument-free overload](https://github.com/microsoft/copilot-sdk/blob/04645ce13c6ccc80738c7db89706bacc9c04ae30/dotnet/src/Generated/Rpc.cs#L85599-L85615)
is `client.Rpc.Account.GetQuotaAsync(cancellationToken)`. It requests the runtime's current
account without a token, account selector, model request or session parameter. That is a
narrower interface than scripting a private HTTP route. It does **not** prove which account
owns the answer, when the runtime fetched it or whether startup is passive.

The [fixture boundary](../tests/Cerith.Telemetry.Tests/Providers/AI/GitHubCopilot/CopilotSdkQuotaCandidate.cs)
accepts just one synthetic result, not a JSON-RPC transcript. The double stands in for a
cooperative client with cancellation. It requires the same opaque grant before the call,
on return and after projection. Denial skips the call; loss or rotation drops the result.
A bounded wait is not proof of actual transport cancellation. No retries, error text or
reuse of earlier samples.

| [Experimental result contract](https://github.com/microsoft/copilot-sdk/blob/04645ce13c6ccc80738c7db89706bacc9c04ae30/dotnet/src/Generated/Rpc.cs#L7376-L7438) | Conservative interpretation |
| --- | --- |
| `quotaSnapshots` | Allow only `chat`, `completions`, `premium_interactions`, each independent. Missing bucket ≠ zero. |
| Positive `entitlementRequests`, finite allocation | Keep only explicit `remainingPercentage` (0–100), including exact zero. Do not subtract `usedRequests`, infer credits or predict admission. |
| Zero entitlement; or `-1` with `isUnlimitedEntitlement=true` | Distinct unallocated and unlimited states, neither a measured percentage. Contradictions fail closed. |
| Overage, permission flags, usage and optional `resetDate` | Validate but do not publish. No reset, duration, countdown or recomputed balance. |

Receipt time is local, **not** an upstream observation timestamp. An
[independent field report](https://github.com/sortie-ai/sortie/blob/5e5247d4374da4919c06c8f2d3fa46957d5994d1/docs/copilot-adapter-notes.md#L100-L106)
found a cached response with an ambiguous date in one runtime. This is not a guarantee
about this SDK pin. Keep only a Stale/Unknown observation even with a future date.
Reject the whole result on duplicate or unexpected fields, wrong types, more than
16 KiB, or percentages outside the supported exact decimal subset. Missing scalar fields
must be detectable **before** generated CLR defaults: reserializing the typed DTO alone
cannot prove this.

## What blocks a live source

- A [VS Code shim](https://github.com/microsoft/vscode/blob/ea1c06254400e0f8dff665c672e901f9aa619438/copilot_shim/REQUIREMENTS.md#L31-L48)
  can offer installation. Finding it is not finding an authenticated SDK client. No matching
  preinstalled SDK and runtime were established; no shim, installer or SDK was run.
- [Official preinstalled hosting](https://github.com/microsoft/copilot-sdk/blob/04645ce13c6ccc80738c7db89706bacc9c04ae30/dotnet/README.md#L11-L23)
  requires the complete verified matching bundle for in-process use, download disabled
  at build (`CopilotSkipCliDownload=true`), no `CopilotCliBinaryPath`, and an absolute
  `COPILOT_CLI_PATH` to the bundled runtime beside `runtime.node`. This is a prerequisite,
  not a request to change machine settings.
- Verify [startup, telemetry and authentication](https://github.com/microsoft/copilot-sdk/blob/04645ce13c6ccc80738c7db89706bacc9c04ae30/dotnet/README.md#L167-L186)
  offline first. A sessionless call does not exclude telemetry, ambient credentials or
  profile writes. TCP attachment does not support `UseLoggedInUser`. Require a separately
  authorized, already authenticated, owner-bound client and proven field presence; no login,
  prompt, token inspection, cache scraping or fallback to another owner.
- Before enabling anything, use an authorized read to compare the same bucket and billing
  mode against the original surface, including delayed refresh, cancellation and account
  changes. Keep this route out of settings and automated polling until those gates pass.

Other routes remain classified by evidence: [manual snapshots](QUOTA_IMPORT_COVERAGE.md)
are not authenticated reads; [project caps and usage](GOOGLE_QUOTA_ROUTES.md) are not
personal allowances; [local activity and tracker displays](AI_QUOTA_REFERENCE_MATRIX.md)
are not independent billing evidence. See [provider-specific alternatives](QUOTA_ROUTE_EVIDENCE.md).
