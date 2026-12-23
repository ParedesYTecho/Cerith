# Cerith release roadmap

The release should let a Windows user install Cerith, understand what is collected, see what is happening, investigate an incident and remove Cerith without losing control of their data. No stable release yet. D-036 replaces the historical sequence. Open work lives in [.agent/TASKS.md](../.agent/TASKS.md). Evidence belongs in PRs.

## Execution order

1. **P0.** Protect recorded data, user privacy and process reliability. These issues block a public build. Run the M5/M6 day test in parallel with independent work. Fix any loss or disclosure before expanding the affected source.
2. **P1.** Make history explain a real session, add verifiable local AI activity and close non-elevated hardware gaps. Build first-run and packaging prototypes early so a clean Windows profile informs the design. M7 and M8 can alternate after their individual prerequisites.
3. **P2.** Deliver an optional overlay, local rules and personalisation after their inputs are stable. Apply the visual and accessibility bar to every PR now. Release decisions require M12 evidence.

Pick the smallest vertical slice with a reproducible user outcome. The exits below constrain behaviour. Choose the simplest implementation supported by evidence and revise an ADR if the trade-off changes. No percentages of completion based on source counts.

## Foundations on main

| Stage | Delivered | Boundary to preserve |
| --- | --- | --- |
| M0 · contracts | Registry, MetricId, snapshots, bounded bus and local IPC | State, confidence, units, source and observation time remain distinct. |
| M1 · hardware | LHM sensors and Windows memory | Topology, drivers and permissions limit availability. No driver installation or blanket elevation. |
| M2 · gaming | PresentMon display interval rate and mean, rolling P1 and application label | Source limitations and the exact statistic are in [METRICS](METRICS.md). |
| M3 · AI | Opt-in provider quotas and a bounded OpenCode activity reader | Research coverage does not imply live account verification. See [AI telemetry](AI_TELEMETRY.md) and [quotas](PROVIDERS_AI_QUOTAS.md). |
| M4 · widget | Configurable WinUI readouts, bar, ring, sparkline, compact mode and tray | Physical DPI, contrast and long-value checks carry into M11. |

## M5 and M6 · Trustworthy recording and unattended operation · P0

**Depends on M0–M4.** SQLite raw, minute and hour tiers, sessions and observed AI events are implemented. The app starts the user-level service and offers optional sign-in startup. The full-day exit remains open.

- Verify queue overflow, late arrivals, duplicates, partial retention, power loss, lock contention, access denied, corruption, forward schema and recovery. Make failures visible to the user. Protect writer ownership across concurrent Windows logins. Scope IPC consistently with instance identity.
- Persist enough descriptor and device identity to prevent unit or adapter changes from joining unrelated series. Keep identifiers local and opaque. Preserve v4 exact Decimal raw reads and approximate aggregates when exporting.
- Verify sleep/resume, service restart, sign-in, tray recovery, game detection, focus changes and offline operation. Measure the current visible and hidden pair separately.

**Close when** a real day including a game and an eligible AI source has a reconciled timeline and bounded storage. Record CPU, private memory, working set, wakeups, drops, row rates and database plus WAL growth in [performance](PERFORMANCE.md). Any absent source gets a dated limitation and a reproducible follow-up. A short run cannot certify the day.

## M7 · Analysis · P1

**Depends on M5 read APIs.** History is available from the widget and tray. It draws numeric series and recent sessions. The following slices can ship separately.

1. Select a gaming session and compare synchronized CPU, GPU and frame measurements, showing observed coverage and gaps. Separate whole-session frame statistics from summaries of rolling values.
2. Inspect allowance windows and resets by account boundary. Show local activity separately by source, model and interval, with explicit deduplication and completeness. Never infer usage across resets or missing samples. Label any price estimate with currency, schedule and date.
3. Inspect source, unit, confidence, state and age for each series, including historical-only metrics. Add keyboard point navigation and a table alternative. Add a range or session export with preview, CSV formula safety, UTC offsets and schema version.
4. Expose retention, per-source switches and explicit deletion with scope and confirmation. Confirm pausing recording and removing a source preserve the chosen data policy.

**Close when** a user can investigate yesterday's slow session, explain a weekly quota reset and export only the chosen range. Tests cover sparse data, no history, mixed resolutions, clock changes, DST, large files and UI responsiveness during reads.

## M8 · Source coverage · P1

