# Open work

Pick one independently verifiable outcome. [Roadmap](../docs/ROADMAP.md) defines stage dependencies and release gates. Use PRs for completed work. Work needing physical evidence can run alongside other tasks.

## P0 · Reliability and privacy before expansion

- **CER-M6-005 · Writer ownership.** PR #107 integrated per-store exclusion and scoped control (D-038). Verify simultaneous Windows logins on disposable profiles: same account across sessions, distinct accounts, repeated launch, activation, shutdown, crash recovery and upgrade from the prior pair. Synthetic contexts cannot establish actual logon isolation.
- **CER-M5-005 · Recorded identity.** #109 integrated the v5 catalog with separated observation identity (D-039). Verify History selection after rediscovery, earlier versions and account changes with disposable profiles. Do not assume continuity across restarts. Confirm physical adapter substitution and validate the WinUI selector before distribution.
- **CER-M5-006 · Recording health.** Exercise denied access, disk pressure and abrupt recovery on a disposable profile. Extend #112's WAL snapshot regression to separate processes: a session header and its statistics must agree when a writer commits mid-query.
- **CER-M3-007 · Source permission.** #110 and #111 integrated sanitized provider metadata and individually controlled opt-in. Confirm consent behavior on a fresh and upgraded disposable profile. Recheck all provider ToString, error, alias and event metadata paths with secret canaries. Keep custom or managed Codex routes unsupported until an independently validated acquisition path exists. Never silently send credentials to an override.
- **CER-M1-005 · Trust sensor timestamps.** LHM may keep a value after a native read fails. Compare failure and recovery with a verified API. #108 corrected freshness behavior in software; confirm multiple packages and groups without guessing. For NIC rates test one-direction counter resets, reconnects and actual monotonic timer frequency.
- **CER-M6-004 · Real day.** Run the published pair on a standard account with a real game and eligible AI activity. Follow [performance](../docs/PERFORMANCE.md). Check false positives from video, app switches, rejected PID reuse, launcher handoff, sleep and service restart. Compare sessions with independent start/stop evidence. Keep protected and windowed game limitations explicit.

## CER14 candidate journeys

- **Play.** Replay a known trace with the [pinned PresentMon version](../docs/METRICS.md#displayed-gaming-metrics-cer-m2-001) and compare the display interval rate and mean with an independent trace of the same swap chain. Include dropped frames, gaps and focus changes; compare the longest sampled interval for the same window. Keep rolling P1 separate; a recorded arithmetic example is not a game test.
- **Investigate a slowdown.** Compare a real session's timeline, visible extrema and gaps against independent start and stop evidence. Add synchronized CPU, GPU and frame comparisons without claiming causation. Check visible and hidden costs on the same candidate before the 24-hour run.
- **Inspect AI.** Check opted-in [automatic routes](../docs/AUTOMATIC_QUOTA_ACCEPTANCE.md) through the widget and permitted history without prompts, spend or imports. Verify resets per window, expiry, owner changes and late readers. Reopen an enabled source through AI → Quotas without toggling consent or activating other providers. Verify return preserves layout trends and session alerts with permissions unchanged; compare each reported reset with the original source.
- **Personalise.** Check the Gaming layouts popup and draft restore with the physical keyboard and a screen reader at default and minimum sizes. Verify alerts disarm on explicit layout replacement. Check compact and second-screen focus, scrolling, mixed DPI and display unplug/replug.
- **Overlay.** Start with a reserved, app-owned single-chain window. Prove matching foreground and display observations, prompt revocation, click-through and cost before considering live games. A sampled foreground check cannot rule out a switch away and back. Keep ambiguous targets unsupported.

## P1 · Next user journeys

- **CER-M7-002 · Session drill-down.** #113 and #122 added native selection, retained series, accessible keyboard points and preview. Verify real-game attribution, long lists and range behavior on a disposable profile before distribution.
- **CER-M7-003 · AI analysis.** #118 displays duration where explicitly supplied and #126 adds a bounded list of unverified imported observations. Keep reset boundaries separate from activity. Complete time, model and source filters, retention controls and exact range export. Separately validate the confirmed chart CSV flow with the keyboard and different physical DPI; the chart export intentionally excludes private quota imports and callbacks. No inferred billing or totals across missing coverage.
- **CER-M8-001 · Local activity.** OpenCode polls only the latest eligible message and `ai_event(source, at)` cannot disambiguate same-millisecond activity. Define idempotent event identity before totals. Qualify Codex then Claude Code with versioned synthetic fixtures, copied roots, forks, replay and privacy review. Reject prompt, file path and response retention. Revisit namespaced identifiers without admitting arbitrary text.
- **CER-M8-002 · Standard account coverage.** Validate first-party volume free space, network byte rates and battery status. With explicit Hardware permission, verify uptime and the Windows-reported CPU frequency limit in the widget and history. Do not equate that limit with a measured clock. Preserve absent devices and user-available versus total free bytes.
- **CER-M4-019 · Setup and accessibility.** Try a source health view, keyboard-first composition, long localized values, high contrast, reduced motion, screen reader and startup without focus theft. Validate time to a useful reading.
- **CER-M4-020 · Lifecycle.** Test tray actions, Explorer restart and authorized sign-in startup on a test profile. Check shutdown and restart with the service already running.
- **CER-M4-021 · Physical DPI.** Reproduce the reported sparkline range clipping at 144 DPI and minimum size. Verify mixed-scale compact restore, which may restore the old pixel bounds. Keep this open until physical validation.

## Distribution and owner choices

- **CER-M12-001.** Integrate and recheck the separate WebView2 notice fix; reconcile remaining dependency notices, WinAppSDK redistribution terms and MPL/PawnIO source obligations against the exact artifact. Follow [portable rehearsal boundaries](../docs/LOCAL_INSTALL_QA.md). On a clean standard-user VM, test missing and installed runtimes, first launch, upgrades, schema refusal, recovery of data separately from binaries, and uninstall with a retention choice. Apply the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) to the exact candidate.
- Owner decisions remain on name and mark clearance, security alert settings, signing and distribution. Confirm secret scanning, push protection and Dependabot alerts directly in GitHub before changing them. Do not change branch protections.

M9–M11 scope and later experiments are in [ROADMAP](../docs/ROADMAP.md). Keep this list focused on executable work.
