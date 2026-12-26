# Security & Privacy Architecture

## What runs today

Launching WidgetHost can start the local TelemetryService in the signed-in user's session. Hiding the widget leaves collection active. Quitting normally asks the service to stop unless Start with Windows is enabled. A service can remain after a UI crash.

- Hardware readings, game metrics and the selected application label can reach local IPC and history. Treat the game label as personal activity. Full-screen detection can select a non-game.
- Only explicitly enabled AI providers start with the service. When supported clients and authorization are available, some use authenticated network requests to the original provider. Others query local applications, command-line tools or a local database. Review [quota acquisition](PROVIDERS_AI_QUOTAS.md) and [activity fields](AI_TELEMETRY.md) before running. A Cerith cloud account is unnecessary.
- History lives in `%LOCALAPPDATA%\Cerith\history.db`. Raw readings, aggregates, gaming sessions and observed AI events have different [retention rules](ARCHITECTURE.md#history-store). The recorder stores selected metadata including model and provider identifiers and token counts. Even compact aliases can identify a user. The database, WAL, backups and exports need the same care as other private user files. Cerith does not add database encryption.
- Quitting does not delete history. In-app retention settings and erasure are [open release work](ROADMAP.md). A local pipe restricted to the current user does not isolate other processes running as that user. Concurrent Windows sign-in isolation needs testing.

## Chart CSV writer

History previews first. The writer accepts a validated `chart.v1`
projection of plotted values, not arbitrary text, a database or manual import records.
Review checks the typed path and freezes the chart without opening any folder.
Only **Save CSV** confirms the reviewed path and starts the write. Cerith does not
remember it. The field disables clipboard actions, spell checking and prediction.
Cancel, refresh and close clear the field and request cancellation of any pending write.
Only existing directories on a drive Windows reports as fixed NTFS are supported.
UNC, network and removable drives, device paths, alternate streams, directory
reparse points and ambiguous names are refused. Use a private, unsynced folder:
files inherit its permissions. A fixed-drive classification cannot prove physical
media type, encryption, or that another app will not sync the file.

Parent handles deny write and delete sharing through publication. A new exclusive
temporary file is flushed and [renamed in place](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_rename_information)
by handle using just a filename, without reopening the parent or replacing an
existing destination. Failure cleanup targets only the temporary handle.
A crash or blocked cleanup can leave a private-data temporary file in that folder.
Cancellation after the final check does not undo a successful rename.

## Choose sources in the widget

**First run and upgrades:** no grants means **no collection**, including hardware. A
signed-in client, old history, a configured metric, startup registration or `--pid` is not
consent. Stop previous builds across all sessions before upgrading. Use a matched pair.

Open **Sources** next to History, or with the button of an empty Gaming or AI page. Each
choice says what it reads, with which sign-in or key, and whom it contacts. **Record local
history** is a separate choice. Cancel or Escape discards the draft. **Save** saves the
entire list and asks this session's
service to restart if needed. Confirmation means the matching service loaded those
permissions, not that any reading succeeded. Until confirmed, earlier collection can
continue, including requests already in flight. If another login or older version owns
the service, stop it there: Cerith then starts its own with the saved list and the notice
goes away. Merely reopening the widget does not revoke a grant. No Windows setting is required.

The shared file is `%LOCALAPPDATA%\Cerith\sources.json` (UTF-8). For example, to collect live hardware and the Codex allowance and **not** record either:

```json
{"version":1,"enabled":["hardware","codex"]}
```

Set `"enabled":[]` to allow nothing. The service reads the list at startup before
constructing collectors. Each local callback also rechecks permission while running. Cerith serializes editors via a sibling lock, checks the original
document and publishes a complete file in the same directory. It cannot synchronize with
arbitrary external editors. Stop both processes before editing manually.

| Exact name | What it permits |
| --- | --- |
| `hardware` | Local hardware discovery and sensor readings. |
| `gaming` | PresentMon and selected application activity, including foreground detection unless a PID is specified. |
| `codex`, `cursor`, `zcode`, `opencode-go`, `command-code` | Each name independently permits the corresponding client's local authorization lookup and authenticated quota requests. |
| `antigravity` | Retired grant. No process discovery, credentials or requests. Existing IDs report unavailable; no replacement is enabled. |
| `ark-coding-plan`, `ark-agent-plan`, `github-copilot`, `kiro`, `qoder-cn` | Each independently permits its CLI integration, which may contact the provider. |
| `opencode-activity` | Local activity database reads, independent of OpenCode Go quota access. |
| `claude-callback` | Shared plan windows from Claude Code. While its card is on screen, about every 30 minutes, and on each press of **Refresh**, Cerith runs your installed `claude` once, [outside any project and without hooks or plugins](CLAUDE_STATUSLINE_CALLBACK.md#refresh-on-request); it contacts Anthropic with its own sign-in, which Cerith does not read. Also receives an optional status line you set up yourself. Never installs a hook or replaces a status line. |
| `claude-statusline`, `claude-usage-report` | Each reads one local quota snapshot: shared windows or an explicit weekly report, respectively. Neither installs a hook or starts Claude. |
| `antigravity-callback` | Known quota pools from the Antigravity CLI. While its card is on screen, about every 30 minutes, and on each press of **Refresh**, Cerith runs your installed `agy usage --json` [once](ANTIGRAVITY_STATUSLINE_IMPORT.md#refresh-on-request); it contacts Google with its own sign-in, which Cerith does not read. Also receives an optional [status line](ANTIGRAVITY_STATUSLINE_IMPORT.md#passive-callback-boundary) you set up yourself. No RPC or settings change. |
| `antigravity-cli`, `antigravity-statusline` | Each reads a separate local group snapshot. No CLI invocation, status-line setup or account access. |
| `muse-import`, `kimi-snapshot` | Each reads only its own reduced, locally supplied quota observation. |
| `deepseek-balance-import` | Read private API money amounts (USD or CNY) from a local snapshot. No token, account access or network request. |
| `history` | Open or upgrade the history writer and record **all** enabled sources; never turns on another source. |

[Manual imports](QUOTA_IMPORT_COVERAGE.md) are unverified. Only the explicit
`--import <grant> --commit` step writes an observation; it does not enable
the reader. The preview can contain private amounts. Keep it out of shared
terminals and logs. A reader checks only its file under
`%LOCALAPPDATA%\Cerith\imports`. Expiry stops display as a current reading;
it does not delete the file, history or backups. An older build that does
not recognize a new grant will reject the whole settings list.

Disabling recording does not delete data or prevent manually viewing existing history.
There is not yet a per-source recording filter. Do not enable `history` if any active
source should remain live-only. For easier recovery, stop both processes and back up the
database and sidecars before enabling recording after an upgrade.

The file is limited to 4096 bytes. Names are case-sensitive. Unknown fields or names,
duplicates, malformed content and unsupported versions invalidate the entire file.
Missing, unreadable or invalid settings leave every source disabled **at startup**;
the local pipe remains available. The selector does not overwrite unknown or damaged
settings. Back up the file and repair it before trying again. Reparse points for the
Cerith folder or file are unsupported. These controls are preferences, not a security
boundary against other processes running as this user.

## Secrets

Never store raw secrets in:

- repository;
- logs;
- screenshots;
- SQLite;
- telemetry history;
- crash reports.

Use Windows credential facilities for supported secrets.

## Provider authentication

Prefer read-only reuse of official local authentication where legally/technically appropriate.

Never expose provider credentials through plugin APIs by default.

## Logs

Sanitize:

- tokens;
- cookies;
- authorization headers;
- personal identifiers when unnecessary;
- raw provider payloads containing private information.

## Plugins

Plugins are a future trust boundary.

Public plugin design should include:

- declared permissions;
- install source;
- signature/hash metadata;
- disable/remove;
- diagnostics.

## Network

Use:

- TLS;
- bounded responses;
- timeout;
- backoff;
- explicit user-agent;
- no arbitrary untrusted endpoint execution.

## Diagnostic sessions

Future Test / Diagnostic Session capture is explicit, bounded and user-initiated.

By default it stays local and may record all Cerith-observable metric samples for the selected session plus the sanitized diagnostics needed to interpret them. It must not expand "capture everything" into unrestricted collection of:

- credentials or secrets;
- cookies or authorization material;
- arbitrary process command lines;
- unnecessary file-system paths;
- unrelated window titles;
- unrelated user activity;
- raw private provider payloads.

The UI should clearly indicate when capture is active. Before export, the bundle should be inspectable and have a defined schema/content inventory. External comparison traces are imported or referenced deliberately; Cerith does not silently upload session data to a third party.

## Product analytics

No analytics by default.

If telemetry is ever added, it must be explicit, minimal, inspectable and opt-in.

## AI provider metadata

Check the grants in `SourcePermissions.Supported` against service startup and the preview, callback and import paths. Use synthetic identities, malformed replies and unique markers. Inspect printable records, error codes, labels and recorded events. A private alias can look like a valid identifier.

| Routes reviewed | Boundary to preserve |
| --- | --- |
| Codex, Cursor, both Ark plans, GitHub Copilot, Kiro, OpenCode Go, Qoder CN and the older disabled Antigravity route | Keep credentials, account keys, nested JSON and CLI replies out of diagnostics. Use fixed metric names and local reason codes. |
| Mistral billing, OpenRouter daily and Claude Desktop | Keep account and cache details out of errors and labels. Do not equate an unreadable source with zero. |
| Claude and Antigravity callbacks, client refresh and all seven manual import routes | Project only the supported fields. Reject extra account fields in manual previews before writing an envelope. Test callbacks separately because their input can contain unrelated client data. |
| ZCode and Command Code | Publish only recognized subscription labels. A prefix alone cannot establish the plan. See [provider contracts](PROVIDERS_AI_QUOTAS.md). |
| OpenCode activity | Protect identifiers before formatting or storing observations. Use the same [public labels](AI_TELEMETRY.md) when querying historical events and raw identifier samples. |

The review used code and synthetic fixtures. It does not cover live accounts, all possible response variations or an upgrade of a personal profile.
