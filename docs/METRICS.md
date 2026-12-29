# Universal Metric Contract

## Principle

Every measurement in Cerith must be representable through one core metric model.

## Metric IDs

Metric IDs are immutable, open-ended strings. Preserve their exact text and compare them ordinally and case-sensitively. Reject null, empty, whitespace-only, and leading/trailing whitespace; do not lowercase IDs or impose a speculative grammar.

Use hierarchical strings as a convention:

Examples:

```text
cpu.total.usage
cpu.package.temperature
gpu.0.temperature.core
gpu.0.power.board
ram.used.bytes
system.uptime.seconds
system.battery.charge
game.fps.display
game.frametime.p99

ai.claude-statusline.quota.five_hour.remaining
ai.claude-usage-report.quota.weekly_all.remaining
ai.codex.quota.primary.remaining
ai.codex.quota.secondary.remaining
ai.codex.quota.primary.reset
ai.codex.quota.secondary.reset
ai.codex.quota.primary.duration
ai.codex.quota.secondary.duration
ai.codex.quota.ordinary_usage_allowed
ai.codex.quota.banked_resets.available
```

Do not use a closed enum because metrics need to be addable without recompiling Core.

The [provider catalog](PROVIDERS_AI_QUOTAS.md) includes the Codex ordinary-use flag (Boolean) and banked reset count (Int64), neither a percentage nor a window. A registered ID does not imply a usable reading: the retired Antigravity source returns no values.

[Manual imports](QUOTA_IMPORT_COVERAGE.md) have distinct IDs, including `ai.antigravity-statusline.quota.3p-5h.remaining_count` (Int64 count, not a percent) and `ai.deepseek-balance-import.balance.cny.total` (Decimal CNY, not interchangeable with USD). A matching source, ID and unit are required to recover a currency label from the v5 history catalog. Every supplied value is Stale with Unknown confidence on the bus, not a live account measurement.

Only enabled sources register their metrics. The eight OpenCode activity IDs are:

| MetricId | Direct source field | Value kind / unit |
| --- | --- | --- |
| `ai.opencode.activity.latest.tokens.input` | `tokens.input` | `long` / tokens |
| `ai.opencode.activity.latest.tokens.output` | `tokens.output` | `long` / tokens |
| `ai.opencode.activity.latest.tokens.reasoning` | `tokens.reasoning` | `long` / tokens |
| `ai.opencode.activity.latest.tokens.cache.read` | `tokens.cache.read` | `long` / tokens |
| `ai.opencode.activity.latest.tokens.cache.write` | `tokens.cache.write` | `long` / tokens |
| `ai.opencode.activity.latest.model.id` | `model.id` | `string` |
| `ai.opencode.activity.latest.model.provider` | `model.providerID` | `string` |
| `ai.opencode.activity.latest.occurred_at` | `time.completed` | `DateTimeOffset` |

These activity counters are latest source-reported values, not quota, deltas or totals. Their acquisition and state semantics are in [AI_TELEMETRY.md](AI_TELEMETRY.md). No fixed Antigravity weekly window is assumed beyond the source bucket IDs.

## Descriptor

Descriptors are provider-independent. A descriptor identifies the semantic metric; concrete source information belongs to each snapshot.

Current fields:

```text
Id
DisplayName
Description?
SemanticType
Unit?
ValueKind
```

## Registry

`MetricRegistry` keeps one in-memory `MetricDescriptor` per `MetricId`. The first registration wins; duplicate IDs do not replace it. Lookup returns the stored descriptor, and catalog enumeration returns a read-only point-in-time snapshot. Operations are thread-safe. The registry stores descriptors only, not measurements or snapshots.

## Bus

`MetricBus` fans out snapshots to multiple independent subscribers by exact `MetricId`. A subscription receives only publications made after activation. Each subscriber has a bounded buffer; a full buffer applies backpressure rather than silently dropping snapshots. Cancellation or disposal ends a subscription, and disposing the bus completes active readers. The bus has no replay, latest-value cache, or dependency on `MetricRegistry`.

## Consumer binding

WidgetHost binds one exact `MetricId` per pipe. The binding keeps presentation formatting local and takes `DisplayName`, `SemanticType`, `Unit`, and `ValueKind` from the registered `MetricDescriptor`; a present snapshot value must match its descriptor's kind. Protocol v2 may include the descriptor in `accepted` when already registered, or once on the first later snapshot after registration, including a valueless snapshot. Missing metadata does not reject the subscription or create a fallback descriptor; the consumer can show the exact ID while waiting. The descriptor is not retransmitted on subsequent snapshots. A subscription brings no metric catalog or replay; Configure metrics [asks for the registered descriptors](ARCHITECTURE.md#ipc) separately.

