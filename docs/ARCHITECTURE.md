# Cerith Architecture

Version: 1.0

## High-level design

```text
┌─────────────────────────────────────────────┐
│             Cerith.ControlCenter           │
│ editor · settings · history · diagnostics  │
└──────────────────────┬──────────────────────┘
                       │ IPC
┌──────────────────────▼──────────────────────┐
│              Cerith.WidgetHost             │
│ desktop · taskbar · overlay · dashboard    │
└──────────────────────┬──────────────────────┘
                       │ subscriptions
┌──────────────────────▼──────────────────────┐
│                Cerith.Core                 │
│ MetricBus · Registry · Snapshot contracts  │
│ future rules · expressions · profiles      │
└──────────────────────┬──────────────────────┘
                       │
┌──────────────────────▼──────────────────────┐
│          Cerith.TelemetryService           │
│ providers · refresh · cache · backoff      │
└─────────┬────────────┬────────────┬─────────┘
          │            │            │
      Hardware       Gaming         AI
```

## Initial solution structure

```text
Cerith/
├─ Cerith.sln
├─ src/
│  ├─ Cerith.Core/
│  ├─ Cerith.TelemetryService/
│  ├─ Cerith.WidgetHost/
│  └─ Cerith.ControlCenter/
├─ tests/
│  ├─ Cerith.Core.Tests/
│  ├─ Cerith.Telemetry.Tests/
│  └─ Cerith.Integration.Tests/
└─ tools/
```

Do not create additional projects without a concrete requirement.

## Cerith.Core

Owns fundamental contracts:

- `MetricId`;
- `MetricDescriptor`;
- `MetricSnapshot`;
- `MetricState`;
- `MetricConfidence`;
- `MetricRegistry`;
- `MetricBus`.

Core must not depend on:

- WinUI;
- concrete providers;
- LibreHardwareMonitor;
- PresentMon;
- Claude/Codex/Antigravity;
- SQLite implementation.

## Cerith.TelemetryService

Acquires and normalizes measurements.

M0 only requires a deterministic `SyntheticProvider`.

Future provider groups:

```text
Hardware
Gaming
AI
System
```

## AI telemetry acquisition

AI observability has multiple acquisition mechanisms but one committed runtime publication path in the current architecture:

```text
source
  → provider/collector normalization
  → MetricSnapshot
  → MetricBus
  → IPC
  → MetricId-driven consumers
```

Quota/allowance sources may be provider APIs, official-client sources, CLIs or local RPCs. Local activity sources may be passive logs/databases, structured events or narrowly scoped hooks. Those acquisition mechanisms do not create a second shared runtime contract.

M7 may later require a richer persistence/history event contract for detailed sessions, projects or model breakdowns. If so, design and record that contract explicitly at M7; M3 collectors must not bypass MetricBus, write directly to a dashboard, or smuggle an undeclared event schema through JSON strings.

Do not force both acquisition classes through one speculative provider framework. Provider-specific code may remain separate until repeated concrete implementations prove a smaller shared primitive is worthwhile.

Quota credentials and local activity sources have different privacy/lifecycle rules. A hook that reports local token counters is not authorization to query a subscription endpoint; a quota token is not permission to ingest conversation content.

Provider implementation should be physically isolatable enough that bounded workers can own one provider without editing surface/rendering code. Shared integration files, secure-secret storage and any reusable auth/setup primitive require one integration owner.

## Cerith.WidgetHost

Lightweight always-on runtime.

Future responsibilities:

- desktop widgets;
- compact floating monitoring surfaces;
- taskbar widgets/panels;
- tray indicators;
- overlays;
- expanded/detail inspection surfaces.

All surfaces consume normalized MetricId state. Compact views may choose density/headline presentation policy, but provider acquisition/auth logic never belongs in WidgetHost.

It should not host the heavy visual editor.

## Processes (D-033)

```text
Cerith.TelemetryService.exe   headless, user context: providers, MetricBus, Named Pipe, history writer
Cerith.WidgetHost.exe         the UI app: tray, widget, dashboard and settings windows; starts the service
```

