# Manual quota and balance observations in Cerith

These seven sources read local, unverified observations. They are **off by
default**, separate from every account grant. No CLI, browser, hook, API,
credential discovery or provider polling runs on their behalf. The helper is
optional and user-run. A sample is not a promise of available model access,
credits, tokens or a successful future request.

## What reaches the app

The linked notes identify the upstream contracts, versions, fields and
limitations. The last column gives a synthetic input and the number seen both
in the widget formatter and in raw History. No live account was checked.

| Local choice in Sources | Grant / file stem | Example exact MetricId | Source data → display |
| --- | --- | --- | --- |
| [Claude status line import](CLAUDE_QUOTA_EVIDENCE.md#manual-claude-code-status-line-import) | `claude-statusline` | `ai.claude-statusline.quota.five_hour.remaining` | 23.5% used → 76.5% remaining. Shared five-hour and seven-day windows, not per-model. |
| [Antigravity CLI import](ANTIGRAVITY_CLI_IMPORT.md) | `antigravity-cli` | `ai.antigravity-cli.quota.gemini-5h.remaining` | 0.25 remaining → 25% remaining. Only reported groups; keep Gemini and 3P buckets separate. |
| [Muse Code import](MUSE_KIMI_QUOTA_EVIDENCE.md#native-muse-import-an-observation-not-an-account-connection) | `muse-import` | `ai.muse-import.quota.window.used_percent` | 23% used → 23% used. Weekly may exceed 100%; no invented weekly duration. |
| [Kimi Code import](KIMI_USAGE_IMPORT.md) | `kimi-snapshot` | `ai.kimi-snapshot.quota.5h.used_percent` | 0.23 used → 23% used. Monthly Code is a component, not a second pool. |
| [Claude weekly report import](CLAUDE_REPORT_IMPORT.md) | `claude-usage-report` | `ai.claude-usage-report.quota.weekly_opus.remaining` | 23.5% used → 76.5% remaining. Shared and explicitly scoped model meters stay separate. |
| [Antigravity status line import](ANTIGRAVITY_STATUSLINE_IMPORT.md) | `antigravity-statusline` | `ai.antigravity-statusline.quota.3p-5h.remaining_count` | 9007199254740993 remaining → 9007199254740993. Integer count, not a percentage or an inferred unit. |
| [DeepSeek API balance import](DEEPSEEK_BALANCE_IMPORT.md) | `deepseek-balance-import` | `ai.deepseek-balance-import.balance.usd.total` | 0.000000000000000000000001 USD → the same amount, not zero. CNY has a separate row. |

**The DeepSeek option reads private money amounts.** Neither a quota nor
a credit estimate, the supplied balance is visible in the preview and in
any widget row you explicitly add. If you also enable local history it can
remain on disk after expiry. Opening History does not select a balance by
default. Select its exact series only when you want to display the amount.
Keep previews, widgets and history out of shared screenshots.

The old Antigravity language-server RPC is [retired](PROVIDERS_AI_QUOTAS.md).
[Google's guidance](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602)
rules out relying on it, reading private credentials or polling unattended.
The old grant reports unavailable. Neither new choice inherits permission
or joins the previous series.

## Review and publish one observation

1. In **Sources**, under **Manual imports**, choose only the local import
   you want. **Record local history** is a separate choice for all selected
   sources. Review the choices, then **Save**. This creates the Cerith folder
   if needed. Disabling a choice stops its reader after restart; it does not
   erase the snapshot or past records.
2. Follow that source's linked filter instructions with an authorized,
   already available observation. Keep raw material out of command history,
   logs and files. Use the original capture time in UTC, not the time of a
   redraw, copy or replay. If you cannot establish that time, stop. For Muse,
   the timestamp must agree with `observedAtMs`.
3. In PowerShell 7 let `$service` be the path to your trusted
   `Cerith.TelemetryService.exe`, `$grant` one exact stem above,
   `$payload` only the filter's reduced JSON output, and `$observedAt` the
   UTC capture string ending in `Z` (seconds plus optional 1–7 fractional
   digits). Check the filter succeeded. The following **preview** reads
   standard input only, does not start telemetry and does not write a file:

```powershell
$review = $payload | & $service --import $grant $observedAt
if ($LASTEXITCODE -ne 0 -or !$review) { throw 'Observation rejected' }
$review
```

Check the version-1 preview: `schema`, `source`, `observedAt`, `payload`.
It should contain no account identifiers, paths, transcripts or credentials.
Only the dedicated DeepSeek route accepts money. **Only if you want to
publish this sample locally**, run:

```powershell
$review | & $service --import $grant --commit
if ($LASTEXITCODE -ne 0) { throw 'Observation not published' }
```

The command adds a random local epoch and creates or replaces only
`%LOCALAPPDATA%\Cerith\imports\<grant>.json`. It never grants access.
A fixed local drive and existing Cerith folder are required. The native
limit is 256 KiB, including the envelope; some filters are stricter.
Both steps reject future timestamps and ages of 15 minutes or more.
Missing fields, invalid times, unknown properties or duplicate JSON keys
can reject a sample. Exit 2 reports failure without echoing the data.

Use one writer per grant. A competing Cerith writer fails closed. An existing
observation must validate for that grant and be strictly older. Publication
uses a per-grant create-new lock and rechecks the existing file identity
and bytes. Reparse points and multiply linked input files are rejected.

The reader and publisher open every directory below the fixed drive root
with traverse and read-attribute access, sharing reads only. An
[attribute-only handle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew)
would not enforce the sharing check. A conflicting directory writer or
delete handle blocks the operation. The publisher flushes its private
temporary file and renames it by handle using only a
[simple name in the same directory](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_rename_information).
There is no fallback to reopening the destination directory for a move.

This pins the path, not the contents of an existing destination file.
Do not edit that file or point another producer at it: Windows rename cannot
exclude a non-cooperating write between the final check and replacement.
If the file is unreadable, malformed or locked, inspect it privately before
retrying.

## View and verify

- **Configure metrics → Add**, choose the reading by name, then **Save and apply**.
  **Advanced** takes its exact MetricId if it is not listed yet.
  Each enabled reader checks only its file at startup and every five seconds.
  The widget shows the original UTC time, Stale and Unverified. A source
  projection can classify its input as Measured; the reader always emits
  **Stale / Unknown** because the import is not authenticated. Resets, when
  supplied, have their own `.reset` timestamp row, displayed in local time.
  An elapsed meter drops out on a subsequent check. Missing, invalid,
  unreadable or expired files clear values without stopping other sources.
  Imported counts and money retain the full integer or decimal precision
  of the supplied value. Percentage formatting cannot round a nonempty
  reading to zero or a partial allowance to 100%.
- **History → Recorded metric** lists numeric series only. Choose the exact
  series and range. Manual observations appear with UTC times and units,
  not on a live chart, in Fresh statistics or in the chart's CSV preview.
  Up to eight raw rows are inspected per selection. Raw retention defaults
  to 12 hours. An unchanged observation is not refreshed by polling.
  Each change of file contents or service restart gets a distinct in-memory
  scope: there is no verified identity for joining captures. Neither a local
  epoch nor a scope identifier goes over the pipe. SQLite v5 keeps an
  independent opaque scope and a reserved opaque source key. The reader
  decodes it only beside a matching built-in MetricId. Currency labels
  likewise use reserved keys and require an exact source, ID and unit match.
- [Integration tests](../tests/Cerith.Integration.Tests/QuotaImportTests.cs)
  exercise preview, explicit commit to disposable directories, opt-in
  startup, a real Windows named pipe, the production widget formatter and
  SQLite raw-history presentation for every row of the table. They also
  cover redaction, expiry, malformed neighbors, hard links and competing
  writers. This does **not** certify a real subscription, an older binary,
  or visual layout at any DPI.