WidgetHost local composition deduplicates the exact MetricIds requested by its components: one local subscription/pipe supplies all consumers of that ID. Descriptor/snapshot ownership and reconnect lifetime are defined in [ARCHITECTURE.md](ARCHITECTURE.md); component-specific bar ranges and truthful overflow behavior are defined in [UI_UX.md](UI_UX.md). This adds neither bus replay nor a multiplexer.

## Snapshot

Snapshots are immutable. `Value` is optional and uses a typed value kind, not an arbitrary object or JSON value. Supported kinds are `double`, `long`, `decimal`, `bool`, `string`, `DateTimeOffset`, and `TimeSpan`.

```text
MetricId
Value?
ObservedAt: DateTimeOffset
State: Fresh | Stale | Unavailable | Stopped | Error | Unlimited
Confidence: Unknown | Measured | Estimated
Source?
ErrorCode? (sanitized code only)
WindowDuration? (reported for this observation)
```

`MetricState` describes availability/freshness; `MetricConfidence` describes whether the value is measured or estimated. These dimensions are independent, so stale values retain either measured or estimated confidence.

The recorder and the live widget use the same reported window length. A v2 snapshot can include `WindowTicks` (positive Int64, 100 ns units). Omit it when unknown. Older v2 readers ignore the field; a missing field never inherits a duration from an earlier reading or a slot name. Account and device scopes stay out of IPC. The widget shows the window beside the state and clears its sparkline when the duration changes or disappears. The duration is not a countdown or proof of a reset. Reset timestamps are separate readings shown in local time with a UTC offset. Those strings and their underlying values are tested; compact layout and physical DPI checks remain open.

Age is derived as `reference_time - ObservedAt`; it is not stored in the snapshot. A stale snapshot retains its observation timestamp so callers can determine its age.

## Value and state rules

- `Fresh` and `Stale` require a value.
- `Unavailable`, `Stopped`, and `Error` contain no value.
- `Unlimited` contains no value; the state represents the absence of a finite limit.
- A snapshot without a usable value has `Unknown` confidence.
- Zero is a real value; absence is represented separately.
- Unlimited is not 100%, and an error is not 0%.
- Estimated remains visible when the value becomes stale.
- Error details use a short sanitized code, never an exception or raw provider message.

## Semantic types

Examples:

```text
percentage
temperature
power
frequency
rate
duration
timestamp
bytes
count
currency
quota_remaining
quota_used
balance
subscription_status
activity
boolean
text
```

A currency balance must not be rendered as generic percentage quota unless a real denominator exists.

## Derived metrics

Derived metrics are first-class and record their inputs.

Example:

```text
gpu.vram.usage_percent =
gpu.vram.used / gpu.vram.total * 100
```

## Sampling

Sampling cadence belongs to provider/refresh policy, never to individual widgets.

One sample can feed:

- text;
- chart;
- rule;
- history;
- multiple widgets.

