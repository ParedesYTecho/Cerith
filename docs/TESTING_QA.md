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

## Service recovery in one Windows login

**PASS on 26 December 2026 at `d1b0ca0` (CER-M6-005).** A local Release probe linked the unchanged WidgetHost `ServiceSupervisor` and referenced Cerith.Core. It launched hidden stand-ins, with no user database, collectors or widget. Repeat on Windows as follows.

1. Use a random test account identifier and a private legacy mutex name. Have a child hold `TryClaimService` for protocol 1 and signal readiness. Try protocol 2 with the same account identifier, a different session number and a different legacy name. The second claim must fail. Opening the first legacy name must find it reserved. Close that extra handle, terminate only the disposable holder, wait for exit and verify that protocol 2 can acquire both original names.
2. With no running collector, point `ServiceSupervisor.RunAsync` at a test executable. Have it check the launch arguments and log each start in a fresh private file. The first child waits without claiming, with a fallback exit later than the 30-second claim timeout. Require its forced exit before the second start. The next child waits for the private stop byte on redirected standard input.
3. Cancel and await the supervision loop. Pass its original child process object to the static `StopServiceAsync` overload with a counting callback in place of the real service signal. Reopening the child by process ID loses the redirected pipe. Require a clean exit, one callback and exactly two starts overall.

**Quit during a stall at `9acb41c`.** Use a disposable child with the real control reader, a random account and legacy name, a private gate and a temporary history file. Send the private stop and matching scoped signal while the gate is closed. Close the parent end of the pipe before releasing the gate.

- **PASS before the claim.** No scoped endpoint answered. The buffered byte cancelled startup when the reader started after release.
- **PASS with a claim.** While synchronous work was blocked, the scoped endpoint answered. The deadline check spared the claimed process. A competing protocol could not claim and a second writer could not open the store. A reader saw the committed sample. After release the child exited cleanly and the replacement reopened that sample.
- **PASS with retry after a forced child exit.** The first immediate claim failed in the initial run. In five follow-up trials, one acquired immediately and four acquired on the next attempt after a short wait. Each replacement reopened the committed sample. A signalled process handle alone does not establish that the claim is free. Keep the supervisor's retry and never bypass the writer lease.

**Not run.** Separate Windows logins, different installed builds and a real upgrade. Protocol and session numbers were test inputs. A stop request cannot unblock arbitrary synchronous work. A permanently stalled holder can still prevent a replacement.

## Native journeys

Run the journeys your change affects. A public release needs all of them.

1. Publish locally on Windows with `./publish.ps1`. Run `publish\Cerith.WidgetHost.exe` with `--theme=dark` and `--theme=light`. With a secondary monitor use `--secondary-display`. With only a primary display, the request exits without opening or activating a window, even if Cerith is already running. A normal second launch still brings the existing window forward. Prefer a disposable test profile for sign-in, account and layout tests. Preserve any pre-existing processes and files.
2. Check startup without service, with a running service and with missing PresentMon. Check two launches, UI exit, service crash and restart. Wait for actual state changes. Verify Unavailable on transport loss, retained known units, and recovery without stale values becoming Fresh.
3. Exercise overview, paging, details, compact pin and expand, configuration cancel, save/rebind/reopen, invalid settings, concurrent saves and corrupt layout recovery. Verify long labels, large values, status codes, real zero and data gaps. Check bounded bars, rings, traces, stale behavior and an empty final row. Verify rendered geometry after transitions.
4. Open History from the widget and tray. Check an empty store, unavailable store, raw and aggregate ranges, refresh and close during reads. Ensure missing intervals stay empty, counts match SQL, mean is sample-weighted, and units and local times are unambiguous. Confirm that sessions overlap the selected range. Run a real game and compare the selected process against a separate frame trace.
5. Check default and minimum sizes and scroll to the final component. Measure all four bounds of its range text against the client and viewport, including the reported large-value case at physical 144 DPI. Check 100–200% scaling, negative coordinates, changing monitors, unplug, restore, taskbar layout and Explorer restart. Confirm actual DPI and window state.
6. Verify keyboard focus and order, accessible names, high contrast, text scaling, reduced motion and screen reader behavior. Inspect actual rendered pixels as well as UI Automation. Managed integration tests exercise logic linked from WidgetHost, without instantiating the WinUI controls.

### Recorded frame drop: from source to History

This Windows check exercises the **logic behind** Go to longest interval and Pin time, not the physical controls. It used the local development candidate `2611ed0357408d60f78c124e6dcdb171e1af2a2a` with a disposable recording. Get [PresentMonTestOutputFilename.csv from CapFrameX](https://github.com/CXWorld/CapFrameX/blob/a1feff8fcf79e165ef9a8132cbef0f4255017595/source/CapFrameX.Test/TestRecordFiles/PresentMonTestOutputFilename.csv) (SHA-256 `42a28aea36f4e7e59043922e20dc531b84fc4261d6d1b34b1a01cbccba5e3677`). Its 1,171 rows cover one swap chain; no game or personal profile is needed.

1. For an independent reference, take time in microseconds relative to the first present. For each displayed row, add `MsUntilDisplayed` to its present time; subtract consecutive display times. The longest interval is **108.477 ms**, ending **1.724950 s** after the first present.
2. Replay the exported deltas and relative timestamps into `PresentMonIntervalWindow` using a 1 MHz clock. Poll every 500 ms after the first present. Deliver rows in file order 20 ms after both their present and display time have passed; do not repair disagreements in the rounded columns. Record the provider's bus into a temporary `HistoryStore` through `HistoryRecorder`.
3. Reopen the session, select `game.frametime.display.interval.max` and call `HistoryChart.LongestIntervalIndex`. Of 13 retained readings, two overlapping windows contain the same maximum. The first is selected at **+1.975 s**, not the next at +2.475 s. Pinning the first point matches **49.52 FPS** and **20.19 ms mean**. The stored time marks the window end at millisecond precision, not the exact slow frame. Neither sample identifies a CPU/GPU cause.

In the local evidence bundle `gaming-recorded-long-cx19`, rerun `python prepare.py`, `dotnet run -c Release --project RecordedLong.csproj` and `python negative-controls.py` against the candidate assemblies. The offline P1 input there is a calculated reference, not a reading from the native DLL. In a separate live test the Intel 2.6.0 DLL tracked only an invisible WARP test surface: it reported no positive display evidence in 31 polls, so Cerith published **no P1 number**. A visible-game P1 comparison remains open.

## Diagnostics and performance

Use the [measurement protocol](PERFORMANCE.md). A bounded diagnostic run should record versions, observation timestamps, cadence, source state, sanitized failure codes and explicit start/stop boundaries. Use minimal target identity. Align clocks and units with an independent trace. Investigate disagreements and report limitations. Keep raw logs, layouts and machine details private.

[Earlier validation procedures and observations](https://github.com/ParedesYTecho/Cerith/blob/9b09b4d4c0f322e334fc10adfa377c5a6ff45420/docs/TESTING_QA.md) remain available for reproducing historical comparisons.
