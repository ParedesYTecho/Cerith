# Security & Privacy Architecture

## What runs today

Launching WidgetHost can start the local TelemetryService in the signed-in user's session. Hiding the widget leaves collection active. Quitting normally asks the service to stop unless Start with Windows is enabled. A service can remain after a UI crash.

- Hardware readings, game metrics and the selected application label can reach local IPC and history. Treat the game label as personal activity. Full-screen detection can select a non-game.
- Only explicitly enabled AI providers start with the service. When supported clients and authorization are available, some use authenticated network requests to the original provider. Others query local applications, command-line tools or a local database. Review [quota acquisition](PROVIDERS_AI_QUOTAS.md) and [activity fields](AI_TELEMETRY.md) before running. A Cerith cloud account is unnecessary.
- History lives in `%LOCALAPPDATA%\Cerith\history.db`. Raw readings, aggregates, gaming sessions and observed AI events have different [retention rules](ARCHITECTURE.md#history-store). The recorder stores selected metadata including model and provider identifiers and token counts. Even compact aliases can identify a user. The database, WAL, backups and exports need the same care as other private user files. Cerith does not add database encryption.
- Quitting does not delete history. In-app source controls, retention settings and erasure are [open release work](ROADMAP.md). A local pipe restricted to the current user does not isolate other processes running as that user. Concurrent Windows sign-in isolation needs testing.

## Choose sources before starting

**Upgrade change:** without a settings file, only live hardware starts, even if an older
build recorded history or used a signed-in client. Neither an installed client, an existing
database nor `--pid` grants permission. Only enable sources you want to use.

Create `%LOCALAPPDATA%\Cerith\sources.json` as UTF-8. For example,
to collect live hardware and the Codex allowance and **not** record either:

```json
{"version":1,"enabled":["hardware","codex"]}
```

This is the entire list, not additions to a default. Set `"enabled":[]` for no sources. The service
reads the file once at startup, before constructing collectors. To change it, stop both the
widget and TelemetryService, edit the file, then restart. Hiding or reopening a widget
attached to a running service does not revoke a grant. No Windows setting is required.

| Exact name | What it permits |
| --- | --- |
| `hardware` | Local hardware discovery and sensor readings. |
| `gaming` | PresentMon and selected application activity, including foreground detection unless a PID is specified. |
| `codex`, `cursor`, `zcode`, `opencode-go`, `command-code` | Each name independently permits the corresponding client's local authorization lookup and authenticated quota requests. |
| `antigravity` | Local process discovery and authenticated requests to the running client. |
| `ark-coding-plan`, `ark-agent-plan`, `github-copilot`, `kiro`, `qoder-cn` | Each independently permits its CLI integration, which may contact the provider. |
| `opencode-activity` | Local activity database reads, independent of OpenCode Go quota access. |
| `history` | Open or upgrade the history writer and record **all** enabled sources; never turns on another source. |

Disabling recording does not delete data or prevent manually viewing existing history.
There is not yet a per-source recording filter. Do not enable `history` if any active
source should remain live-only. For easier recovery, stop both processes and back up the
database and sidecars before enabling recording after an upgrade.

The file is limited to 4096 bytes. Names are case-sensitive. Unknown fields or names,
duplicates, malformed content and unsupported versions invalidate the entire file.
A **missing** file enables hardware only. An **unreadable or invalid** file disables
all sources, including hardware, while the local pipe remains available. Repair the file
and restart to restore collection. To keep everything off, use an empty list rather
than deleting the file. The service console reports grants, not successful acquisition.
These controls are preferences
for this user, not a security boundary against other processes running as that user.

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