CER-M1-001 uses `cpu.total.usage` as a provider-independent percentage (`double`, `%`). A finite reading in the 0–100 domain is `Fresh`/`Measured`; a missing reading is `Unavailable`/`Unknown`, and a failed refresh or invalid reading is `Error`/`Unknown` with a sanitized code. No missing or invalid reading is published as zero.
CER-M1-005 supersedes the CPU choice in D-019. [LHM 0.9.6 CpuLoad](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Cpu/CpuLoad.cs#L154-L167) can return early without updating its total. [GenericCpu](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Cpu/GenericCpu.cs#L243-L260) still assigns that result to the sensor. An unchanged value cannot distinguish a valid steady state from a retained reading.

Use [GetSystemTimes](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes) only with [one active processor group](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getactiveprocessorgroupcount) before and after the read. The OS aggregates all packages in that group. Kernel includes idle, so the percentage is 100 × (Δkernel − Δidle + Δuser) / (Δkernel + Δuser). The first sample, a zero interval and multiple groups are Unavailable. Failed calls and inconsistent counters are Error. Failure or unsupported topology discards the baseline; recovery requires a new pair. LHM package discovery is diagnostic, not a selection of one socket.

`cpu.clock.limit.windows.min` is the minimum frequency **limit reported by Windows** across the logical processors in one complete, stable processor group (`double`, MHz, source `Windows`). It is not measured or effective clock frequency, temperature, or a cause of a slowdown. Cerith reads `MhzLimit` once per enabled hardware poll through the read-only `ProcessorInformation` level of [CallNtPowerInformation](https://learn.microsoft.com/windows/win32/api/powerbase/nf-powerbase-callntpowerinformation). The [returned structure](https://learn.microsoft.com/windows/win32/power/processor-power-information-str) also contains current and maximum values; Cerith does not use `CurrentMhz` as a frequency measurement. The processor count and group must agree before and after the query, with each expected processor number present once and a positive limit no greater than its reported maximum. An unsupported or changed group is Unavailable; malformed data or a failed call is Error and never reuses a prior value. On heterogeneous CPUs the minimum may come from a processor not running the game. A stable limit does not rule out firmware, workload, or other power constraints. Windows WMI [CurrentClockSpeed](https://learn.microsoft.com/windows/win32/cimwin32prov/win32-processor) reports SMBIOS data and is not a fallback. No new driver, source grant, or layout row is activated; the existing Hardware grant controls the read.

Each GPU or storage refresh matches active LHM sensors after updating the device. Values from one refresh share the UTC time of observation, not the time each subscriber accepts delivery. LHM's ISensor.Value is the last reading. Its Values history can average four assignments into one entry (0.9.6, Sensor.Value setter); it cannot attest every update. This timestamp does not prove that the underlying driver acquired a new sample.

CER-M1-002 adds the following measured metrics. RAM uses one `GlobalMemoryStatusEx` physical-memory sample: `ram.total.bytes` and `ram.available.bytes` are the API values, `ram.used.bytes = total - available`, and `ram.usage = 100 × used / total`. Byte values are `long`; usage is `double`. A zero total, inconsistent available value, or failed API call produces `Error` without a value. This baseline does not activate LHM's Memory/SPD group. A failed RAM read publishes valueless errors for its four metrics and does not stop independent hardware readings; the next successful read starts fresh.

For each discovered GPU, `gpu.N` is assigned by ordinal sorting of LHM 0.9.6 `IHardware.Identifier.ToString()` at startup. Identifiers remain internal and duplicate identifiers fail discovery. This order is deterministic for the identifiers discovered in that startup. LHM derives AMD and NVIDIA identifiers from adapter indices and uses different schemes for Intel integrated and discrete GPUs; stable association of `gpu.N` with the same physical device across reboot, driver changes, adapter reenumeration or topology changes is unproven. Multiple GPUs have not been physically validated. Persistent device identity remains a later-slice concern; these provider-specific identifiers are not part of MetricId. The provider publishes:

| MetricId suffix | LHM sensor (exact type + name) | Unit / value kind |
| --- | --- | --- |
| `.usage` | Load / GPU Core | % / double |
| `.temperature.core` | Temperature / GPU Core | °C / double |
| `.clock.core` | Clock / GPU Core | MHz / double |
| `.vram.used.bytes` | SmallData / GPU Memory Used | B / double |
| `.vram.total.bytes` | SmallData / GPU Memory Total | B / double |
| `.fan.rpm` | exactly one Fan sensor | RPM / double |

LHM 0.9.6 defines `SmallData` as MiB (2²⁰ bytes); the provider multiplies by 1,048,576 before publishing. GPU sensor availability varies by device. A missing sensor/value is `Unavailable` without a value; multiple matching sensors are `Error` (`ambiguous_sensor`). Refresh failure or an invalid reading is `Error` without a value. Percentages must be finite and within 0–100; clock, byte and fan values must be finite and nonnegative; temperature must be finite. Values are never clamped or replaced by zero.

On AMD the dedicated VRAM reading covers the adapter as a whole. It cannot identify a process allocation, residency or a Windows budget. [LHM 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Gpu/AmdGpu.cs#L307-L383) can retain an earlier reading when an ADL call fails or a log omits a sensor. Cerith checks each dynamic sensor separately for an assignment in the current update. The checks cover core load, temperature, clock, fan RPM and dedicated VRAM in use. Total capacity is read at discovery.

Before each refresh Cerith clears the in-memory minimum on its own unique, index-zero sensors with the expected type and name. The [pinned setter](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Sensor.cs) restores a minimum on a finite assignment, including a repeated value or zero. Multiple paths can write during one update, so Cerith publishes the last valid reading even when it exceeds that minimum. A retained value, late activation, replacement or unverified library build yields `Unavailable` without a value. This check establishes a write by LHM. The driver may still supply a cached reading. Recheck the setter and the acquisition paths before updating the version guard.

CER-M1-003 discovers storage and network hardware from the same LHM 0.9.6 `Computer`. See [StorageDevice](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Storage/StorageDevice.cs), [Network](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Network/Network.cs), and the [sensor unit contract](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/ISensor.cs).

| MetricId | Sensor or counter | Published unit |
| --- | --- | --- |
| `storage.N.usage` | Load / Used Space | % |
| `storage.N.total.bytes` | Data / Total Space | B |
| `storage.N.free.bytes` | Data / Free Space | B |
| `network.N.download.bytes_per_second` | GetIPStatistics / BytesReceived delta | B/s |
| `network.N.upload.bytes_per_second` | GetIPStatistics / BytesSent delta | B/s |
| `network.N.usage` | Combined rate relative to reported link speed | % |

The general LHM `ISensor` comment defines `Data` as 2³⁰ bytes, but `StorageDevice` creates `Total Space` and `Free Space` through [BlackSharp.Core 1.0.7 `ByteToGigabyte`](https://github.com/Blacktempel/BlackSharp/blob/c70b735c6cec123ee8a046ac4a0bc6c606f52cf0/BlackSharp.Core/Converters/DataStorageSizeConverter.cs), which divides by 10⁹. Cerith therefore multiplies **storage** Data readings by 1,000,000,000 to recover bytes. Percentages must be finite and within 0–100; byte counts and rates must be finite and nonnegative; storage total must be positive. Missing sensors/values are `Unavailable`, ambiguous matches and invalid readings are `Error`, and no missing/error value becomes zero. LHM 0.9.6 can turn a missing `TotalFreeSize` into a `Free Space` reading of zero; Cerith publishes free space only when the same disk has one valid `Used Space` reading in that poll. Missing, ambiguous or invalid usage leaves free space `Unavailable` without suppressing a valid total. A real zero remains measured zero.

For each kind, `N` is the ordinal index after sorting LHM `IHardware.Identifier.ToString()` at startup. Duplicate identifiers fail discovery. LHM storage identifiers combine the device class (`nvme`, `ssd`, `hdd`) with drive number; network identifiers contain the interface ID. These provider details remain internal. A network descriptor carries the name of its adapter in Windows, such as "Ethernet download", because a PC can list a dozen virtual ones and the index does not say which is which. The widget shows that name; history does not store it. The ordering is deterministic for the discovered set in one startup; physical-device identity across reboot, re-enumeration, rename or interface replacement is unproven. [StorageGroup](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Storage/StorageGroup.cs) and [NetworkGroup](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Network/NetworkGroup.cs) can add/remove hardware after discovery. Cerith publishes `Unavailable` for a removed captured device; newly added devices, including a re-added interface, wait until service restart for an index. Network includes LHM's physical and virtual interfaces and filters, excluding its loopback/tunnel/unknown types; Cerith does not aggregate them.

CER-M1-005 bypasses LHM's [network calculation](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/blob/3d331e3370efb858411f19511373eff65a218701/LibreHardwareMonitorLib/Hardware/Network/Network.cs#L45-L100): it can retain rates after a handled failure, reset both directions if either counter drops, and interpret stopwatch ticks as TimeSpan ticks. Re-enumerate adapters once per poll and match the original LHM interface key locally. Read [GetIPStatistics](https://learn.microsoft.com/dotnet/api/system.net.networkinformation.networkinterface.getipstatistics) on an up adapter with a positive IPv4 index (.NET 10 Windows uses this index). Divide each byte delta by [monotonic elapsed seconds](https://learn.microsoft.com/dotnet/api/system.timeprovider.getelapsedtime), not wall time. A reset invalidates that direction for one interval. A missing, down or re-indexed adapter must establish a new baseline. A failed read reports Error and clears the baseline. Only a valid zero delta is measured zero.

Network usage is 100 × 8 × (download + upload) / link speed, not a measure of duplex saturation. Without both rates and a stable positive speed, or when that ratio exceeds 100%, usage is Unavailable rather than clamped. IPv6-only interfaces without a usable IPv4 index are unsupported. Polls cannot detect every reconnect between samples. Processor groups, failures, resets and reconnects are covered with synthetic inputs; physical topology and counter validation remain open.

Storage read/write throughput is deferred pending validation and source review. LHM 0.9.6 exposes nominal `Throughput / Read Rate` and `Write Rate` sensors through `IOCTL_DISK_PERFORMANCE`, but the non-elevated host discovered no Storage hardware and LHM issue #1574 records missing/incorrect DLL readings. A later elevated run discovered Storage and validated only usage/total/free; it did not reinstate throughput. `Total Activity` is disk I/O activity, not capacity usage. `storage.N.temperature` is deferred: LHM uses different NVMe/SSD/HDD names and can produce zero from absent temperature data. SMART, life/health, lifetime totals and accumulated network totals are outside this baseline.

## M1 hardware diagnostics

If LibreHardwareMonitor cannot open or return a complete, unambiguous inventory at startup, the service logs `hardware_discovery_failed` without device identifiers or exception text. With Hardware enabled, the independent Windows counters for CPU, frequency limit, RAM, uptime and battery still run. The local pipe and other granted sources can start. GPU, storage and network IDs stay unregistered for that run. Restart the service after resolving the discovery issue to rebuild the device list. Cerith does not request elevation or assign indices from a partial inventory.

For CER-M8-002, a failed LHM inventory refresh after startup reports `Error` / `hardware_rediscovery_failed` without values for the registered GPU, storage and network metrics. CPU, RAM and uptime sampling continues. Network rates require two successful samples after the gap. This is covered by synthetic tests, not physical hotplug or standard-account validation.

`system.battery.charge` is the charge remaining reported by Windows for the system,
not a particular pack. With Hardware enabled, use **Configure metrics → Add**,
choose **Battery** and **Save and apply**. The default layout does not change. An optional history recorder stores
this percentage with source `Windows` and no device identifier. No runtime is
calculated. [GetSystemPowerStatus](https://learn.microsoft.com/windows/win32/api/winbase/ns-winbase-system_power_status)
reports whole percentages, including 0 and 100. No battery, unknown battery
status, or unknown percentage has no value; a failed call or malformed percentage
does not reuse the previous sample.

`system.uptime.seconds` is a Windows `duration` in whole seconds (`Int64`, unit `s`).
With **Hardware** enabled, each poll divides the unsigned
[GetTickCount64](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount64)
value by 1,000 before conversion. It measures time since Windows started,
[including sleep and hibernation](https://learn.microsoft.com/windows/win32/sysinfo/windows-time),
not foreground time, a login session or a boot timestamp. Do not substitute
[`Environment.TickCount64` on .NET 11](https://learn.microsoft.com/dotnet/core/compatibility/core-libraries/11/environment-tickcount-windows-behavior).
Zero is a measurement; a failed read reports `Error` / `uptime_read_failed`
without a value. The next valid sample is independent of the last one.

With Hardware enabled, use **Configure metrics → Add**, choose **Uptime** and
**Save and apply**.
No default row, new polling loop or automatic recording is added. With
**Record local history** separately enabled the series uses the existing `Windows`
source so earlier v5 writers can reopen the catalog. `GetTickCount64` is the API,
not a new stored source.
The [synthetic pipe test](../tests/Cerith.Integration.Tests/WindowsUptimeTests.cs)
checks the Text row and an isolated history store. A separate non-elevated
Windows probe on 2026-12-13 confirmed that the native counter advanced.
This tests the API, not a complete live provider run. Physical sleep,
hibernation and restart transitions remain unverified.

TelemetryService prints startup counts for discovered CPU, GPU, Storage and Network hardware, followed by aggregate per-sample state counts and known sanitized error-code counts. A zero count means LHM did not discover that category; it does not prove the machine lacks it or identify permissions as the cause. The aggregate is printed when state or code counts change. It is an operational diagnostic, not a new metric or provider health verdict. A metric's own `MetricSnapshot` remains authoritative: `Fresh` with `Measured` includes a value (including real zero), `Unavailable` and `Error` contain no value, and known failures carry sanitized codes. Missing hardware may produce no metric ID at all; missing sensors on discovered hardware produce `Unavailable` snapshots. The console and WidgetHost expose no provider-specific hardware identifiers or raw exceptions. WidgetHost displays an error code where one exists and changes a disconnected or silent subscription to `unavailable` before retrying.

LHM may catch errors internally or retain a prior sensor value. Cerith cannot identify such readings as erroneous or prove physical sensor truth from these diagnostics. Startup discovery does not track new devices; existing hotplug and persistent-identity limits still apply.

An elevated CER-M1-004 probe of the unchanged service and LHM 0.9.6 discovered four Storage devices. The existing local pipe published `storage.0.usage`, `storage.0.total.bytes` and `storage.0.free.bytes` as `Fresh`/`Measured` doubles: usage was about 33.8%, total positive, and free between zero and total. `100 × (1 - free/total)` agreed with usage within 0.000002 percentage points. The provider's Storage `Data` conversion remained ×1,000,000,000 bytes; no read/write throughput MetricIds were added. The same probe without elevation discovered zero Storage. This establishes a positive elevated path here, not non-elevated Storage support or independent sensor accuracy. Missing/error snapshots still have no value under the existing Core contract; absent hardware can emit no Storage snapshots at all.

## Future hardware metric design constraints (not implemented)

The hardware catalog may expand after the current milestone sequence, but future IDs are not committed by this section.

Fan telemetry must distinguish physical observation from control intent:

- RPM is an observed rotational speed when the provider exposes a valid Fan sensor;
- a fan control/duty percentage is the provider-reported control level, not “percent of maximum RPM” unless a provider explicitly defines it that way;
- GPU fan telemetry may expose both quantities independently;
- a CPU-fan concept is registered only when the source can identify the CPU_FAN channel without guessing;
- ambiguous motherboard fan channels are not automatically classified as CPU, chassis or PSU;
- fan actuation/curves are outside the current read-only metric contract.

Additional future CPU/GPU candidates include verified power, voltage, clocks, temperatures and vendor sensors. Their MetricIds, source mappings and units must be defined only when the relevant implementation slice validates them.

## Displayed gaming metrics (CER-M2-001)

| MetricId | PresentMon source | Statistic | Semantic type / value / unit |
| --- | --- | --- | --- |
| `game.fps.display.interval` | `PM_METRIC_BETWEEN_DISPLAY_CHANGE` frame events | 1000 divided by the mean sampled positive interval | rate / `double` / FPS |
| `game.frametime.display.interval` | `PM_METRIC_BETWEEN_DISPLAY_CHANGE` frame events | Mean sampled positive interval | duration / `double` / ms |
| `game.frametime.display.interval.max` | Same frame events | Longest sampled positive interval in the same observed second | duration / `double` / ms |
| `game.fps.display.p01` | `PM_METRIC_DISPLAYED_FPS` | `PM_STAT_PERCENTILE_01` over a requested trailing 10,000 ms | rate / `double` / FPS |

`game.fps.display` and `game.frametime.display` are legacy history identities. They were PresentMon's `PM_STAT_AVG` of displayed FPS and frame time over a requested trailing 1000 ms. PresentMon 2.6.0 includes zero display intervals for dropped frames in those averages and can reuse a previous nonempty row when the current window is empty. A [public Gold trace](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/Tests/Gold/test_case_5_v1.csv) contains a one-chain interval with 60 positive display changes and 30 dropped zeros: the reciprocal mean of all 90 intervals is about 90 FPS, versus about 60 FPS for the positive intervals. This is arithmetic on recorded rows, not a dynamic API replay. Legacy descriptors remain registered, but produce no new values (`display_average_superseded`). Existing history and saved layouts are not rewritten. A saved layout that still equals an earlier built-in one is shown with the current built-in rows ([D-041](../.agent/DECISIONS.md)). In any other layout, replace those rows in Configure metrics with **Display interval rate** and **Display interval mean**.

The new metrics reuse the existing `pmConsumeFrames` call. PresentMon sets [present-start QPC](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorAnimation.cpp) and reports the [delay from it to screen time and the elapsed time since the preceding display change](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorDisplay.cpp). Cerith reconstructs a display timestamp on the local QPC clock, checks consecutive deltas against the reported interval (within one tick), and includes only intervals with endpoints in the trailing observed second. It needs a predecessor at or before the left boundary, at least two eligible intervals and a newly accepted interval in the current poll. An interval crossing the left boundary contributes its full duration, not a clipped portion. This is not a count of physical screen updates in a wall-clock second or an Application FPS metric. Distinct display times from one present can contribute; there is no generated-versus-application classification. This uses the PresentMon 3.4 frame contract checked against v2.6.0 source; other versions or missing capabilities return `display_interval_source_unsupported` while keeping the legacy raw display proof and available P1.

Raw swap-chain identifiers and QPC values stay inside the capture. The three interval readings share the same UTC window-end timestamp, not raw ticks. The maximum adds one derived snapshot per poll, not a new PresentMon query or collection source. Dropped rows and collapsed runt rows with the same display timestamp and no interval do not contribute. A changed chain starts a new window; multiple chains in one batch, invalid or ambiguous clocks, missing increments, lost freshness or buffer saturation withhold the numbers. A gap or stalled poll cannot replay an old measurement. These checks do not certify every display, frame-generation mode or that the provider never lost an event before delivery. Exact package replay and live game comparison remain pending.

To see a pause hidden by an average, with Gaming enabled open **Configure metrics → Add**, choose **Longest frame** (`game.frametime.display.interval.max`) and **Save and apply**. It is optional in the layout. With recording enabled, History stores each rolling maximum at the window end, not the instant the longest interval occurred. Windows can overlap, so the same pause may appear more than once. On session confirmation these interval metrics stay unavailable until every contributing interval starts in the session. A loading pause from before confirmation cannot become its longest interval. This is not a stutter count, a percentile, or a cause. A synthetic window with one 80 ms interval and 46 intervals of 20 ms has a 21.28 ms mean and an 80 ms maximum. The maximum drops to 20 ms when that long interval ends exactly at the excluded left boundary.

`game.fps.display.p01` uses PresentMon's `PM_STAT_PERCENTILE_01` for displayed FPS over a requested trailing 10-second window. In v2.6.0, PresentMon emits a zero `msBetweenDisplayChange` sample for a non-displayed frame and retains finite zero samples in the percentile input ([display metric calculation](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorDisplay.cpp#L23-L33), [dynamic sample collection](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonMiddleware/DynamicMetric.h#L64-L72)). It reverses the percentile rank for reciprocal metrics, linearly interpolates the 99th percentile of those interval samples, then takes the reciprocal ([percentile and reciprocal handling](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonMiddleware/DynamicStat.cpp#L157-L206), [rank selection](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonMiddleware/DynamicStat.cpp#L311-L315)). A selected zero interval cannot be reciprocated and produces no value. This estimator is not the arithmetic mean of the slowest 1% of frames or an integral 1% low; Cerith does not remove dropped-frame zero samples or calculate a second percentile. In the controlled high-drop validation, `pmConsumeFrames` returned positive `PM_METRIC_BETWEEN_DISPLAY_CHANGE` intervals while a separate 10-second `PM_METRIC_DROPPED_FRAMES` average measured the dropped fraction; the raw oracle reconstructed the corresponding zero-sample count from that fraction before calculating P99. Cerith publishes no P1 value until 10 seconds have elapsed from the first positive displayed-change observation in the capture, and requires positive display evidence no more than two seconds old. A gap longer than two seconds resets warm-up; capture or target restart also starts a new warm-up. The P1 snapshot remains independent of the new interval measurements in both directions. Multiple rows in its query produce valueless `Error/multiple_swap_chains`.

An [offline replay of a pinned Time Spy ETL](../tools/tests/PresentMonTimeSpy/) checks the 10-second P1 query against an independent calculation on the decoded frames. It exercises Intel's native query, not Cerith's live PID selection, publication path, or widget. No current gameplay is required or established by that check.

The requested 10-second interval is not a guarantee that PresentMon retained 10 seconds of frame metrics. Its per-swap-chain frame-metric ring holds 4096 samples, so retained history may be shorter at rates above roughly 410 frames per second. Cerith does not gate publication on `PM_STAT_COUNT`; PresentMon v2.6.0 does not implement that statistic for dynamic queries. The adapter uses PresentMon's percentile result rather than duplicating its percentile calculation.

TelemetryService consumes the frame query and polls available P1 about every 500 ms. PresentMon v2.6.0's `pmPollDynamicQuery` output count is a per-poll result-row count, not an inventory of active swap-chain objects. The API builds rows from swap chains with frame samples in the query time window and returns one fallback row when that set is empty ([`FrameMetricsSource`](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonMiddleware/FrameMetricsSource.cpp#L347-L377), [`DynamicQuery`](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/PresentMonMiddleware/DynamicQuery.cpp#L470-L500)). In the frame-event path, raw presence is not by itself proof of a usable interval window. An interval measurement's last display event must be no more than 750 ms old when capture completes. All three interval IDs use that event's observation time for fresh values and a fixed one-second window in all states so a gap remains part of the same history series. A late arrival does not renew the view's two-second deadline. P1 retains its separate deadline and publication timestamp.

No target PID and a terminated target publish `Stopped` without values. An absent service or capability and an invalid or incomplete frame-event window publish `Unavailable` without values. Operational API failures and invalid P1 values publish `Error` with a short sanitized code. No missing frame or error is converted to FPS or frame-time zero. The target is chosen automatically, or fixed with `--pid` (see below); process paths, titles, command lines and PID values are not emitted by Cerith. PresentMon's ETW flush period is left unchanged.

## Automatic target selection (D-034)

Without `--pid`, TelemetryService starts a foreground check twice a second. A process is a candidate when that window covers its whole monitor exactly and its name is not on the fixed list of full-screen non-games (shell, browsers, media players, remote desktop, presentations, Cerith). After 2 s as the same candidate it is put on probation: PresentMon is opened on it, and all `game.*` metrics publish `Unavailable` without values or name.

Probation needs 3 s of recent raw positive display-change evidence, including evidence no more than two seconds old at the current poll. Neither a published interval measurement nor P1 is needed to prove presence. Frames can continue after Alt-Tab. For each qualifying reading that started with the candidate in front, the service checks foreground again after capture. Both observations must agree on the same full-monitor window, thread and selected process lifetime. Losing focus, an uncertain check, a changed window or thread, a missing reading or a gap longer than 2 s restarts the proof. The 15 s deadline still takes priority even if the poll itself crosses it. Without proof by then the process is dropped and ignored for 60 s.

After confirmation, the extra check stops. The game stays selected while its process lives, even when it loses focus. It is replaced only when another candidate passes the 2 s dwell, and released when it exits. With no target the metrics are `Stopped`. A confirmed session is not permission to display an overlay.

During candidate selection, both foreground observations must agree on window, owning thread, PID and monitor coverage. The service checks [process creation time](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes) with limited query access around the name lookup and again on the retained handle before capture. An uncertain read gives no candidate. A changed window or thread restarts dwell, not a proven session. A new process lifetime cannot inherit the prior name, dwell or rejection timeout merely by reusing its PID. Identity checks stay in memory, outside metrics, IPC and history. Polls cannot prove continuous focus or detect every [recycled window handle](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-iswindow). Physical reuse, launcher handoff and mixed-DPI checks are pending.

Not detected: windowed games and borderless windows that do not match the monitor rectangle (use `--pid`). A full-screen application that is not on the list and keeps presenting is treated as a game.

## Selected game/session summary (CER-M2-003)

`game.session.application` is a string (`text`, no unit) describing only the one selected process (`--pid` or automatic selection). Windows `Process.ProcessName` supplies the executable name without its path or `.exe` extension ([Microsoft documentation](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.processname?view=net-10.0)). The snapshot source is `Windows`. Cerith does not publish the PID, executable path, command line, window title, package identity, or process tree. WidgetHost subscribes by this MetricId and renders it as `Selected game`.

The application goes first to record the confirmed session. For interval rate, mean and maximum, a window whose oldest contributing interval started before confirmation is withheld, even if the window ends inside the session. Session confirmation and both display endpoints are checked on the same monotonic QPC clock; changing the Windows date/time cannot make pre-session display intervals eligible. Accepted values keep their original UTC window-end timestamps for display and History. The separate PresentMon P1 query is unchanged. The session is the lifetime of that selected operating-system process, not the lifetime of a PresentMon capture. TelemetryService retains the same `Process` object/handle across capture close/retry and checks that target before and after polling. It never binds a later process that happens to reuse the numeric PID. No target, an initially missing `--pid` target, or observed target exit publishes valueless `Stopped` for this metric and the gaming metrics. While the process is alive and its name is available, this metric remains `Fresh`/`Measured` even when PresentMon is unavailable, has no displayed frames, or is retrying. Frame availability and session identity therefore remain independent.

If Windows cannot read the process name, this metric is `Unavailable` without a value; malformed name data is `Error/invalid_application_name`, and other metadata failures are `Error/application_metadata_failure`. Failure to acquire the initial process handle is terminal for that target: the session publishes `Error/target_identity_failed` until TelemetryService restarts (with `--pid`) or another target is selected, because a later PID lookup cannot prove it found the same process. A later process-status query failure is `Error/target_status_failed` while the retained handle remains the identity anchor. These states do not convert a readable process name or valid frame metrics into zero. The metric uses the existing MetricBus, Named Pipe and MetricId-only WidgetHost path; Core and the wire protocol do not change.


## Future gaming metric separation (not implemented)

Future gaming work should preserve distinct provider semantics rather than collapsing multiple rates into one generic FPS value. Candidate concepts include Application FPS, Displayed FPS, Presented FPS, 0.1% low, frame pacing, dropped/repeated frames, frame type/generated-frame information and advanced latency.

PresentMon v2.6.0 exposes separate Application, Displayed and Presented FPS metrics plus frame type information. Future Cerith slices must validate the exact provider semantics before fixing MetricIds or deriving relationships between them. In particular, Cerith must not infer “generated FPS” by subtracting one FPS rate from another unless the provider's frame classification makes that derivation valid.

## Recorder diagnostics

Enter `cerith.history.dropped` or `cerith.history.rejected` in a widget text row. The first Int64 counter tracks observations missed while waiting for the writer lease, on queue overflow or when a batch fails. The second counts snapshots the store refused. The recorder samples them independently every five seconds. They start over with the service and are excluded from recording to avoid counting their own traffic. They do not measure observations missed upstream or establish when data was last committed.

Two additional live [recording health indicators](ARCHITECTURE.md#history-store) share the same cadence and never enter the recording queue:

- `cerith.history.last_commit` (DateTimeOffset): UTC after the most recent committed append with an accepted observation, including replays. Unavailable until then. This is not the time of the latest measurement.
- `cerith.history.maintenance_failed` (Boolean): Unavailable until maintenance completes, then true if the latest attempt failed and false if it succeeded.

If the requested store cannot open, the live service continues. All four diagnostics publish Error with `history_disabled` and no value. On a Windows sharing or lock violation the recorder [tries again after at least ten seconds](ARCHITECTURE.md#history-store). After recovery, the dropped counter includes missed observations from the wait. A directory access denial does not trigger a retry or elevation request.
