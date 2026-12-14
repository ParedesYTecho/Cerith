# Open work

Pick one independently verifiable outcome. [Roadmap](../docs/ROADMAP.md) defines stage dependencies and release gates. Use PRs for completed work. Work needing physical evidence can run alongside other tasks.

## P0 · Reliability and privacy before expansion

- **CER-M6-005 · Writer ownership.** PR #107 integrated per-store exclusion and scoped control (D-038). Verify simultaneous Windows logins on disposable profiles: same account across sessions, distinct accounts, repeated launch, activation, shutdown, crash recovery and upgrade from the prior pair. Synthetic contexts cannot establish actual logon isolation.
- **CER-M5-005 · Recorded identity.** #109 integrated the v5 catalog with separated observation identity (D-039). Verify History selection after rediscovery, earlier versions and account changes with disposable profiles. Do not assume continuity across restarts. Confirm physical adapter substitution and validate the WinUI selector before distribution.
- **CER-M5-006 · Recording health.** #112 integrated bounded recording, live health and isolated failure regressions. Confirm actual denied access, disk pressure and abrupt recovery on a disposable profile. #112 already exercises a consistent WAL read snapshot when session headers and statistics change during iteration. Validate across actual processes on a disposable account without duplicating that regression.
- **CER-M3-007 · Source permission.** #110 and #111 integrated sanitized provider metadata and individually controlled opt-in. Confirm consent behavior on a fresh and upgraded disposable profile. Recheck all provider ToString, error, alias and event metadata paths with secret canaries. Keep custom or managed Codex routes unsupported until an independently validated acquisition path exists. Never silently send credentials to an override.
- **CER-M1-005 · Trust sensor timestamps.** LHM may keep a value after a native read fails. Compare failure and recovery with a verified API. #108 corrected freshness behavior in software; confirm multiple packages and groups without guessing. For NIC rates test one-direction counter resets, reconnects and actual monotonic timer frequency.
- **CER-M6-004 · Real day.** Run the published pair on a standard account with a real game and eligible AI activity. Follow [performance](../docs/PERFORMANCE.md). Check false positives from video, app switches, rejected PID reuse, launcher handoff, sleep and service restart. Compare sessions with independent start/stop evidence. Keep protected and windowed game limitations explicit.

## CER14 candidate journeys

- Qualify display interval readings against the pinned PresentMon reference and a real disposable game session. The earlier average includes zero intervals for discarded frames. Keep historic series intact, distinguish the separately defined P1, and do not claim equivalence to external benchmark tools.
- Use #158 to confirm physical game session attribution through focus changes and verify that a slowdown, its data gaps and the history preview agree. Validate the accessible history interaction on the candidate.
- Exercise every viable automatic quota route through Cerith with explicit source opt-in and no prompts, spend or import step. Validate the account reset separately from category clocks and never treat local activity as remaining quota. Record reset-window and freshness semantics; distinguish real readings, fixtures and missing-client guidance.
- Validate a compact mode, an opt-in external overlay, a responsive second-screen panel and editable presets on the shared metrics contract. Check focus, click-through, mixed DPI and display unplug/replug; record measured cost and unsupported paths.
- Compare visible and hidden pair measurements from the same verified candidate. Preserve the 24-hour use test and standard-account clean installation as separate gates; a portable fixture is not either one.

## P1 · Next user journeys

- **CER-M7-002 · Session drill-down.** #113 and #122 added native selection, retained series, accessible keyboard points and preview. Verify real-game attribution, long lists and range behavior on a disposable profile before distribution.
- **CER-M7-003 · AI analysis.** #118 displays duration where explicitly supplied and #126 adds a bounded list of unverified imported observations. Keep reset boundaries separate from activity. Complete time, model and source filters, retention controls and exact range export. Separately validate the confirmed chart CSV flow with the keyboard and different physical DPI; the chart export intentionally excludes private quota imports and callbacks. No inferred billing or totals across missing coverage.
- **CER-M8-001 · Local activity.** OpenCode polls only the latest eligible message and `ai_event(source, at)` cannot disambiguate same-millisecond activity. Define idempotent event identity before totals. Qualify Codex then Claude Code with versioned synthetic fixtures, copied roots, forks, replay and privacy review. Reject prompt, file path and response retention. Revisit namespaced identifiers without admitting arbitrary text.
- **CER-M8-002 · Standard account coverage.** Validate first-party volume free space, network byte rates and battery status. #156 added uptime; verify its display and history in the candidate. Preserve absent devices and user-available versus total free bytes.
- **CER-M4-019 · Setup and accessibility.** Try a source health view, keyboard-first composition, long localized values, high contrast, reduced motion, screen reader and startup without focus theft. Validate time to a useful reading.
- **CER-M4-020 · Lifecycle.** Test tray actions, Explorer restart and authorized sign-in startup on a test profile. Check shutdown and restart with the service already running.
- **CER-M4-021 · Physical DPI.** Reproduce the reported sparkline range clipping at 144 DPI and minimum size. Verify mixed-scale compact restore, which may restore the old pixel bounds. Keep this open until physical validation.

## Distribution and owner choices

- **CER-M12-001.** #115 and #121 integrated repeatable package/notice checks. Complete the notice bundle including MPL file checks. Exercise the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) on a clean Windows profile. Verify future-schema behavior and restore procedures before rolling out upgrades.
- Owner decisions remain on name and mark clearance, security alert settings, signing and distribution. Confirm secret scanning, push protection and Dependabot alerts directly in GitHub before changing them. Do not change branch protections.

M9–M11 scope and later experiments are in [ROADMAP](../docs/ROADMAP.md). Keep this list focused on executable work.
