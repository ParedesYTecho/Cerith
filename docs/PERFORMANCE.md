# Performance and recording budget

## Targets and evidence

Original aspirations remain near-zero sustained idle CPU, less than 50 MB always on, well below 100 MB in common use, prompt startup and negligible gaming impact. The measured WinUI process alone exceeds the memory target on the test host. No general CPU, startup or gaming non-regression claim.

### Published pair on Windows, 2026-12-12

One machine with 16 logical processors and a 96 DPI widget. Release win-x64 with the real local service, no game selected. CPU is 100 × process TotalProcessorTime delta divided by measured seconds and logical processor count. WS is working set, private is PrivateMemorySize64. Both are endpoint readings in MiB. Shared pages make summed WS unsuitable as exclusive cost.

| Build and condition | Seconds | Service CPU % | Service WS / private | Widget CPU % | Widget WS / private |
| --- | ---: | ---: | ---: | ---: | ---: |
| #92 visible | 60.06 | 0.057 | 92.5 / 44.3 | 0.028 | 157.1 / 153.0 |
| #99 visible | 60.05 | 0.267 | 87.7 / 38.0 | 0.073 | 156.1 / 186.3 |
| #103 visible after interaction | 60.05 | 0.098 | 118.9 / 71.4 | 0.039 | 168.7 / 194.6 |
| Same pair minimized | 60.04 | 0.094 | 93.7 / 45.3 | 0.033 | 170.8 / 196.5 |

The live overview measurements used the same two processes. Window visibility and minimization were verified every second. The last minute of retained samples contained 2,572 and 2,561 rows respectively. A point-in-time database and WAL size cannot establish daily growth. These are isolated runs at different times under changing host load, including an active development environment. The results cannot isolate the cost of the new overview or establish a leak.

### Published files

On 2026-12-12, two framework-dependent win-x64 Release publishes to empty folders with Windows App SDK 2.7.2 measured 87,619,053 bytes in 77 files with the umbrella package and 42,900,437 bytes in 62 files with WinUI and Runtime (D-037). The latter folder was 51.0% smaller. The files include both executables, symbols, XAML resources and notices. This measures uncompressed file lengths, excluding installed frameworks. Memory and startup need separate tests.

### Earlier findings worth retaining

- M4-002 bare WinUI control, five 12-second runs after eight seconds of warm-up, median visible working set 108.2 MiB and private bytes 132.35 MiB. Keep a single UI process and measure the incremental cost of each surface.
- M4-011 slowed absent-pipe retries. Two paired 60-second disconnected runs reduced one-core CPU by 51.3% and 48.6% with about 0.49% residual. Short connected CPU and startup signals varied. The M4-013 configuration comparison found about 41 MiB more private memory in two short pairs per condition. Attribute retained allocations and startup separately before changing frameworks.
- A D3D11 test target with PresentMon 2.6.0 produced 45 snapshots at 496–502 ms intervals and a stopped state by the next poll. No controlled gaming impact comparison. M0 loopback echo timing did not cover serialization or subscriber backpressure.
- M5's initial 268-second recorder sample produced 11,987 rows. Recheck retention using a real day before adjusting the 12-hour raw tier.
- Synthetic foreground checks at 500 ms intervals, using a fresh frame on every poll: from 0 through 5 s, the probe ran 11 times before the probation recheck and 18 times with it. An uninterrupted game was confirmed at 5 s in both cases. Losing focus during that last poll and returning at 5.5 s moved confirmation from 5 to 8.5 s. After confirmation both versions used 200 probes for 200 more polls. These are delegate counts, not Win32 latencies or a gameplay benchmark.

## Reproducible protocol

1. Use a standard Windows account and the same Release publish method, runtime, power mode, display, theme, layout, source activity and game settings. Record revision, hardware class, logical processor count and environment without personal identifiers.
2. Separate time to first paint from time to first truthful observation. Alternate baseline and candidate order over multiple fresh launches. Warm up before sustained measurement. Record elapsed time, sample count, median and spread. Verify visible, tray-hidden, minimized and disconnected states independently.
3. Sample CPU deltas, working set, private bytes, I/O and wakeups for each process, including any external capture service. Use traces only for attribution. Measure extra capture cost. Compare first page, composition, saved sparkline, open history, many subscriptions, lost service and recovery.
4. Over a real day include idle, sleep/resume, a game and an eligible AI source. Track database, WAL and checkpointed size, rows by tier, maximum queue pressure where measurable, loss and rejection counters, sessions, events and gaps. Segment on process restart. Observe before and after maintenance. Use read-only queries and publish only aggregates.
5. For gaming and overlay changes, compare matched sessions off and on. Collect frame intervals and coverage, report tail statistics, verify input and focus. Keep diagnostic capture separate from normal operation.

Use source-appropriate cadence. Batch writes, bound queues and avoid rebuilding render trees for unchanged readings. Leave diagnostics local. Full historical comparisons and protocols remain in [the pre-consolidation record](https://github.com/ParedesYTecho/Cerith/blob/9b09b4d4c0f322e334fc10adfa377c5a6ff45420/docs/PERFORMANCE.md).