Two processes, not three. The service stays separate so recording continues when no window is open and a UI failure cannot stop it. Every UI surface lives in one WinUI process because each WinUI process pays a framework floor of roughly 110 MB of working set (`docs/PERFORMANCE.md`); a second UI process would double it for no user benefit. The empty `Cerith.ControlCenter` project is removed when the dashboard work starts. The UI process may be renamed `Cerith.exe` when packaging needs it.

Both processes run as the signed-in user, not elevated and not as a Windows service: AI providers read the user's own local sessions, and no kernel driver is installed. Sensors that need elevation report Unavailable. An optional elevated hardware helper is a distribution-time decision.

Each process enforces a single instance per user session with a named mutex and a named event (`Cerith.Core.SingleInstance`): signalling the app shows its window, signalling the service stops it cleanly. The UI app starts the service without a window when none is running, restarts it with a doubling delay (up to five minutes) while it keeps exiting early, and stops it on quit; if the app crashes, the service keeps recording and the next launch reuses it. Start with Windows is a per-user Run entry the user turns on from the tray; while it is on, quitting the app leaves the service running. `publish.ps1` puts both executables in one folder (framework-dependent: the .NET and Windows App SDK runtimes must be installed).

## Provider model

A provider:

```text
discovers capability
refreshes source
normalizes
publishes MetricSnapshot
reports health
```

Provider-specific semantics remain outside WidgetHost.

## Widget model

Correct:

```text
Gauge → gpu.0.temperature.core
```

Incorrect:

```text
NvidiaTemperatureGauge
```

## IPC

Requirements:

- local-only by default;
- versioned;
- bounded;
- cancellable;
- reconnectable;
- no raw secrets;
- low overhead.

The first M0 implementation uses Windows Named Pipes (D-016): TelemetryService serves bounded, versioned snapshots and WidgetHost subscribes through a local-only client. This does not define the future public plugin protocol.

For the M0 exit demo (D-018), TelemetryService runs the SyntheticProvider and pipe server in one console process. A minimal unpackaged WinUI 3 WidgetHost window reads that pipe through NamedPipeMetricClient and displays `synthetic.counter`. Start the two processes manually in that order. This window is not the widget engine.

For CER-M1-001, TelemetryService instead reads CPU total usage from LibreHardwareMonitor once per second and publishes `cpu.total.usage` through the same bus and pipe. WidgetHost subscribes by MetricId and displays the percentage. SyntheticProvider remains available to foundation tests; this slice does not add other hardware metrics.

CER-M1-002 extends that slice with one LHM `Computer` for CPU and discovered GPUs, plus one direct Windows physical-memory read per tick. The provider publishes independent snapshots for CPU, RAM and GPU metrics through the existing bus. The pipe server accepts concurrent sessions, each subscribed to one exact MetricId under protocol v1. WidgetHost opens one connection per displayed metric; it remains a small demo window, not a widget engine.

CER-M1-003 enables Storage and Network on that same `Computer`, captures their discovered devices at startup and publishes the selected normalized metrics in `docs/METRICS.md`. LHM can change those groups at runtime: removed captured devices become unavailable; additions require a service restart before Cerith assigns an index. WidgetHost displays a compact `storage.0`/`network.0` sample alongside the existing metrics; all discovered devices still publish on the bus. This is not a device catalog or a general hotplug system. Hardware/provider health diagnostics remain outside this task and M1 remains incomplete.

CER-M1-004 reports startup discovery counts and per-sample Fresh/Stale/Unavailable/Error totals with sanitized error-code counts in TelemetryService. Counts describe observed publication outcomes, not an independent health verdict. Each `MetricSnapshot` remains the authority for its metric. At that milestone, WidgetHost marked subscriptions unavailable after a receive timeout or disconnect, then retried. Zero discovered devices have an unknown cause; LibreHardwareMonitor internal failures and sensor truth cannot be independently detected here. No diagnostics protocol, metric IDs, logging framework or ControlCenter UI is added.