**Depends on M0 contracts and M5 identity.** Each new source needs a versioned evidence trail, permission boundary, safe fixtures and a consumer. Use the [implementation comparisons](REFERENCE_PROJECTS.md#implementation-review-for-the-public-build).

- **AI.** Qualify Codex response events, then Claude completed messages. Define optional counts and opaque event identity before accumulating activity. Verify forks, compaction, copy, replay, rotation, provider outages and account changes. Enable a new quota only with independent semantic evidence.
- **Hardware.** Prioritise non-elevated volume capacity, NIC byte deltas, battery and uptime. Validate adapter stability, counter resets and hotplug. Then evaluate vendor clocks, energy, temperature and identified fan channels. Keep power units, percentage and RPM separate.
- **Gaming.** Compare per-swap-chain frame intervals with an independent trace. Surface presentation, display, latency, pacing and P0.1 only with adequate source coverage. Do not infer frame generation. Offer bounded local diagnostics with inspected exports.

**Close when** the agreed Windows source set works end to end from discovery to history, an unavailable source leaves other domains working and every deferred source has a reason and trigger. No blanket parity claim.

## M9 · Additional surfaces · P2

**Depends on M4 bindings and M6 target identity.** First build a foreground-only, non-activating external overlay with explicit enablement, click-through and an immediate hide action. Use one subscription per distinct metric. Document unsupported exclusive full screen and protected games. Evaluate Game Bar or a taskbar surface only after testing supportability.

**Available:** the [dashboard](UI_UX.md#dashboard) shows both workspaces together, larger, on any display. The tray's ten-second overlay preview draws sample data over Cerith only.

**Live game overlay not implemented.** The [live binding](ARCHITECTURE.md#widgethost-local-composition-cer-m4-006) clears silent frame readings. That is not evidence of focus. A [selected game](METRICS.md#automatic-target-selection-d-034) can keep publishing after Alt-Tab. Process lifetime checks stay inside the service. Neither the application label nor an open history session identifies the current foreground window. Before drawing, require opt-in and a short-lived, revocable foreground check tied to the proven target and observation. Keep raw process and window identifiers out of IPC and history. Hide on [unknown foreground](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getforegroundwindow), target change, conflicting evidence, expiry or revocation. Exclusive, protected and unverified modes remain unsupported.

For the future external window, require [WS_EX_NOACTIVATE](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles), [SWP_NOACTIVATE](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos) on show and reposition, and a [layered window with WS_EX_TRANSPARENT](https://learn.microsoft.com/en-us/windows/win32/winmsg/window-features#layered-windows) for mouse pass-through. Never activate it programmatically. These contracts do not replace physical focus and input tests.

**Close when** a supported game keeps focus, input and frame delivery through Alt-Tab, DPI change and target exit. Compare frame times with the overlay off and on under the same workload. Disable unsupported paths safely. No process injection.

## M10 · Rules and profiles · P2

**Depends on M0 state semantics and M7 queries for historical rules.** [Threshold previews and session-only alerts](THRESHOLD_ALERTS.md) already support hold time, hysteresis, cooldown and quiet hours. Make the last evaluation understandable even when no alert fires. Define precedence for manual, gaming, coding and desktop profiles. Persist only validated rules. No command execution.

**Close when** replayed fixtures produce deterministic transitions across gaps, stale data, restarts and sleep. A user can preview, disable, reset and recover a profile without notification storms.

## M11 · Identity, accessibility and personalisation · P1 throughout, P2 editor

**Depends on M4 and M7.** Build a native Home around the [Gaming and AI workspaces](PRODUCT_SPEC.md#two-monitoring-workspaces) with useful presets, source health, compact views and inspectable details. Reuse shared type, spacing, state and motion tokens. Preserve the orbital mark pending clearance. Make setup and configuration keyboard-first. Test before deciding whether a canvas adds value over a simpler ordered editor.

**Close when** a fresh user reaches a real reading or an actionable explanation without setup guesswork. Measure time to first useful view against the 30-second target. Verify light, dark, high contrast, reduced motion, localized long values, text scaling, 100–200% DPI, mixed displays and screen reader navigation. Validate undo or cancel and corrupt layout recovery.

## M12 · Public distribution · P0 release gate

**Prototype after M6. Release after evidence from M5–M11.** [Local package rehearsal](LOCAL_INSTALL_QA.md) switches portable files only. Choose package and runtime deployment using a clean standard-user VM. Test the chosen installer, current and missing runtime, optional PresentMon, first-run source disclosure and controls, upgrade, rollback and uninstall with a data-retention choice. Treat elevation as a separate decision. No silent administrator requests. Establish signed update provenance and an incident response path before shipping updates.

**Close when** the [release checklist](../PUBLIC_READINESS_CHECKLIST.md) passes on the exact candidate. Include dependency licences, notices and corresponding source, owner clearance for name and signing, sanitized diagnostics, reproducible performance results and a documented support matrix. Any feature cut from the public scope needs an explicit recorded decision. Publishing, purchasing and signing require separate authorization.

## Beyond this release

Remote displays, multi-PC sync, public extension SDK, marketplace and hardware control remain outside the release. Preserve local operation without a Cerith account.
