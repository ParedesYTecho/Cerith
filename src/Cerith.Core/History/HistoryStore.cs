#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cerith.Core.History;

public sealed record HistoryPoint(DateTimeOffset At, MetricState State, MetricConfidence Confidence, MetricValue? Value);

public sealed record HistoryBucket(DateTimeOffset Start, long Count, double Min, double Max, double Average);

public sealed record HistoryRetention(TimeSpan Raw, TimeSpan Minute, TimeSpan Hour)
{
    public static HistoryRetention Default { get; } = new(TimeSpan.FromHours(12), TimeSpan.FromDays(90), TimeSpan.FromDays(730));
}

public readonly record struct HistoryAppendResult(int Written, int Rejected);

/// <summary>
/// Local time-series store over winsqlite3. One writer (<see cref="OpenWriter"/>), any number of read-only readers.
/// Tiers: raw samples, one-minute rollups, one-hour rollups (numeric Fresh values only).
/// </summary>
public sealed partial class HistoryStore : IDisposable
{
    private const int SchemaVersion = 5, ApplicationId = 0x43455248;
    private const long MinuteMs = 60_000, HourMs = 3_600_000, RollupDelayMs = 5 * MinuteMs;
    private const int MaxTextBytes = 1024;
    private static readonly string LegacyNumericKinds = $"{(int)MetricValueKind.Double},{(int)MetricValueKind.Int64}";
    private static readonly string NumericKinds = $"{LegacyNumericKinds},{(int)MetricValueKind.Decimal}";
    private bool DecimalIndexReady => _writerLease is not null || _db.ScalarInt64("PRAGMA user_version") >= 4;

    private static bool IsNumeric(MetricValueKind? kind) =>
        kind is MetricValueKind.Double or MetricValueKind.Int64 or MetricValueKind.Decimal;

    private static double Number(MetricValue value) => value.Kind switch
    {
        MetricValueKind.Double => value.AsDouble(),
        MetricValueKind.Int64 => value.AsInt64(),
        MetricValueKind.Decimal => (double)value.AsDecimal(),
        _ => throw new ArgumentException("Expected numeric metric.", nameof(value))
    };

    private readonly SqliteHandle _db;
    private readonly SafeFileHandle? _writerLease;
    private readonly Dictionary<SeriesKey, (long Id, MetricValueKind Kind)> _metrics = new();
    private readonly Dictionary<long, (long At, MetricState State)> _lastState = new();
    private SqliteHandle.Statement? _insert;
    private SqliteHandle.Statement? _latestSample;
    private bool _reloadAfterRollback;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cerith", "history.db");

    private HistoryStore(SqliteHandle db, SafeFileHandle? writerLease = null)
    {
        _db = db;
        _writerLease = writerLease;
    }

