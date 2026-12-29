# Cerith Architecture

Version: 1.0

## High-level design

```text
Hardware · Gaming · AI
         ↓
TelemetryService → MetricBus → local Named Pipe → WidgetHost (WinUI, tray and live widget)
                      ↓                             ↑
                 HistoryRecorder → history.db → read-only History window
```

Cerith.Core defines contracts and history storage. Both applications depend on Core. WidgetHost has no reference to TelemetryService. Tests cover Core, providers and integration across these boundaries.

## Cerith.Core

Owns fundamental contracts:

- `MetricId`;
- `MetricDescriptor`;
- `MetricSnapshot`;
- `MetricState`;
- `MetricConfidence`;
- `MetricRegistry`;
- `MetricBus`.

Contracts stay independent of WinUI and concrete providers. The separate `Cerith.Core.History` namespace in the same assembly owns the SQLite binding used by the writer and read-only clients. Keep the storage implementation out of metric types.

## Cerith.TelemetryService

The service owns hardware acquisition, PresentMon, AI quota and activity readers, IPC and the history writer. Runtime entry is `Program.RunAsync`. Core shares the [source policy](SECURITY_PRIVACY.md#choose-sources-in-the-widget) with WidgetHost. A grant is required before each provider constructor, the history writer and retention maintenance. AI provider loops and recording run independently. When enabled, the initial hardware provider and game target are created before serving clients. A fatal initialization error there can still terminate the process.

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

The WinUI host owns the live overview, configurable details, compact mode, tray and History. The editor for metric rows belongs here. The proposed overlay, Home and rule UI should reuse the same bindings and process unless measurements warrant a different choice. Provider authentication stays outside the UI.

## Processes (D-033)

```text
Cerith.TelemetryService.exe   headless, user context: providers, MetricBus, Named Pipe, history writer
Cerith.WidgetHost.exe         the UI app: tray, widget, dashboard and settings windows; starts the service
```

Recording can continue while the UI is hidden or after a UI crash. WinUI surfaces share one host to avoid paying the [measured framework cost](PERFORMANCE.md) twice.

Both processes run as the signed-in user. Cerith installs no driver or Windows service. AI providers depend on access to that user's local sessions. Hardware discovery may omit a device when privileges are insufficient. An optional elevated helper would need a separate distribution and privacy decision.

`SingleInstance` reserves one collector per Windows account across sessions and protocol versions. The first session to claim it supplies live metrics. Other sessions wait for release rather than showing another desktop's activity or stopping its collector. App activation, service shutdown and the local pipe share a scope: a digest of the account SID, the Windows session ID and the IPC version. This is routing, not authentication. Named controls restrict access to the current user; the pipe retains its user ACL, client owner check and remote-client rejection. The app queues activation on its UI thread without granting foreground rights to all processes. Windows decides whether to give it focus.

The collector also reserves the old session-local mutex without listening for legacy shutdown. This can prevent a second account using Run As in the same Windows session from starting a collector. The host passes the required IPC version on launch. There is no fallback to the legacy pipe. Stop both binaries in all sessions before upgrading: a pre-lock service launched afterwards in a different session does not cooperate. Physical concurrent sign-ins still need verification.

The UI starts the service without a window. A child that is still starting is not launched a second time; repeated early exits back off to five minutes. On explicit stop, the widget sends one byte on the private input pipe of the child it started. Windows can buffer the byte before the service starts reading. It then also signals the matching scoped service, which may be an adopted one that holds the claim instead of the child. Closing the pipe without a stop byte does not stop the collector: a widget crash can leave it recording for the next launch. A child that is still alive 30 seconds after launch while nobody holds the service claim is killed and restarted with the same backoff; processes the widget did not start are never killed. The timeout applies only while the widget runs: an unclaimed child that hangs through Quit is left behind. Start with Windows is a per-user Run entry the user turns on from the tray; while it is on, quitting the app leaves the service running. `publish.ps1` puts both executables in one folder (framework-dependent: the .NET and Windows App SDK runtimes must be installed).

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

TelemetryService serves bounded Named Pipe v2 frames on a local-only, current-user pipe (D-016). One subscription per connection names one exact MetricId. Subscription starts before acceptance. The client receives future publications only. A descriptor registered by acceptance accompanies the acknowledgement. If registered later, it accompanies the first subsequent snapshot, including valueless states. Missing metadata does not delay a subscription.

A connection can instead ask which metrics exist. The `list` request returns one `accepted` frame for each descriptor offered to the picker (network adapters require observed traffic since service startup) and a last one without any, within the same five seconds, and closes. It carries names, units and kinds, never values, and subscribes to nothing. Only Configure metrics asks, when the dialog or its metric list opens ([D-043](../.agent/DECISIONS.md)).

The widget passes `--ipc-version=2`, `--explicit-sources` and `--widget-control=stdin-v1` when starting its own child. The private control byte is separate from the metric pipe. This prevents a v1 executable from accepting the launch even if the Core library has been replaced separately. Service startup holds an account-, session- and version-scoped marker for the exact loaded grant set. The marker is a local acknowledgement, not evidence that a provider succeeded or that other sessions have stopped. No additional grant fields travel over IPC.

A peer has five seconds to subscribe and receive acceptance. A snapshot write has a two-second deadline. A stalled write cancels that connection and its bus subscription together so a full subscriber queue cannot hold publishers indefinitely. A blocked client can still delay a publisher until that deadline. The server applies no timer while waiting for the next sample. Silence between observations carries no provider state transition. On disconnect the widget marks the connection unavailable and reconnects. Providers own metric state.

## WidgetHost local composition (CER-M4-006)

The native surface creates one `MetricSubscription` for each distinct exact MetricId requested by its components. That subscription owns one client/read loop and the current descriptor/snapshot; local consumers receive the same committed state on the WinUI context. `MetricReadout` and `MetricBar` can therefore consume one stream simultaneously. Different MetricIds still use independent pipes; local fan-out is not IPC multiplexing. The window owns cancellation and awaits all loops/client disposal before detaching consumers and closing. Removing one event consumer does not cancel other consumers; subscription lifetime remains the window's lifetime for this fixed composition.

`NamedPipeMetricClient` bounds each transport-only connection probe to a positive 1 ms timeout and yields with a cancellable 100 ms delay after transport timeout. This avoids the runtime's long missing-pipe spin; busy-instance availability can incur the same polling delay. Subscribe/ACK is not retried or given that short timeout: the existing subscription's five-second linked token covers transport and acceptance together, followed by its one-second outer retry. No deadline reset, additional process, shared telemetry pipe or protocol change is introduced.

`MetricConnectionAttempt` shares only availability-attempt coordination. A pending attempt releases followers on success/failure/cancellation, and generation checks prevent old completion from restoring invalidated availability. Individual consumer exceptions are diagnosed locally and do not reconnect telemetry. Acceptance replaces the descriptor, including null, and clears the previous snapshot before Waiting; late metadata is committed before its associated snapshot notification. Transport loss clears the active value. Providers remain authoritative for metric states while an accepted pipe stays open.

The widget also limits how long it displays a measured, Fresh PresentMon frame reading without another delivery. After two seconds (about four expected polls) it clears the value and local trace and returns to Waiting. This applies only to `game.fps.display`, `game.frametime.display` and `game.fps.display.p01`, not the application label or slow quota sources. It keeps the accepted pipe, descriptor and one pending read. No synthetic snapshot, provider state, historical entry or service restart results from silence.

The clock starts at receipt, before rendering, not at the provider's UTC timestamp. The widget checks [elapsed time](https://learn.microsoft.com/en-us/dotnet/api/system.timeprovider.system?view=net-10.0) again when a read completes, so a delayed timer cannot join two traces across a pause. A suspended UI cannot clear pixels until it runs again. This bounds display continuity, not the age of queued observations, foreground ownership or delivery while the machine sleeps.

## Bounded configurable composition (CER-M4-013)

Configuration runs in a WidgetHost dialog. The internal v1 definition is an ordered list of 1–32 Text/Bar/Ring rows, each bound to an exact MetricId and one of the existing numeric formats (`0`, `0.0`, `0.00`, `0.000`). Bar/Ring require explicit finite increasing ranges with finite positive spans; Text has no range. IDs retain case/spelling, have no discovery requirement, and are bounded to 256 UTF-8 bytes without control characters. Payloads are bounded to 64 KiB and limited JSON depth; duplicate/unknown properties, missing fields and unsupported versions are rejected. No descriptor, metric value, provider payload or credential is persisted. The built-in rows remain unsaved until explicit Save and apply.

One application-owned SQLite database in the user's local application-data Cerith directory stores one versioned composition value. Narrow system-directory `winsqlite3.dll` interop follows the existing UTF-8/Cdecl ABI pattern without referencing provider code or introducing a dependency. Fixed prepared statements bind payloads with explicit UTF-8 lengths and transient ownership. Operations use short bounded busy handling/cancellation, checked transactions and durable journaling; connections/statements always close. Existing storage must pass bounded ownership/schema/payload validation, including absence of unexpected objects. Empty, corrupt, unsupported or unreadable existing files are preserved with a persistent warning and cannot be overwritten. Only genuinely missing storage may be initialized: create and commit an owned private database in the same directory, close it, then publish it exclusively without replacing the target or orphan sidecars. A failed first save must not publish an empty layout that permanently blocks subsequent saves. Existing saves compare the loaded payload inside the write transaction and reject conflicting instances. No migration, repair or telemetry-history facility is introduced.

Configuration validates and prepares an immutable draft off-tree, commits storage while the old composition stays active, then cancels/awaits old loops and client disposal, detaches consumers, and installs ordered controls using existing distinct exact-ID subscriptions. Save failure retains the active composition; a post-commit application failure explicitly distinguishes saved storage from failed UI application. Window close rejects new configuration, cancels lifetime and composition operations, awaits tracked work, and prevents late continuations from starting loops. Disk/UI replacement is not claimed to be one atomic transaction.

Native binding ownership and transaction behavior follow the [SQLite binding contract](https://www.sqlite.org/c3ref/bind_blob.html) and [transaction contract](https://www.sqlite.org/lang_transaction.html); [Microsoft SQLite guidance](https://learn.microsoft.com/en-us/windows/apps/develop/data-access/sqlite-data-access) provides the managed alternative if a future justified change needs it.

The versioned JSON value defines the composition. Native SQLite adds interop maintenance compared with a JSON file plus atomic replacement, but supplies checked transactions and conflict detection in the same write lock using the already installed system library. An equivalent JSON implementation would still need publication, file-identity, cancellation and concurrent-writer protection. This tradeoff does not reserve editor identities, positions, migrations or historical telemetry for M4. A valid stored composition that fails UI application remains classified as valid storage and receives an application-failure warning.

## Storage

SQLite stores the active composition and recorded telemetry separately. Window placement uses `window.json`. Future profiles and rules need their own version and recovery policy. Keep credentials outside these stores.

Opening a supported threshold preview reads `%LOCALAPPDATA%\Cerith\threshold-preview.json` on demand. Only **Save preset** and **Forget** write it. Version 1 stores at most 64 exact metric IDs, their integer thresholds (5–100) and optional pairs of distinct local half-hour slots (0–47). No reading, source, timestamp, match or permission is stored. The file is limited to 64 KiB. Invalid, inaccessible or newer files are preserved with editing disabled for storage only. Cerith writers take a separate lock, compare the loaded bytes and publish a flushed file in the same directory without replacing an unexpected first save. On conflict, reopen to reload the current file. This is not a boundary against other processes running as the same user.

### History store

Design in D-030. `Cerith.Core.History.HistoryStore` (winsqlite3, `%LOCALAPPDATA%\Cerith\history.db`) is written only by TelemetryService: `HistoryRecorder` taps `MetricBus` (`MetricBus.Tap`), enqueues into a bounded queue (drop-and-count, never blocks publishers) and flushes queued samples every 2 s. Raw samples, one-minute and one-hour rollups; retention 12 h / 90 d / 730 d. Readers open the file read-only (`HistoryStore.OpenReader`, `ReadRaw`, `ReadRollup`, `ReadSessions`). Gaming sessions are derived from `game.session.application` with per-session statistics (D-031). An existing file that is not a Cerith history store, or is newer than the build, is preserved and history is disabled instead of overwritten.

The recorder compresses repeated missing states against the latest retained observation time for each series. A delayed state cannot hide another interruption across an already recorded reading. After opening the writer, rolling back a batch or pruning, the first missing state written for a series checks its latest row. This does not reconstruct discarded repeats if an intervening reading arrives only after compression.

`ReadSeries` carries a retained interruption into the minute or hour bucket containing the first Fresh numeric reading after it. The chart and its CSV projection use the same `BreakBefore` flag. This is a bucket-level marker, not a reset time: a bucket can still summarize Fresh readings on both sides of a gap. A single ordered lookup for the selected series and half-open interval reads the state evidence in the same WAL snapshot. Once raw states expire, rollups alone cannot reconstruct those interruptions. No zeroes, usage totals or quota resets are inferred.

Before SQLite opens, the writer exclusively opens `history.db.writer` beside the store and checks for existing read/write handles from older services. It holds the sidecar through the final flush, session closure and SQLite disposal. The empty file can remain: Windows releases the handle on process exit. Never delete it to reclaim ownership. Readers do not take the lock.

History v5 replaces the unique name with a series key (D-039). The catalog migration runs in the schema transaction, keeps the numeric keys for existing samples, rollups and session statistics, and marks them as legacy. No source, unit, account, device or duration is inferred. Earlier data may already mix identities. The writer checks for missing catalog entries and orphaned statistics on every open, including v5. It walks distinct series keys in raw data and known rollup tiers and checks session statistics against both parent tables. A foreign application ID or schema version cannot be claimed even when there are no tables. ReadCatalog lists each series; use its database-local SeriesId together with MetricId in ReadRaw, ReadRollup and ReadSeries. An ambiguous name alone fails instead of producing a merged chart. Session statistics carry the same SeriesId.

The service registers immutable descriptors before publishing. The writer looks up the unit in that append-only registry. Only known source names and units are stored verbatim. Unknown labels get distinct random aliases for the writer lifetime. Indexed GPU, disk and network slots get fresh random epochs on every discovery (one fixed discovery per service writer). A removed device stays unavailable until a new discovery. Even the same device can produce separate series after restart. A replacement invisible to the provider within a still-live binding cannot be detected by the store. Machine totals such as CPU and RAM are not individual adapter identities. Local OpenCode activity has no verified account dimension; activity deduplication remains separate (CER-M8-001).

Quota providers attach a random scope before queueing. It follows the verified local owner generation, not a token, physical identifier or authentication pseudonym. Where the source only distinguishes credential generations, rotation can split the series. Ark Agent Plan and Qoder CN compare verified fields with a process-private equality tag; neither tag nor fields reach history or IPC. Quota values without a scope are rejected. Codex and Cursor include the corresponding observation's window length; unknown duration is a separate key, never filled from a previous poll. Named buckets on other providers remain distinct by MetricId; a reset date alone does not establish duration. Changes to the ZCode weekly bucket number (including absent or invalid metadata) split the series without treating that number as a duration. Reopening the service starts new account epochs. The catalog retains identities even after data expires; review growth and selection on long-lived stores.

Since v4 the store preserves raw decimal values as invariant text. The numeric column provides a binary64 approximation for charts, rollups and session statistics, unsuitable for billing. An upgrade projects retained Fresh decimals in the schema transaction, including buckets already closed. Invalid text contributes no value. Expired samples and old session statistics cannot be reconstructed. Until the writer upgrades the database, readers expose legacy decimals only through ReadRaw. Earlier builds reject a newer schema. Back up the database and sidecars with both processes stopped before upgrading if you need to revert.

A Fresh row owns its series and millisecond. A replay is accepted without changing session statistics. A new observation timestamped before the active session started is retained under the normal history rules, not counted in that game's statistics or retroactively assigned to an earlier game. This does not rebuild summaries already stored. A late Fresh numeric row extends completed minute and hour aggregates in the same transaction, including after clock rollback. If the underlying counts show that detail has expired, a new late row for that bucket is rejected because replay can no longer be ruled out. Maintenance never rewinds and rebuilds an aggregate from a pruned suffix. Existing aggregates cannot recover detail lost in previous builds. When a selected chart range begins inside a game at another record's final millisecond, History omits that instant instead of assigning the other game's last reading to the selection. Pruned partial buckets are not reconstructed. At a newly recorded session start, an optional v5 metadata key identifies only series whose first millisecond was already occupied or obscured by an older aggregate. A database trigger deletes this key with its session, even when retention runs under an older v5 writer; a reused id cannot inherit the prior marker. The chart skips the marked millisecond without changing raw data, UTC timestamps or another series. Older writers do not record this evidence: when a previous record ends exactly as a new one starts, attribution in older files can remain ambiguous.

Series read one SQLite snapshot. They prefer raw observations up to two hours, minutes through three days and hours thereafter. When detail has expired they select a coarser retained tier. Only complete buckets inside the half-open interval contribute directly. Partial edges use finer data where retained. Counts weight the mean by observations, and raw state interruptions mark line breaks.

If a game report is dated before its session start, the wall clock went back. The writer ends that record at the last instant it saw. If the same game is still running, it opens a second record with the same name, so later samples still count. Timestamps and statistics are not rewritten. Samples delivered between the correction and the next game report are not counted. The two records can overlap in wall time; History then returns no chart at all for a selection whose attribution is ambiguous, including the part recorded before the correction. A correction that stays after the session start does not split it.

Session headers and statistics are read in one SQLite snapshot, even if a writer closes a session or prunes data while the reader is iterating.

A flush takes at most the backlog it saw at the start, in FIFO transactions of up to 1024 observations. Producers cannot extend it by refilling the queue. A failed batch counts as dropped; earlier commits stand. Later queued observations wait for the next flush instead of repeating a busy timeout immediately. On final disposal a failed batch also leaves the remaining queue counted as dropped. This bounds rows, not disk latency. After rollback, the next append must reload the committed catalog and session statistics in its transaction before accepting new rows. Another read failure keeps this requirement in force.

Live [loss counters](METRICS.md#recorder-diagnostics) and health indicators bypass the recording queue. The service reports two additional local diagnostics every five seconds when recording is requested:

- `cerith.history.last_commit` is the UTC time sampled just after an append committed at least one accepted observation. Replays can count; this does not establish a new row, freshness of measurements or power-loss durability. It is unavailable until the first such commit of this run. Empty, rejected-only or failed batches and maintenance do not advance it.
- `cerith.history.maintenance_failed` is unavailable before the first completed maintenance attempt, then true for failure or false for success. The recorder checks elapsed monotonic time for the hourly interval after success and the one-minute retry after failure. Retention cutoffs use UTC.

If opening the requested store fails with a Windows sharing or lock violation, the recorder retries on its normal loop after at least ten seconds of monotonic time. Each attempt goes through the same exclusive writer lease and catalog checks. Live telemetry continues. The recorder counts eligible observations missed while waiting and never queues them for replay. Recording starts with new observations once the store opens. Other failures, including denied access and invalid catalogs, still require a restart after the underlying issue is resolved.

All four diagnostics report `history_disabled` without values until the store opens. Tests exercise a competing writer on a temporary database, SQLite page limits, a second WAL connection and read-only fault injection. They do not prove physical disk, ACL, power-loss or sleep behavior.

## Dependency direction

```text
UI → Core contracts
Providers → Core contracts
Storage → Core contracts
Platform integrations → contracts

Core → no UI/provider implementation
```

Circular dependencies are defects.
