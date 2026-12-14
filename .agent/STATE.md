# State

Updated 2026-12-14. Direction and release gates are in [ROADMAP](../docs/ROADMAP.md) and D-036. Work through [TASKS](TASKS.md) in priority order, one independently mergeable outcome at a time.

## On main

- Native Windows .NET 10, GPL-3.0-or-later with the Windows exception. Developer builds only. No signed installer or stable binary release.
- WidgetHost owns the tray, widget, configuration and on-demand History window. It supervises TelemetryService in the user's session. No service installation or elevation. Start with Windows is optional. Before upgrading, stop older pairs in every session. Desktop control is scoped by account, session and protocol. A writer lease covers migration, recovery and disposal (D-038).
- Providers publish by MetricId through MetricBus to bounded local IPC and the optional recorder. SQLite v5 separates source, units, quota windows and opaque identity. Diagnostics report dropped and rejected samples. Back up the database and sidecars before upgrading; an older reader may reject the schema.
- The [Gaming and AI workspaces](../docs/PRODUCT_SPEC.md#two-monitoring-workspaces) filter the same configured readings. Switching does not enable sources, duplicate readers or rewrite layouts. Compact and Second screen use the active workspace. The tray overlay preview shows **sample data over Cerith only**, not live gameplay.
- Under **Configure metrics**, **Gaming layouts** previews PC, game or default Gaming rows without changing AI rows, permissions or the active layout. **Restore draft** recovers the edits and selection before the first try; only **Save and apply** persists the final draft.
- [In-app alerts](../docs/THRESHOLD_ALERTS.md) are off by default. An alert on a measured percentage Text row lasts only for the current layout and session. Saving a preview preset never arms it.

## Candidate and evidence

- The unsigned portable x64 candidate at #176 (`c1f962c`) combines Gaming layouts, Longest display interval and the expanded AI Quotas page. Archive, manifest and extracted-copy checks covered all 69 files. Neither app was launched as part of packaging. [Offline switches](../docs/LOCAL_INSTALL_QA.md) between the #166 and #171 packages verified update and restore of the portable files without launching either app. This did not test installation or restore profile data. A separate #156 Core fixture covered migration, restore and refusal of a newer schema.
- **Gaming.** #158 checks foreground identity before confirming a session. #165 calculates display interval rate and mean from positive sampled intervals; #174 adds the optional longest sampled interval from the same window and source clock. This is an observed maximum, not a stutter count or cause; rolling P1 remains separate. Legacy saved rows require [explicit replacement](../docs/METRICS.md#displayed-gaming-metrics-cer-m2-001). #168 adds the minimum CPU frequency limit reported by Windows, not the current clock. Physical verification stopped before the API call because Hardware consent could not be established.
- **AI.** The Sources dialog distinguishes automatic routes, separately configured callbacks and [manual observations](../docs/QUOTA_IMPORT_COVERAGE.md). An installed client alone is not consent or evidence of a compatible account. The old Antigravity language-server route stays disabled. The temporary preview for newly enabled sources shows reported Codex, Claude Code and Antigravity CLI window resets. In the expanded AI workspace, #175 reopens **Quotas** for already enabled sources without editing the layout or granting access. #176 adds 20 reported reset fields; missing dates stay hidden, Copilot account and category resets stay separate, and billing or expiry dates are not shown as resets. A Windows check before #159 merged matched the reader, pipe and hidden control to one Copilot response. It did not compare two clients. #170 lets the widget receive expiry and account invalidations when polling is blocked (synthetic transport).
- **Kiro.** #172 (`453ed00`) republishes cached Kiro state to late subscribers without querying again or refreshing its timestamp. Tests used synthetic clients and local IPC, not a live Kiro session. See [provider contracts](../docs/PROVIDERS_AI_QUOTAS.md) and [automatic acceptance](../docs/AUTOMATIC_QUOTA_ACCEPTANCE.md).
- **History.** Select a session, inspect points, extrema and gaps, then preview and explicitly save the chart CSV. It is not an export of exact source observations, private imports or callbacks. [OpenCode activity](../docs/AI_TELEMETRY.md) is browsable separately; polling the latest eligible message can miss events and cannot establish usage totals.

## Verification limits

- Verify #107 on disposable Windows profiles with repeated launch, focus/activation, concurrent logins, shutdown and mixed-version upgrades. Synthetic process and mutex tests do not establish physical session behavior.
- Game attribution, sensor freshness, device identity, real input and mixed DPI need physical checks. No anti-cheat or performance guarantee. Earlier [measurements](../docs/PERFORMANCE.md) exceeded the memory target; measure both processes together, visible and hidden, on the same candidate.
- The 96 DPI overview and History checks predate Save CSV. Hidden native renders do not prove physical accessibility. The 24-hour session with a game and an eligible AI source, clean standard-account startup and installation recovery remain open. An unmerged packaging change checked the original WebView2 SDK license and notice in a separate 71-file QA archive. It is not in the #176 candidate. Distribution provenance, notices and corresponding source, name clearance and signing remain open.
- Keep the user's existing research branches and local data intact. Avoid changing startup or account settings during validation.

## Workflow

AGENTS.md is canonical. Lead selection depends on risk and available capabilities. Any capable agent can plan and implement. Use one read-only independent review for high-risk changes. Use gh with the existing Protect Main ruleset, no bypass. No product dependency on a skill, graph, hook or MCP server.
