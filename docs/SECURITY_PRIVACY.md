# Security & Privacy Architecture

## What runs today

Launching WidgetHost can start the local TelemetryService in the signed-in user's session. Hiding the widget leaves collection active. Quitting normally asks the service to stop unless Start with Windows is enabled. A service can remain after a UI crash.

- Hardware readings, game metrics and the selected application label can reach local IPC and history. Treat the game label as personal activity. Full-screen detection can select a non-game.
- Registered AI providers start with the service. When supported clients and authorization are available, some use authenticated network requests to the original provider. Others query local applications, command-line tools or a local database. Review [quota acquisition](PROVIDERS_AI_QUOTAS.md) and [activity fields](AI_TELEMETRY.md) before running. A Cerith cloud account is unnecessary.
- History lives in `%LOCALAPPDATA%\Cerith\history.db`. Raw readings, aggregates, gaming sessions and observed AI events have different [retention rules](ARCHITECTURE.md#history-store). The recorder stores selected metadata including model and provider identifiers and token counts. Even compact aliases can identify a user. The database, WAL, backups and exports need the same care as other private user files. Cerith does not add database encryption.
- Quitting does not delete history. Source-by-source controls, retention settings and in-app erasure are [open release work](ROADMAP.md). A local pipe restricted to the current user does not isolate other processes running as that user. Concurrent Windows sign-in isolation needs testing.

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

By default it stays local and may record all Cerith-observable metric samples for the selected session plus the sanitized diagnostics needed to interpret them. It must not expand “capture everything” into unrestricted collection of:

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
