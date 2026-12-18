# Verification on Windows

[AGENTS.md](../AGENTS.md) defines merge requirements. Mark each material check PASS, FAIL, BLOCKED or NOT RUN, with scope. If hardware is missing, keep the limitation in the relevant contract and the [open tasks](../.agent/TASKS.md). Never substitute a synthetic fixture for a physical check.

## Automated checks

Run a focused failing test first for a change in behavior. Then build Release and run the complete solution. Inspect the executed counts and any skips, including localised output. CI runs Core, Telemetry and Integration separately.

| Risk | Evidence |
| --- | --- |
| Contracts | Validate kind, unit, source, confidence, observation time and all states. Include valid zero, unlimited, stale, invalid, non-finite, overflow and missing metadata. |
| Providers | Start with first-party semantics, a pinned version, synthetic edge cases and an independent comparison where available. Exercise partial fields, resets, ownership changes, failed authorization, Retry-After, bounded input, cancellation and credential redaction. Avoid real tokens and paid requests. |
| Timers and concurrency | Signal actual timer registration before advancing a manual clock. A publication alone does not establish registration. Let PeriodicTimer construction finish before injecting timestamp faults. A failure during construction has caused finalizer crashes on .NET 10.0.12. Synchronize on events, with a bounded watchdog for stalls. |
| IPC | Exercise real Windows pipes. Check one subscription per distinct id, missing and late descriptors, mismatched kind, blocked handshake and writes, quiet streams, cancellation of shared attempts, disconnect, subscriber removal and reconnect. Verify that one stalled consumer cannot block all producers indefinitely. |
| Recording | Use temporary real SQLite files. Check one-writer behavior, queue saturation, malformed catalogs, migration rollback, late samples, replay, mixed retention, partial buckets, duplicate session and activity events, gaps and distinct observed times. Recover after unclean stop. Verify readers see consistent rows. |
| Privacy | Send canary strings through errors, formatting, IPC, persisted samples and exports. Inspect screenshots and artifacts manually. Review the change from a second context for sensitive paths. |

## Native journeys

1. Publish locally on Windows with `./publish.ps1`. Run `publish\Cerith.WidgetHost.exe` with `--theme=dark` and `--theme=light`. With a secondary monitor use `--secondary-display`. With only a primary display, the request exits without opening or activating a window, even if Cerith is already running. A normal second launch still brings the existing window forward. Prefer a disposable test profile for sign-in, account and layout tests. Preserve any pre-existing processes and files.
2. Check startup without service, with a running service and with missing PresentMon. Check two launches, UI exit, service crash and restart. Wait for actual state changes. Verify Unavailable on transport loss, retained known units, and recovery without stale values becoming Fresh.
3. Exercise overview, paging, details, compact pin and expand, configuration cancel, save/rebind/reopen, invalid settings, concurrent saves and corrupt layout recovery. Verify long labels, large values, status codes, real zero and data gaps. Check bounded bars, rings, traces, stale behavior and an empty final row. Verify rendered geometry after transitions.
4. Open History from the widget and tray. Check an empty store, unavailable store, raw and aggregate ranges, refresh and close during reads. Ensure missing intervals stay empty, counts match SQL, mean is sample-weighted, and units and local times are unambiguous. Confirm that sessions overlap the selected range. Run a real game and compare the selected process against a separate frame trace.
5. Check default and minimum sizes and scroll to the final component. Measure all four bounds of its range text against the client and viewport, including the reported large-value case at physical 144 DPI. Check 100–200% scaling, negative coordinates, changing monitors, unplug, restore, taskbar layout and Explorer restart. Confirm actual DPI and window state.
6. Verify keyboard focus and order, accessible names, high contrast, text scaling, reduced motion and screen reader behavior. Inspect actual rendered pixels as well as UI Automation. Managed integration tests exercise logic linked from WidgetHost, without instantiating the WinUI controls.

## Diagnostics and performance

Use the [measurement protocol](PERFORMANCE.md). A bounded diagnostic run should record versions, observation timestamps, cadence, source state, sanitized failure codes and explicit start/stop boundaries. Use minimal target identity. Align clocks and units with an independent trace. Investigate disagreements and report limitations. Keep raw logs, layouts and machine details private.

[Earlier validation procedures and observations](https://github.com/ParedesYTecho/Cerith/blob/9b09b4d4c0f322e334fc10adfa377c5a6ff45420/docs/TESTING_QA.md) remain available for reproducing historical comparisons.
