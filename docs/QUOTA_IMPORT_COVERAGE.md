# Manual quota observations in Cerith

These four sources read local, unverified observations. They are **off by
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

The old Antigravity language-server RPC is **not release-qualified**.
[Google's guidance](https://github.com/google-antigravity/antigravity-cli/issues/2053#issuecomment-7276575602)
rules out relying on it, reading private credentials or polling unattended.
Do not enable it for this workflow. The new choice does not migrate an old
permission or join existing series.

## Review and publish one observation

1. In **Sources** choose only the local import you want. **Record local
   history** is a separate choice for all selected sources. Review the
   choices, then **Save and restart**. This creates the Cerith folder if
   needed. Disabling a choice stops its reader after restart; it does not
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
It should contain no account, path, transcript, credential, balance or other
personal data. **Only if you want to publish this sample locally**, run:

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
uses a per-grant create-new lock, pinned directories, file identity and byte
rechecks, and a flushed same-directory temporary file renamed by handle.
Reparse points and multiply linked input files are rejected. Do not edit the
file or redirect another producer there: Windows rename cannot exclude a
non-cooperating write between the final check and replacement. If the file
is unreadable, malformed or locked, inspect it privately before retrying.

## View and verify

- **Configure metrics → Add → Text → Exact MetricId → Save and apply**.
  Each enabled reader checks only its file at startup and every five seconds.
  The widget shows the original UTC time, Stale and Unverified. A source
  projection can classify its input as Measured; the reader always emits
  **Stale / Unknown** because the import is not authenticated. Resets, when
  supplied, have their own `.reset` timestamp row, displayed in local time.
  An elapsed meter drops out on a subsequent check. Missing, invalid,
  unreadable or expired files clear values without stopping other sources.
- **History → Recorded metric** lists numeric series only. Choose the exact
  series and range. Manual observations appear with UTC times and units,
  not on a live chart, in Fresh statistics or in the chart's CSV preview.
  Up to eight raw rows are inspected per selection. Raw retention defaults
  to 12 hours. An unchanged observation is not refreshed by polling.
  Each change of file contents or service restart gets a distinct in-memory
  scope: there is no verified identity for joining captures. Neither a local
  epoch nor a scope identifier goes over the pipe. SQLite v5 keeps an
  independent opaque scope and a reserved opaque source key. The reader
  decodes it only beside a matching built-in MetricId.
- [Integration tests](../tests/Cerith.Integration.Tests/QuotaImportTests.cs)
  exercise preview, explicit commit to disposable directories, opt-in
  startup, a real Windows named pipe, the production widget formatter and
  SQLite raw-history presentation for every row of the table. They also
  cover redaction, expiry, malformed neighbors, hard links and competing
  writers. This does **not** certify a real subscription, an older binary,
  or visual layout at any DPI.
