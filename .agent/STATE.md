# State

Updated 2026-12-14. Direction and release gates are in [ROADMAP](../docs/ROADMAP.md) and D-036. Work through [TASKS](TASKS.md) in priority order, one independently mergeable outcome at a time.

## On main

- Native Windows .NET 10, GPL-3.0-or-later with the Windows exception. Public source, developer build only. No signed installer or stable binary release.
- WidgetHost owns tray, live and compact views, configuration and one on-demand History window. It supervises a separate user-context TelemetryService. Start with Windows is optional. No service installation, elevation, driver or browser UI.
- Providers publish by MetricId through MetricBus to bounded local IPC and the history recorder. The local SQLite v5 catalog separates source, units, quota windows and opaque identity. It records observations, numeric aggregates, gaming sessions and observed OpenCode activity. Live diagnostics report dropped and rejected samples. Keep a backup before upgrade for older readers. No retrospective recovery of already discarded detail.
- M0–M4 foundation delivered with documented limits. M5 and M6 implementation available. A real day of use including a game is still required. M7 has a native session picker, statistics, keyboard navigation, a bounded preview of numeric history and an explicitly confirmed CSV export of the selected plot. It does not export exact source observations or readings from private imports and callbacks. Retention settings and complete AI drill-down remain open.
- AI coverage and qualification limits are in [AI telemetry](../docs/AI_TELEMETRY.md), [quota providers](../docs/PROVIDERS_AI_QUOTAS.md) and [automatic acceptance](../docs/AUTOMATIC_QUOTA_ACCEPTANCE.md). #133 adds passive 5-hour and weekly status-line reception with separate source grants. It requires the official provider callback to be configured and does not change settings or authenticate an account. An installed client alone does not establish a safe quota route. The sole local activity reader observes the latest eligible OpenCode message and can miss intervening events. #126 and #129 add seven separate manual, unverified local observations to the source selector, widget and limited history view; see [route coverage](../docs/QUOTA_IMPORT_COVERAGE.md). #127 retires the old Antigravity language-server path without enabling its replacement. #128 hardens Ark Agent and Qoder CN ownership and runs Python tests in Windows CI.
- PR #107 (D-038) is on main. A writer lease covers migration, recovery and disposal. Desktop control is scoped by account, session and protocol. Stop older pairs across all sessions before upgrading.

## Recent integration

- #108 through #112 integrated sample freshness, catalog v5, sanitized diagnostics, per-source opt-in and SQLite failure handling. #154 preserves observed history gaps; #155 saves threshold preview preferences without alerting; #156 adds Windows uptime using the existing history source identity so rollback remains readable.
- The local #156 x64 ZIP was verified against its 66-file manifest. A separate disposable Core-only fixture using the pinned #156 Core proved v4/WAL migration, restore and refusal of a newer schema. The unsigned #160 x64 candidate (2cf1f6a) passes the 67-file manifest, archive and extracted-copy checks. It was not started in the owner profile. These are not clean-account installation, signing or real-day tests.
- CER14 targets three Windows journeys: play with reliable frames, open a provider's automatic quota, and investigate a slowdown in history. #157 makes observed OpenCode activity independently browsable with bounded reads, redacted labels and a corrected view switch. #158 expires silent frame readings without reconnecting and checks foreground identity before confirming a session. #159 shows the automatic Copilot account reset separately from category clocks. In a pre-merge Windows check, the production reader, private pipe and hidden control agreed with one provider response for available percentages and the explicit account reset date. This was not a comparison with another client or physical UI validation. #160 adds an on-demand second-display panel over the existing metric subscriptions with hidden WinUI keyboard and scaling fixtures. It does not activate a game overlay or claim physical mixed-DPI support. #162 previews a non-activating sample overlay on Cerith; live game activation, editable presets and installer work remain separate.

## Verification limits

- Verify #107 on disposable Windows profiles with repeated launch, focus/activation, concurrent logins, shutdown and mixed-version upgrades. Synthetic process and mutex tests do not establish physical session behavior.
- No claim of complete gaming detection, anti-cheat compatibility, CPU non-regression or day-long storage cost. Sensor freshness and device identity still need evidence. The whole visible pair exceeds the original memory target on the measured host.
- The live overview with recent percentage traces and the History window have run in both themes at default and minimum sizes at 96 DPI. Those 96 DPI checks predate the Save CSV controls. Physical 144 DPI sparkline clipping, mixed-monitor restoration and on-screen export accessibility remain open. The brand is provisional.
- Keep the user's existing research branches and local data intact. Avoid changing startup or account settings during validation.

## Workflow

AGENTS.md is canonical. Lead selection depends on risk and available capabilities. Any capable agent can plan and implement. Use one read-only independent review for high-risk changes. Use gh with the existing Protect Main ruleset, no bypass. No product dependency on a skill, graph, hook or MCP server.
