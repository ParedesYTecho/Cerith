# State

Rewritten 2026-12-12. Direction and release gates are in [ROADMAP](../docs/ROADMAP.md) and D-036. Work through [TASKS](TASKS.md) in priority order, one independently mergeable outcome at a time.

## On main

- Native Windows .NET 10, GPL-3.0-or-later with the Windows exception. Public source, developer build only. No signed installer or stable binary release.
- WidgetHost owns tray, live and compact views, configuration and one on-demand History window. It supervises a separate user-context TelemetryService. Start with Windows is optional. No service installation, elevation, driver or browser UI.
- Providers publish by MetricId through MetricBus to bounded local IPC and the history recorder. The SQLite v4 writer records observations, numeric aggregates, gaming sessions and observed OpenCode activity. Live diagnostics report dropped and rejected samples. Keep a backup before upgrade for older readers. No retrospective recovery of already discarded detail.
- M0–M4 foundation delivered with documented limits. M5 and M6 implementation available. A real day of use including a game is still required. M7 started with the numeric History window, sample statistics and recent sessions. Session and AI drill-down, export and retention controls remain open.
- AI coverage and qualification limits are in AI_TELEMETRY.md and PROVIDERS_AI_QUOTAS.md. An installed client alone does not establish a safe quota route. The sole local activity reader observes the latest eligible OpenCode message and can miss intervening events.

## Verification limits

- No claim of complete gaming detection, anti-cheat compatibility, CPU non-regression or day-long storage cost. Sensor freshness and device identity still need evidence. The whole visible pair exceeds the original memory target on the measured host.
- The live overview with recent percentage traces and the History window have run in both themes at default and minimum sizes at 96 DPI. Physical 144 DPI sparkline clipping and mixed-monitor restoration remain open. The brand is provisional.
- Keep the user's existing research branches and local data intact. Avoid changing startup or account settings during validation.

## Workflow

AGENTS.md is canonical. Lead selection depends on risk and available capabilities. Any capable agent can plan and implement. Use one read-only independent review for high-risk changes. Use gh with the existing Protect Main ruleset, no bypass. No product dependency on a skill, graph, hook or MCP server.