CER-M2-001 adds a second concrete acquisition lifecycle in TelemetryService. It tracks only the explicit `--pid` target through the official PresentMon Service/API, normalizes displayed FPS and frame time to the existing `MetricSnapshot` contract, and publishes on the existing MetricBus and Named Pipe v1. WidgetHost remains MetricId-only. A narrow native capture boundary owns PresentMon session/query handles and supports deterministic provider tests; PresentMon types and binaries do not enter Core. Service/API absence does not stop hardware acquisition. The pinned API, loader provenance and state rules are recorded in D-020 and `docs/METRICS.md`.

CER-M4-005 keeps `MetricRegistry` as the single semantic source and extends v1 subscription frames with optional descriptor metadata. `accepted` includes a descriptor already registered; a descriptor registered later accompanies the first later snapshot, including valueless states. Missing metadata does not reject or delay an exact bus subscription. Metadata is sent once per pipe, and WidgetHost uses the MetricId as a truthful label fallback while waiting. After acceptance, stream silence alone does not mean the service disconnected: WidgetHost waits for a snapshot or pipe closure, leaving metric state transitions to the provider. The three exact-MetricId pipes and CER-M4-004 availability-attempt coordination remain independent.

## WidgetHost local composition (CER-M4-006)

The native surface creates one `MetricSubscription` for each distinct exact MetricId requested by its components. That subscription owns one client/read loop and the current descriptor/snapshot; local consumers receive the same committed state on the WinUI context. `MetricReadout` and `MetricBar` can therefore consume one stream simultaneously. Different MetricIds still use independent pipes; local fan-out is not IPC multiplexing. The window owns cancellation and awaits all loops/client disposal before detaching consumers and closing. Removing one event consumer does not cancel other consumers; subscription lifetime remains the window's lifetime for this fixed composition.

`NamedPipeMetricClient` bounds each transport-only connection probe to a positive 1 ms timeout and yields with a cancellable 100 ms delay after transport timeout. This avoids the runtime's long missing-pipe spin; busy-instance availability can incur the same polling delay. Subscribe/ACK is not retried or given that short timeout: the existing subscription's five-second linked token covers transport and acceptance together, followed by its one-second outer retry. No deadline reset, additional process, shared telemetry pipe or protocol change is introduced.

`MetricConnectionAttempt` shares only availability-attempt coordination. A pending attempt releases followers on success/failure/cancellation, and generation checks prevent old completion from restoring invalidated availability. Individual consumer exceptions are diagnosed locally and do not reconnect telemetry. Acceptance replaces the descriptor, including null, and clears the previous snapshot before Waiting; late metadata is committed before its associated snapshot notification. Transport loss clears the active value. Providers remain authoritative for metric states while an accepted pipe stays open.

## Bounded configurable composition (CER-M4-013)

M4 configuration uses a basic in-process WidgetHost dialog while ControlCenter has no executable UI. This placement does not establish the future M5 editor. The internal v1 definition is an ordered list of 1–16 Text/Bar/Ring rows, each bound to an exact MetricId and one of the existing numeric formats (`0`, `0.0`, `0.00`, `0.000`). Bar/Ring require explicit finite increasing ranges with finite positive spans; Text has no range. IDs retain case/spelling, have no discovery requirement, and are bounded to 256 UTF-8 bytes without control characters. Payloads are bounded to 64 KiB and limited JSON depth; duplicate/unknown properties, missing fields and unsupported versions are rejected. No descriptor, metric value, provider payload or credential is persisted. Defaults reproduce the existing seven components and remain unsaved until explicit Save and apply.

