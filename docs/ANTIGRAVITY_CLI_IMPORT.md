# Antigravity CLI: import an existing observation

This is **manual**, not a login or polling integration. Cerith does not run
`agy`, read its settings, discover credentials or query a quota server for this
source. It neither relies on nor authorizes the legacy internal RPC path.
[Google's CLI collaborator](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602)
advises against internal language-server interfaces, credential reads and
unattended quota polling. An existing grant for another source does not apply.

## Capture and review

Use only a recent `agy usage --json` result that you have already obtained and
are allowed to inspect. [Google's usage command](https://antigravity.google/docs/cli/commands/usage/)
requires **1.5.22 or later** and is not available in Gemini API key mode.
Check the version independently before obtaining a capture. Do not try the
command on an unverified old CLI: [TokenTracker notes a prompt fallback](https://github.com/xiufengsun/TokenTracker/blob/82a96be90a0f7f3693485b13c881272e036dccfc/src/lib/antigravity-cli-limits.js#L45-L51).
The version in this import is your declaration, not a binary or account check.

In PowerShell 7 from the repository root, `$usageJson` is the response **in
memory**, `$cliVersion` its exact three-part version, `$observedAt` the UTC time
of the capture ending in `Z`, and `$service` the path to your trusted Cerith
telemetry executable. Don't paste raw data into command history, a file,
or the import directory. Never change the timestamp to refresh old data.

```powershell
$payload = $usageJson | python -I -S -B tools/project_antigravity_cli.py --version $cliVersion
if ($LASTEXITCODE -ne 0 -or !$payload) { throw 'Unsupported capture' }
$envelope = $payload | & $service --import antigravity-cli $observedAt
if ($LASTEXITCODE -ne 0 -or !$envelope) { throw 'Import rejected' }
$envelope
```

These steps only preview the sanitized envelope; inspect it locally. Only if
you want to write this observation to Cerith's local import directory:

```powershell
$envelope | & $service --import antigravity-cli --commit
if ($LASTEXITCODE -ne 0) { throw 'Import was not committed' }
```

Do not redirect output into a watched file. The import needs a separate
`antigravity-cli` opt-in in Sources. A local epoch keeps series separate;
never reuse one across account or workspace changes. It is not proof of
ownership. The common reader requires a non-future observation less than
15 minutes old. The shared reader publishes **Stale / Unknown** (unverified)
values at the original timestamp, never a live or authenticated reading.

## Example and boundaries

Synthetic **payload** before wrapping, not an actual measurement:

```json
{"version":"1.5.22","status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.25,"reset_time":"2026-12-13T13:00:00Z"}]}]}}}
```

- The [filter](../tools/project_antigravity_cli.py) accepts one UTF-8 input of
  at most 256 KiB. It keeps only the fields needed by the [native projection](../src/Cerith.TelemetryService/Providers/AI/AntigravityCli/AntigravityCliProjection.cs).
  Labels, account data, credits, activity and counts are not copied. Unsupported
  input exits 2 with a fixed message; exit 0 does not prove freshness.
- Google documents **shared groups**, five-hour and weekly windows, and
  remaining percentages or counts. The wire shape is corroborated by
  [T3 Code](https://github.com/pingdotgg/t3code/blob/2674f6dcaae247f1fc3be39fca85e259c94e72d4/apps/server/src/provider/antigravityUsageLimits.ts#L33-L110).
  The five ID/window pairs come from [OpenUsage](https://github.com/robinebers/openusage/blob/cfe5f9439bffc8ebfc9b0bbac7e840c7c1b39438/Sources/OpenUsage/Providers/Antigravity/AntigravityUsageMapper.swift#L18-L80),
  **not** a promise of availability or a stable Google schema:
  `gemini-5h`, `gemini-weekly`, `3p-5h`, `3p-weekly`, optional
  `gemini-argon-wtu-weekly`. Only exact matching pairs are accepted; duplicates
  and unknown IDs reject the capture. Never split the 3P group by model.
- `ai.antigravity-cli.quota.<id>.remaining` and `.used` express the reported
  fraction and its complement in percent (here 25 and 75). A missing fraction
  yields neither value, not zero. A missing reset does not invent a date.
  `.reset` needs a future timestamp with zone; a disabled bucket or elapsed
  reset, including the Unix epoch, suppresses the entire bucket. Neither usage
  nor a reset means a particular model is available.
- Both the CLI and [status line](ANTIGRAVITY_STATUSLINE_IMPORT.md) imports
  preserve true 0 and 1 fractions. A partial fraction must be at least
  10⁻¹⁵ away from each endpoint. This is a local precision guard so neither
  percentage rounds to a false full or empty reading, not a Google rule.
- **Precision limit:** CLI import, status-line import and the live callback publish
  percentages as `Double`. For example, a synthetic `remaining_fraction` of
  `0.1234567890123456789` gives `12.34567890123456789%` in decimal, but
  the published number reads back as `12.34567890123457%`. The endpoint guard
  does not prevent this loss of digits. Counts are separate integer readings.
  Do not switch these metric IDs to `Decimal` in place: the history catalog
  rejects a change of value kind for an existing series. Lossless percentages
  need a compatible migration or versioned metric IDs.
