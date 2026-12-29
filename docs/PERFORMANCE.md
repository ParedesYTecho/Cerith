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
| #193 visible, 2026-12-22, dark | 60 | 0.12 | 123 / 70 | 0.01 | 167 / 194 |

The live overview measurements used the same two processes. Window visibility and minimization were verified every second. The last minute of retained samples contained 2,572 and 2,561 rows respectively. A point-in-time database and WAL size cannot establish daily growth. These are isolated runs at different times under changing host load, including an active development environment. The results cannot isolate the cost of the new overview or establish a leak.

### Published files

On 2026-12-12, two framework-dependent win-x64 Release publishes to empty folders with Windows App SDK 2.7.2 measured 87,619,053 bytes in 77 files with the umbrella package and 42,900,437 bytes in 62 files with WinUI and Runtime (D-037). The latter folder was 51.0% smaller. The files include both executables, symbols, XAML resources and notices. This measures uncompressed file lengths, excluding installed frameworks. Memory and startup need separate tests.

### History gap tracking, 2026-12-29

On Windows x64, a Release .NET 10 probe compared the Core at `eabbcdf` with timestamp-aware gap tracking. Each file received 128 numeric series and 33 batches one second apart in observation time. After the initial batch, two of every eight batches were Unavailable. Each series retained 29 rows in the measured interval. The reopen case seeded one earlier value per series and closed the writer before the same workload.

Six process pairs alternated order with tiered compilation disabled. Each process discarded three warmups per case and measured eight files per case. The table shows medians across 48 files per version. File opening is outside the timings.

| Local SQLite workload | Baseline | Gap tracking |
| --- | ---: | ---: |
| New file, first append | 1.112 ms | 1.082 ms |
| New file, mean per append over the next 32 batches | 1.292 ms | 1.298 ms |
| Reopened file, first append | 0.655 ms | 0.642 ms |
| Reopened file, mean per append over the next 32 batches | 1.359 ms | 1.368 ms |
| New file, managed bytes allocated on the writer thread over those 32 batches | 112,128 | 112,128 |
| Reopened file, managed bytes over those 32 batches | 112,128 | 125,320 |

An existing series needs one indexed lookup on its first missing state after a cache clear. Reusing the prepared statement reduced managed allocations over the 32 batches from 160,880 to 125,320 bytes in the reopen case. These short append measurements do not establish a speedup or a budget for a full day.

### Earlier findings worth retaining

- M4-002 bare WinUI control, five 12-second runs after eight seconds of warm-up, median visible working set 108.2 MiB and private bytes 132.35 MiB. Keep a single UI process and measure the incremental cost of each surface.
- M4-011 slowed absent-pipe retries. Two paired 60-second disconnected runs reduced one-core CPU by 51.3% and 48.6% with about 0.49% residual. Short connected CPU and startup signals varied. The M4-013 configuration comparison found about 41 MiB more private memory in two short pairs per condition. Attribute retained allocations and startup separately before changing frameworks.
- A D3D11 test target with PresentMon 2.6.0 produced 45 snapshots at 496–502 ms intervals and a stopped state by the next poll. No controlled gaming impact comparison. M0 loopback echo timing did not cover serialization or subscriber backpressure.
- M5's initial 268-second recorder sample produced 11,987 rows. Recheck retention using a real day before adjusting the 12-hour raw tier.
- Synthetic foreground checks at 500 ms intervals, using a fresh frame on every poll: from 0 through 5 s, the probe ran 11 times before the probation recheck and 18 times with it. An uninterrupted game was confirmed at 5 s in both cases. Losing focus during that last poll and returning at 5.5 s moved confirmation from 5 to 8.5 s. After confirmation both versions used 200 probes for 200 more polls. These are delegate counts, not Win32 latencies or a gameplay benchmark.

## Measure an already running candidate pair

