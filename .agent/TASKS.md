# Open work

Pick one independently verifiable outcome. [Roadmap](../docs/ROADMAP.md) defines stage dependencies and release gates. Use PRs for completed work. Work needing physical evidence can run alongside other tasks.

## P0 · Reliability and privacy before expansion

- **CER-M6-005 · Writer ownership.** PR #107 integrated per-store exclusion and scoped control (D-038). Verify simultaneous Windows logins on disposable profiles: same account across sessions, distinct accounts, repeated launch, activation, shutdown, crash recovery and upgrade from the prior pair. Synthetic contexts cannot establish actual logon isolation.
- **CER-M5-005 · Recorded identity.** Local `fix/cer-m5-005` isolates recorded series in schema v5 (D-039). Verify History selection after rediscovery, earlier versions and account changes with disposable profiles. Do not assume continuity across restarts. Confirm physical adapter substitution and validate the WinUI selector before distribution.
- **CER-M5-006 · Recording health.** Wait for CER-M5-005 integration before changing HistoryStore. Surface last successful commit and maintenance failure alongside the live loss counters. Verify recovery after denied access, full disk, busy WAL, crash and resume. Bound work under sustained queue pressure. Confirm reader isolation when session summaries change mid-query.
- **CER-M3-007 · Source permission.** Review default activation before distribution. Make network and local history behavior discoverable and individually controllable. Recheck all provider ToString, error, alias and event metadata paths with secret canaries. Keep custom or managed Codex routes unsupported until an independently validated acquisition path exists. Never silently send credentials to an override.
- **CER-M1-005 · Trust sensor timestamps.** LHM may keep a value after a native read fails. Compare failure and recovery with a verified API. Cover multiple processor packages and groups without guessing. For NIC rates test one-direction counter resets, reconnects and actual monotonic timer frequency.
- **CER-M6-004 · Real day.** Run the published pair on a standard account with a real game and eligible AI activity. Follow [performance](../docs/PERFORMANCE.md). Check false positives from video, app switches, rejected PID reuse, launcher handoff, sleep and service restart. Compare sessions with independent start/stop evidence. Keep protected and windowed game limitations explicit.

## P1 · Next user journeys

- **CER-M7-002 · Session drill-down.** Select a session, constrain range, show retained resolution, units, gaps and synchronized series. Explain rolling P1. Check first confirmed and last recorded boundaries, clock changes, many sessions and keyboard navigation. Limit session reads to what the UI displays.
- **CER-M7-003 · AI analysis.** Show reset boundaries and observed activity separately. Provide time, model and source filters. Add local retention controls, safe preview and range export. No inferred billing or totals across missing coverage.
- **CER-M8-001 · Local activity.** OpenCode polls only the latest eligible message and `ai_event(source, at)` cannot disambiguate same-millisecond activity. Define idempotent event identity before totals. Qualify Codex then Claude Code with versioned synthetic fixtures, copied roots, forks, replay and privacy review. Reject prompt, file path and response retention. Revisit namespaced identifiers without admitting arbitrary text.
- **CER-M8-002 · Standard account coverage.** Validate first-party volume free space, network byte rates, uptime and battery status. Preserve absent devices and user-available versus total free bytes.
- **CER-M4-019 · Setup and accessibility.** Try a source health view, keyboard-first composition, long localized values, high contrast, reduced motion, screen reader and startup without focus theft. Validate time to a useful reading.
- **CER-M4-020 · Lifecycle.** Test tray actions, Explorer restart and authorized sign-in startup on a test profile. Check shutdown and restart with the service already running.
- **CER-M4-021 · Physical DPI.** Reproduce the reported sparkline range clipping at 144 DPI and minimum size. Verify mixed-scale compact restore, which may restore the old pixel bounds. Keep this open until physical validation.

## Distribution and owner choices

- **CER-M12-001.** Complete the notice bundle including MPL file checks. Exercise the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) on a clean Windows profile. Verify future-schema behavior and restore procedures before rolling out upgrades.
- Owner decisions remain on name and mark clearance, security alert settings, signing and distribution. Confirm secret scanning, push protection and Dependabot alerts directly in GitHub before changing them. Do not change branch protections.

M9–M11 scope and later experiments are in [ROADMAP](../docs/ROADMAP.md). Keep this list focused on executable work.