One application-owned SQLite database in the user's local application-data Cerith directory stores one versioned composition value. Narrow system-directory `winsqlite3.dll` interop follows the existing UTF-8/Cdecl ABI pattern without referencing provider code or introducing a dependency. Fixed prepared statements bind payloads with explicit UTF-8 lengths and transient ownership. Operations use short bounded busy handling/cancellation, checked transactions and durable journaling; connections/statements always close. Existing storage must pass bounded ownership/schema/payload validation, including absence of unexpected objects. Empty, corrupt, unsupported or unreadable existing files are preserved with a persistent warning and cannot be overwritten. Only genuinely missing storage may be initialized: create and commit an owned private database in the same directory, close it, then publish it exclusively without replacing the target or orphan sidecars. A failed first save must not publish an empty layout that permanently blocks subsequent saves. Existing saves compare the loaded payload inside the write transaction and reject conflicting instances. No migration, repair or telemetry-history facility is introduced.

Configuration validates and prepares an immutable draft off-tree, commits storage while the old composition stays active, then cancels/awaits old loops and client disposal, detaches consumers, and installs ordered controls using existing distinct exact-ID subscriptions. Save failure retains the active composition; a post-commit application failure explicitly distinguishes saved storage from failed UI application. Window close rejects new configuration, cancels lifetime and composition operations, awaits tracked work, and prevents late continuations from starting loops. Disk/UI replacement is not claimed to be one atomic transaction.

Native binding ownership and transaction behavior follow the [SQLite binding contract](https://www.sqlite.org/c3ref/bind_blob.html) and [transaction contract](https://www.sqlite.org/lang_transaction.html); [Microsoft SQLite guidance](https://learn.microsoft.com/en-us/windows/apps/develop/data-access/sqlite-data-access) provides the managed alternative if a future justified change needs it.

This design received independent GPT-6.1 Sol Medium architecture approval. Implementation, native write safety, save/close concurrency, runtime, performance and integration require their own evidence; this decision is not a milestone exit.

The renewed independent GPT-6 Sol Web audit retains SQLite for this bounded M4 configuration. The versioned JSON value, rather than its database table, defines the composition. Native SQLite adds interop maintenance compared with a JSON file plus atomic replacement, but supplies checked transactions and conflict detection in the same write lock using the already installed system library. An equivalent JSON implementation would still need publication, file-identity, cancellation and concurrent-writer protection. This tradeoff does not reserve editor identities, positions, migrations or historical telemetry for M4. A valid stored composition that fails UI application remains classified as valid storage and receives an application-failure warning.

## Storage

SQLite is the default future local persistence layer for:

- history;
- layouts;
- profiles;
- rules;
- non-secret settings.

Secrets use Windows credential facilities.

### History store

Design in D-030. `Cerith.Core.History.HistoryStore` (winsqlite3, `%LOCALAPPDATA%\Cerith\history.db`) is written only by TelemetryService: `HistoryRecorder` taps `MetricBus` (`MetricBus.Tap`), enqueues into a bounded queue (drop-and-count, never blocks publishers) and flushes a batch transaction every 2 s. Raw samples, one-minute and one-hour rollups; retention 12 h / 90 d / 730 d. Readers open the file read-only (`HistoryStore.OpenReader`, `ReadRaw`, `ReadRollup`, `ReadSessions`). Gaming sessions are derived from `game.session.application` with per-session statistics (D-031). An existing file that is not a Cerith history store, or is newer than the build, is preserved and history is disabled instead of overwritten.

A Fresh row owns its metric and millisecond. A replay is accepted without changing session statistics. A late Fresh numeric row extends completed minute and hour aggregates in the same transaction, including after clock rollback. If the underlying counts show that detail has expired, a new late row for that bucket is rejected because replay can no longer be ruled out. Maintenance never rewinds and rebuilds an aggregate from a pruned suffix. Existing aggregates cannot recover detail lost in previous builds.

Series read one SQLite snapshot. They prefer raw observations up to two hours, minutes through three days and hours thereafter. When detail has expired they select a coarser retained tier. Only complete buckets inside the half-open interval contribute directly. Partial edges use finer data where retained. Counts weight the mean by observations, and raw state interruptions mark line breaks.

## Dependency direction

```text
UI → Core contracts
Providers → Core contracts
Storage → Core contracts
Platform integrations → contracts

Core → no UI/provider implementation
```

Circular dependencies are defects.