The [Windows meter](../tools/measure_candidate.py) needs Python 3.10+ and a
[trusted extracted candidate](RESOURCE_PROVENANCE.md#local-candidate-and-copy-check)
on a fixed local drive. Use the same standard account and session.
Use a clean extracted QA slot only, not the install prototype's `current`
slot: its extra receipt is intentionally rejected. Never point the meter
at a user profile. This is a QA tool, not a physical or daily-use result.
After warm-up, supply the two authorized PIDs for that exact slot. Use the independently verified
SHA-256 of the **payload manifest**, not the ZIP or Core DLL. Example:

```powershell
$manifest = (Get-Item ./artifacts/qa-01/candidate/*.sha256).FullName
$pin = Read-Host 'Trusted manifest SHA-256'
$service = Read-Host 'Service PID'
$widget = Read-Host 'Widget PID'
python -I -S -B ./tools/measure_candidate.py --slot ./artifacts/qa-01/previous-slot --manifest $manifest --pin $pin --service $service --widget $widget --seconds 3600 --interval 10
```

The meter launches and stops nothing. It checks the complete slot at segment
boundaries, then reports only aggregates per role in one JSON line. It opens
only the two supplied PIDs, once. It does not enumerate processes, request
VM-read access, prompt for a replacement PID or print identifiers.
The [process handles](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-queryfullprocessimagenamew)
must match the two exact image paths, token user and session. It checks the
candidate executables and assemblies predate the processes. Keep the trusted
slot stationary. Boundary checks do not attest loaded modules or make this
safe against a concurrent writer. Do not share the
command line or shell history: they can contain local paths and IDs.
No profile, process search, database or trace file is needed.

- Set 1–86,400 seconds of sampling and a 1–300 second interval. This is not
  a timeout on file verification or OS scheduling. An exit ends measurement
  at the last complete pair sample, with no row if none completed. After a
  restart, launch a separate measurement with separately authorized PIDs.
  Exit codes: 0 finished, 2 rejected, 3 interrupted by process exit, 130 cancelled.
- Disk verification reads up to 256 MiB of payload twice and a manifest of up
  to 64 KiB. That work is outside the monitored interval. At the shortest
  interval over a full day, retaining four arrays of eight-byte memory samples
  takes about 2.64 MiB of values, plus Python overhead and median scratch space.
  Do not include the sampler's own CPU or these boundary reads as application cost.
- CPU is the segment mean across logical processors. Working set and private
  bytes are first, last, sampled peak and sample median, never a lifetime peak
  or a time-weighted median. The median is null for fewer than three samples
  or a gap longer than two intervals. [I/O](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-io_counters)
  is transferred bytes, not physical disk use. One sample gives no rates or deltas.
  Check observed seconds and longest interval for delays or suspension. This
  does not measure game impact, recorder health, data loss or full-day coverage.

For [synthetic segment checks](../tools/tests/test_measure_candidate.py),
`recording_summary(segment, counters, retained_in_window, lifetime=...)` takes one emitted
segment and already scoped observations. It does not collect them. Supply
ordered Fresh `dropped` / `rejected` counts spanning the same verified lifetime
and segment, tagged with a caller-local `lifetime` ordinal. The caller must
establish that scope; the meter does not emit a process identifier or attest
the input records. Use null for unavailable observations;
missing, decreasing or cross-restart counters give null deltas, not zero.
Count retained rows within that segment separately for `raw`, `minute` and
`hour`; pass null where retention or incomplete coverage prevents a count.
The rates are retained rows per observed minute, not ingestion speed. Never
subtract total database sizes or sum tiers to infer lost samples.

A short hidden WinUI fixture can isolate callbacks and layout work but does
not measure DWM, a published pair, or game performance. Do not substitute
such a fixture or any non-Cerith process for either role here.

## Reproducible protocol

1. Use a standard Windows account and the same Release publish method, runtime, power mode, display, theme, layout, source activity and game settings. Record revision, hardware class, logical processor count and environment without personal identifiers.
2. Separate time to first paint from time to first truthful observation. Alternate baseline and candidate order over multiple fresh launches. Warm up before sustained measurement. Record elapsed time, sample count, median and spread. Verify visible, tray-hidden, minimized and disconnected states independently.
3. Sample CPU deltas, working set, private bytes, I/O and wakeups for each process, including any external capture service. Use traces only for attribution. Measure extra capture cost. Compare first page, composition, saved sparkline, open history, many subscriptions, lost service and recovery.
4. Over a real day include idle, sleep/resume, a game and an eligible AI source. Track database, WAL and checkpointed size, rows by tier, maximum queue pressure where measurable, loss and rejection counters, sessions, events and gaps. Segment on process restart. Observe before and after maintenance. Use read-only queries and publish only aggregates.
5. For gaming and overlay changes, compare matched sessions off and on. Collect frame intervals and coverage, report tail statistics, verify input and focus. Keep diagnostic capture separate from normal operation.

Use source-appropriate cadence. Batch writes, bound queues and avoid rebuilding render trees for unchanged readings. Leave diagnostics local. Full historical comparisons and protocols remain in [the pre-consolidation record](https://github.com/ParedesYTecho/Cerith/blob/9b09b4d4c0f322e334fc10adfa377c5a6ff45420/docs/PERFORMANCE.md).