    public static HistoryStore OpenWriter(string path, MetricRegistry? registry = null)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // SQLite serializes transactions, not writer lifetimes. Only the handle (never the file's
        // existence) claims the store across sessions, including migration and crash recovery.
        var lease = File.OpenHandle(path + ".writer", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        SqliteHandle? db = null;
        try
        {
            // A pre-lease service in another Windows session cannot see our local compatibility
            // mutex. Reject an already open read/write database; existing readers are allowed.
            if (File.Exists(path))
                File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read).Dispose();
            db = new SqliteHandle(path, readOnly: false, busyMilliseconds: 5000);
            var existing = db.ScalarInt64("PRAGMA user_version") ?? 0;
            var appId = db.ScalarInt64("PRAGMA application_id") ?? 0;
            var hasTables = db.ScalarInt64("SELECT count(*) FROM sqlite_master") > 0;
            if (appId != ApplicationId && (hasTables || appId != 0 || existing != 0))
                throw new InvalidDataException("Existing file is not a Cerith history store; preserved.");
            if (existing > SchemaVersion) throw new NotSupportedException("History store was written by a newer version; preserved.");

            _ = db.ScalarInt64("PRAGMA journal_mode=WAL");
            db.Execute("PRAGMA synchronous=NORMAL");
            db.Execute("BEGIN IMMEDIATE");
            if (existing < SchemaVersion) CreateCatalog(db, hasTables || existing != 0);
            db.Execute("CREATE TABLE IF NOT EXISTS sample(metric INTEGER NOT NULL, at INTEGER NOT NULL, state INTEGER NOT NULL, " +
                       "confidence INTEGER NOT NULL, num, txt TEXT, PRIMARY KEY(metric, at)) WITHOUT ROWID");
            db.Execute("CREATE TABLE IF NOT EXISTS rollup(bucket INTEGER NOT NULL, metric INTEGER NOT NULL, start INTEGER NOT NULL, " +
                       "n INTEGER NOT NULL, min REAL NOT NULL, max REAL NOT NULL, sum REAL NOT NULL, PRIMARY KEY(bucket, metric, start)) WITHOUT ROWID");
            db.Execute("CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value INTEGER NOT NULL) WITHOUT ROWID");
            db.Execute("CREATE TABLE IF NOT EXISTS session(id INTEGER PRIMARY KEY, label TEXT NOT NULL, start INTEGER NOT NULL, \"end\" INTEGER)");
            // v5 writers unaware of occupied start keys still execute this on pruning. Without
            // it SQLite could recycle the id at the same UTC instant, attaching an orphan key.
            db.Execute($"""
                CREATE TRIGGER IF NOT EXISTS session_edge_v2_delete AFTER DELETE ON session
                BEGIN
                    DELETE FROM meta WHERE key>='{OccupiedStartPrefix}'||OLD.id||'/'
                        AND key<'{OccupiedStartPrefix}'||OLD.id||'/~';
                END
                """);
            db.Execute("CREATE TABLE IF NOT EXISTS session_stat(session INTEGER NOT NULL, metric INTEGER NOT NULL, " +
                       "n INTEGER NOT NULL, min REAL NOT NULL, max REAL NOT NULL, sum REAL NOT NULL, PRIMARY KEY(session, metric)) WITHOUT ROWID");
            db.Execute("CREATE TABLE IF NOT EXISTS ai_event(source TEXT NOT NULL, at INTEGER NOT NULL, model TEXT NOT NULL, provider TEXT NOT NULL, " +
                       "input INTEGER NOT NULL, output INTEGER NOT NULL, reasoning INTEGER NOT NULL, cache_read INTEGER NOT NULL, " +
                       "cache_write INTEGER NOT NULL, PRIMARY KEY(source, at)) WITHOUT ROWID");
            if (hasTables) CheckCatalogReferences(db);
            var store = new HistoryStore(db, lease) { _registry = registry };
            store.LoadMetrics();
            if (existing < 4) store.IndexRetainedDecimals();
            db.Execute($"PRAGMA application_id={ApplicationId}");
            db.Execute($"PRAGMA user_version={SchemaVersion}");
            db.Execute("COMMIT");

            store.CloseOpenSessions();
            return store;
        }
        catch
        {
            db?.Dispose();
            lease.Dispose();
            throw;
        }
    }

    public static HistoryStore OpenReader(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("History store does not exist.");
        var db = new SqliteHandle(path, readOnly: true, busyMilliseconds: 2000);
        try
        {
            if ((db.ScalarInt64("PRAGMA application_id") ?? 0) != ApplicationId) throw new InvalidDataException("Not a Cerith history store.");
            if ((db.ScalarInt64("PRAGMA user_version") ?? 0) > SchemaVersion) throw new NotSupportedException("History store is newer than this build.");
            return new HistoryStore(db);
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    /// <summary>Writes the batch in one transaction. Non-finite or oversized values and kind changes are rejected and counted.</summary>
    public HistoryAppendResult Append(IReadOnlyList<MetricSnapshot> batch)
    {
        EnsureWriter();
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0) return default;

        _insert ??= _db.Prepare("INSERT INTO sample(metric, at, state, confidence, num, txt) VALUES(?1,?2,?3,?4,?5,?6) " +
            "ON CONFLICT(metric, at) DO UPDATE SET state=excluded.state, confidence=excluded.confidence, num=excluded.num, txt=excluded.txt WHERE sample.state <> 0");
        int written = 0, rejected = 0;
        _db.Execute("BEGIN IMMEDIATE");
        try
        {
            // Recovery reads can fail along with the write. Never resume from partially restored stats.
            if (_reloadAfterRollback)
            {
                LoadMetrics();
                RestoreSession();
                _reloadAfterRollback = false;
            }

            var minuteUntil = Meta("minute_until");
            var hourUntil = Meta("hour_until");
            var latest = Meta("last_seen") ?? long.MinValue;
            foreach (var input in batch)
            {
                var snapshot = ProtectActivityLabel(input);
                var at = snapshot.ObservedAt.ToUnixTimeMilliseconds();
                var late = at < minuteUntil && snapshot.State == MetricState.Fresh &&
                    IsNumeric(snapshot.Value?.Kind);
                if (!TryWrite(snapshot, late, out var metric, out var changed, out var compressed))
                {
                    rejected++;
                    continue;
                }

                written++;
                if (compressed) latest = Math.Max(latest, at);
                if (!changed) continue;
                var previous = _sessionId;
                TrackSession(snapshot, metric, minuteUntil, latest);
                latest = previous != _sessionId ? at : Math.Max(latest, at);
                TrackAiEvent(snapshot);
                if (late)
                {
                    var value = Number(snapshot.Value!.Value);
                    ExtendBucket(metric, at, MinuteMs, value);
                    if (at < hourUntil) ExtendBucket(metric, at, HourMs, value);
                }
            }

            PersistSessionStats();
            if (latest != long.MinValue) SetMeta("last_seen", latest);
            _db.Execute("COMMIT");
        }
        catch
        {
            TryRollback();
            _lastState.Clear();
            _latestActivity.Clear();
            _metrics.Clear();
            ClearSession();
            _reloadAfterRollback = true;
            throw;
        }

        return new HistoryAppendResult(written, rejected);
    }

    public IReadOnlyList<HistoryPoint> ReadRaw(MetricId id, DateTimeOffset from, DateTimeOffset to, int limit = 100_000, long? seriesId = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        var points = new List<HistoryPoint>();
        if (!TryLookup(id, seriesId, out var metric)) return points;

        var labels = id.Value switch
        {
            ModelId => OpenCodeActivityFields.Models,
            ProviderId => OpenCodeActivityFields.Providers,
            _ => default
        };
        var text = labels.IsDefault ? "txt" :
            $"CASE WHEN txt IS NULL THEN NULL WHEN txt COLLATE BINARY IN ({Slots(labels.Length)}) THEN txt ELSE ? END";
        using var statement = _db.Prepare($"SELECT at, state, confidence, num, {text} FROM sample " +
            "WHERE metric=? AND at>=? AND at<? ORDER BY at LIMIT ?");
        var index = 1;
        if (!labels.IsDefault)
        {
            foreach (var label in labels) statement.Bind(index++, label);
            statement.Bind(index++, OpenCodeActivityFields.Redacted);
        }
        statement.Bind(index++, metric.Id);
        statement.Bind(index++, from.ToUnixTimeMilliseconds());
        statement.Bind(index++, to.ToUnixTimeMilliseconds());
        statement.Bind(index, (long)limit);
        while (statement.Step())
        {
            var state = (MetricState)statement.Int64(1);
            MetricValue? value = state is MetricState.Fresh or MetricState.Stale ? Decode(metric.Kind, statement) : null;
            points.Add(new HistoryPoint(DateTimeOffset.FromUnixTimeMilliseconds(statement.Int64(0)), state, (MetricConfidence)statement.Int64(2), value));
        }

        return points;
    }

    /// <summary>Rollup buckets of the given width (one minute or one hour) for numeric metrics.</summary>
    public IReadOnlyList<HistoryBucket> ReadRollup(MetricId id, TimeSpan width, DateTimeOffset from, DateTimeOffset to, long? seriesId = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (width != TimeSpan.FromMinutes(1) && width != TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(width), "Rollup width must be one minute or one hour.");
        var buckets = new List<HistoryBucket>();
        if (!TryLookup(id, seriesId, out var metric)) return buckets;

        using var statement = _db.Prepare("SELECT start, n, min, max, sum FROM rollup WHERE bucket=?1 AND metric=?2 AND start>=?3 AND start<?4 ORDER BY start");
        statement.Bind(1, (long)width.TotalMilliseconds);
        statement.Bind(2, metric.Id);
        statement.Bind(3, from.ToUnixTimeMilliseconds());
        statement.Bind(4, to.ToUnixTimeMilliseconds());
        while (statement.Step())
        {
            var count = statement.Int64(1);
            buckets.Add(new HistoryBucket(DateTimeOffset.FromUnixTimeMilliseconds(statement.Int64(0)), count,
                statement.Double(2), statement.Double(3), statement.Double(4) / count));
        }

        return buckets;
    }

    /// <summary>Rolls completed buckets up, then deletes data past retention. Raw data is never deleted before it has been rolled up.</summary>
    public void Maintain(DateTimeOffset now, HistoryRetention retention)
    {
        EnsureWriter();
        ArgumentNullException.ThrowIfNull(retention);
        var nowMs = now.ToUnixTimeMilliseconds();
        var safeNow = nowMs - RollupDelayMs;

        _db.Execute("BEGIN IMMEDIATE");
        try
        {
            RollUpMinutes(safeNow);
            RollUpHours(safeNow);
            Prune("sample", "at", nowMs - (long)retention.Raw.TotalMilliseconds, "minute_until", "");
            Prune("rollup", "start", nowMs - (long)retention.Minute.TotalMilliseconds, "hour_until", $"bucket={MinuteMs} AND ");
            Prune("rollup", "start", nowMs - (long)retention.Hour.TotalMilliseconds, null, $"bucket={HourMs} AND ");
            PruneSessions(nowMs - (long)retention.Hour.TotalMilliseconds);
            PruneAiEvents(nowMs - (long)retention.Hour.TotalMilliseconds);
            _db.Execute("COMMIT");
            _lastState.Clear(); // a state row may just have been pruned; the next snapshot must store its state again
        }
        catch
        {
            TryRollback();
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            if (_writerLease is { IsClosed: false }) TryCloseOpenSessions();
        }
        finally
        {
            _insert?.Dispose();
            _insert = null;
            _latestSample?.Dispose();
            _latestSample = null;
            _db.Dispose();
            _writerLease?.Dispose();
        }
    }

    // A replay cannot be distinguished from a new observation once the original rows have expired.
    private bool HasPrunedDetail(long metric, long at)
    {
        using var check = _db.Prepare($"""
            SELECT 1 FROM rollup WHERE metric=?1 AND NOT EXISTS (
                SELECT 1 FROM sample WHERE metric=?1 AND at=?4 AND state={(int)MetricState.Fresh}) AND (
                (bucket={MinuteMs} AND start=?2 AND n > (
                    SELECT count(*) FROM sample WHERE metric=?1 AND at>=?2 AND at<?2+{MinuteMs}
                        AND state={(int)MetricState.Fresh} AND num IS NOT NULL))
                OR (bucket={HourMs} AND start=?3 AND n > (
                    SELECT coalesce(sum(n),0) FROM rollup WHERE metric=?1 AND bucket={MinuteMs}
                        AND start>=?3 AND start<?3+{HourMs})))
            """);
        check.Bind(1, metric);
        check.Bind(2, at / MinuteMs * MinuteMs);
        check.Bind(3, at / HourMs * HourMs);
        check.Bind(4, at);
        return check.Step();
    }

    private void ExtendBucket(long metric, long at, long width, double value)
    {
        using var update = _db.Prepare("""
            INSERT INTO rollup(bucket,metric,start,n,min,max,sum) VALUES(?1,?2,?3,1,?4,?4,?4)
            ON CONFLICT(bucket,metric,start) DO UPDATE SET n=n+1,min=min(min,?4),max=max(max,?4),sum=sum+?4
            """);
        update.Bind(1, width);
        update.Bind(2, metric);
        update.Bind(3, at / width * width);
        update.Bind(4, value);
        update.StepDone();
    }

    private bool TryWrite(MetricSnapshot snapshot, bool late, out long seriesId, out bool changed, out bool compressed)
    {
        seriesId = 0;
        changed = compressed = false;
        var hasValue = snapshot.Value.HasValue && snapshot.State is MetricState.Fresh or MetricState.Stale;
        if (hasValue && snapshot.Scope is null && snapshot.MetricId.Value.StartsWith("ai.", StringComparison.Ordinal) &&
            !snapshot.MetricId.Value.StartsWith(OpenCodePrefix, StringComparison.Ordinal)) return false;
        if (snapshot.WindowDuration is { Ticks: <= 0 }) return false;

        object? number = null;
        string? text = null;
        if (hasValue && !TryEncode(snapshot.Value!.Value, out number, out text)) return false;

        var key = KeyFor(snapshot);
        var kind = hasValue ? snapshot.Value!.Value.Kind : MetricValueKind.None;
        if (!Resolve(key, kind, out var metric, out var created)) return false;
        seriesId = metric.Id;
        var at = snapshot.ObservedAt.ToUnixTimeMilliseconds();
        if (!hasValue && _lastState.TryGetValue(seriesId, out var last) && at >= last.At && last.State == snapshot.State)
        {
            compressed = true;
            return true;
        }

        if (late && HasPrunedDetail(metric.Id, at)) return false;

        _insert!.Reset();
        _insert.Bind(1, metric.Id);
        _insert.Bind(2, at);
        _insert.Bind(3, (long)snapshot.State);
        _insert.Bind(4, (long)snapshot.Confidence);
        switch (number)
        {
            case long integer: _insert.Bind(5, integer); break;
            case double real: _insert.Bind(5, real); break;
            default: _insert.BindNull(5); break;
        }

        if (text is null) _insert.BindNull(6); else _insert.Bind(6, text);
        _insert.StepDone();
        changed = _db.RowChanged;
        if (changed)
        {
            if (created) _lastState[seriesId] = (at, snapshot.State);
            else TrackLatestState(seriesId, at, snapshot.State);
        }
        return true;
    }

    private void TrackLatestState(long seriesId, long at, MetricState state)
    {
        if (_lastState.TryGetValue(seriesId, out var latest))
        {
            if (at >= latest.At) _lastState[seriesId] = (at, state);
            return;
        }

        // Only a missing value can start a run we would compress. Defer the lookup until then.
        if (state is MetricState.Fresh or MetricState.Stale) return;

        // After a restart, rollback or prune the first delivery may predate a retained row.
        var row = _latestSample ??= _db.Prepare("SELECT at,state FROM sample WHERE metric=?1 ORDER BY at DESC LIMIT 1");
        try
        {
            row.Bind(1, seriesId);
            if (row.Step()) _lastState[seriesId] = (row.Int64(0), (MetricState)row.Int64(1));
        }
        finally { row.Reset(); }
    }

    private static bool TryEncode(MetricValue value, out object? number, out string? text)
    {
        number = null;
        text = null;
        switch (value.Kind)
        {
            case MetricValueKind.Double:
                var real = value.AsDouble();
                if (!double.IsFinite(real)) return false;
                number = real;
                return true;
            case MetricValueKind.Int64: number = value.AsInt64(); return true;
            case MetricValueKind.Boolean: number = value.AsBoolean() ? 1L : 0L; return true;
            case MetricValueKind.TimeSpan: number = value.AsTimeSpan().Ticks; return true;
            case MetricValueKind.DateTimeOffset: number = value.AsDateTimeOffset().ToUnixTimeMilliseconds(); return true;
            case MetricValueKind.Decimal:
                // The raw value stays exact. Only charts and aggregates use the binary64 projection.
                text = value.AsDecimal().ToString(CultureInfo.InvariantCulture);
                number = Number(value);
                return true;
            case MetricValueKind.String:
                text = value.AsString();
                return Encoding.UTF8.GetByteCount(text) <= MaxTextBytes;
            default: return false;
        }
    }

    private static MetricValue? Decode(MetricValueKind kind, SqliteHandle.Statement row)
    {
        if (kind == MetricValueKind.None) return null;
        if (kind is MetricValueKind.Decimal or MetricValueKind.String)
        {
            var text = row.Text(4);
            if (text is null) return null;
            if (kind == MetricValueKind.String) return MetricValue.From(text);
            return TryDecimal(text, out var value) ? MetricValue.From(value) : null;
        }

        if (row.IsNull(3)) return null;
        return kind switch
        {
            MetricValueKind.Double => MetricValue.From(row.Double(3)),
            MetricValueKind.Int64 => MetricValue.From(row.Int64(3)),
            MetricValueKind.Boolean => MetricValue.From(row.Int64(3) != 0),
            MetricValueKind.TimeSpan => MetricValue.From(TimeSpan.FromTicks(row.Int64(3))),
            MetricValueKind.DateTimeOffset => MetricValue.From(DateTimeOffset.FromUnixTimeMilliseconds(row.Int64(3))),
            _ => null
        };
    }

    private static bool TryDecimal(string? text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value);

    // Prior writers kept decimals only in txt. Project surviving rows within the schema transaction.
    private void IndexRetainedDecimals()
    {
        var minuteUntil = Meta("minute_until");
        var hourUntil = Meta("hour_until");
        foreach (var (metric, kind) in _metrics.Values)
        {
            if (kind != MetricValueKind.Decimal) continue;
            using var update = _db.Prepare("UPDATE sample SET num=?3 WHERE metric=?1 AND at=?2");
            var cursor = long.MinValue;
            var rows = new List<(long At, string? Text)>(512);
            while (true)
            {
                rows.Clear();
                using (var read = _db.Prepare($"SELECT at,txt FROM sample WHERE metric=?1 AND at>?2 AND num IS NULL " +
                    $"AND state={(int)MetricState.Fresh} ORDER BY at LIMIT 512"))
                {
                    read.Bind(1, metric);
                    read.Bind(2, cursor);
                    while (read.Step()) rows.Add((read.Int64(0), read.Text(1)));
                }
                if (rows.Count == 0) break;

                foreach (var (at, text) in rows)
                {
                    cursor = at;
                    if (!TryDecimal(text, out var value)) continue;
                    update.Reset();
                    update.Bind(1, metric);
                    update.Bind(2, at);
                    update.Bind(3, (double)value);
                    update.StepDone();
                    if (at < minuteUntil) ExtendBucket(metric, at, MinuteMs, (double)value);
                    if (at < hourUntil) ExtendBucket(metric, at, HourMs, (double)value);
                }
            }
        }
    }

    private void RollUpMinutes(long safeNow)
    {
        var until = safeNow / MinuteMs * MinuteMs;
        var from = Meta("minute_until");
        from ??= _db.ScalarInt64("SELECT min(at) FROM sample") / MinuteMs * MinuteMs;
        if (from is null || from >= until) return;

        using var statement = _db.Prepare(
            $"INSERT OR REPLACE INTO rollup(bucket, metric, start, n, min, max, sum) " +
            $"SELECT {MinuteMs}, s.metric, s.at / {MinuteMs} * {MinuteMs}, count(*), min(s.num), max(s.num), total(s.num) " +
            $"FROM sample s JOIN metric m ON m.id = s.metric " +
            $"WHERE s.at >= ?1 AND s.at < ?2 AND s.state = {(int)MetricState.Fresh} AND m.kind IN ({NumericKinds}) AND s.num IS NOT NULL " +
            $"GROUP BY s.metric, s.at / {MinuteMs}");
        statement.Bind(1, from.Value);
        statement.Bind(2, until);
        statement.StepDone();
        SetMeta("minute_until", until);
    }

    private void RollUpHours(long safeNow)
    {
        var minuteUntil = Meta("minute_until");
        if (minuteUntil is null) return;
        var until = Math.Min(safeNow, minuteUntil.Value) / HourMs * HourMs;
        var from = Meta("hour_until");
        from ??= _db.ScalarInt64($"SELECT min(start) FROM rollup WHERE bucket={MinuteMs}") / HourMs * HourMs;
        if (from is null || from >= until) return;

        using var statement = _db.Prepare(
            $"INSERT OR REPLACE INTO rollup(bucket, metric, start, n, min, max, sum) " +
            $"SELECT {HourMs}, metric, start / {HourMs} * {HourMs}, sum(n), min(min), max(max), sum(sum) FROM rollup " +
            $"WHERE bucket = {MinuteMs} AND start >= ?1 AND start < ?2 GROUP BY metric, start / {HourMs}");
        statement.Bind(1, from.Value);
        statement.Bind(2, until);
        statement.StepDone();
        SetMeta("hour_until", until);
    }

    // Deletes rows older than the cutoff, but never past the watermark proving they were rolled up.
    private void Prune(string table, string column, long cutoff, string? watermarkKey, string prefix)
    {
        var limit = cutoff;
        if (watermarkKey is not null)
        {
            var watermark = Meta(watermarkKey);
            if (watermark is null) return;
            limit = Math.Min(limit, watermark.Value);
        }

        using var statement = _db.Prepare($"DELETE FROM {table} WHERE {prefix}{column} < ?1");
        statement.Bind(1, limit);
        statement.StepDone();
    }

    private long? Meta(string key)
    {
        using var statement = _db.Prepare("SELECT value FROM meta WHERE key=?1");
        statement.Bind(1, key);
        return statement.Step() ? statement.Int64(0) : null;
    }

    private void SetMeta(string key, long value)
    {
        using var statement = _db.Prepare("INSERT OR REPLACE INTO meta(key, value) VALUES(?1, ?2)");
        statement.Bind(1, key);
        statement.Bind(2, value);
        statement.StepDone();
    }

    private bool TryRollback()
    {
        try
        {
            _db.Execute("ROLLBACK");
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void EnsureWriter()
    {
        if (_writerLease is null) throw new InvalidOperationException("History store was opened read-only.");
    }
}
