#nullable enable

using System;
using System.Collections.Generic;
using System.IO;

namespace Cerith.Core.History;

/// <summary>SeriesId is local to this database. Never infer identity from a device ordinal or a live descriptor.</summary>
public sealed record HistoryMetric(long SeriesId, MetricId MetricId, MetricValueKind Kind, string? Source, string? Unit,
    TimeSpan? WindowDuration, bool IsLegacy);

public sealed partial class HistoryStore
{
    private readonly record struct SeriesKey(string Name, string Source, string Unit, string Scope, long WindowTicks);
    private MetricRegistry? _registry;
    private readonly Dictionary<string, string> _opaque = new(StringComparer.Ordinal);

    // Registration is append-only. A service discovers one fixed set of adapters per writer lifetime:
    // removed objects go unavailable; replacements are not bound until the next discovery.
    private SeriesKey KeyFor(MetricSnapshot snapshot)
    {
        var name = snapshot.MetricId.Value;
        var scope = snapshot.Scope?.Epoch ?? "";
        if (scope.Length == 0 && (name.StartsWith("gpu.", StringComparison.Ordinal) ||
            name.StartsWith("storage.", StringComparison.Ordinal) || name.StartsWith("network.", StringComparison.Ordinal)))
        {
            var end = name.IndexOf('.', name.IndexOf('.') + 1);
            if (end > 0) scope = Opaque(name[..end]);
        }

        var source = snapshot.Source ?? "";
        var unit = "?";
        if (_registry is not null && _registry.TryGet(snapshot.MetricId, out var descriptor))
        {
            unit = descriptor!.Unit ?? "";
            if (unit == "?" || !PublicUnit(unit)) unit = ManualQuota.UnitKey(name, source, unit) ?? Opaque(unit);
        }
        return new(name, PublicSource(source) ? source : ManualQuota.StorageKey(name, source) ?? Opaque(source), unit,
            scope, snapshot.WindowDuration?.Ticks ?? 0);
    }

    // Unknown labels may contain identifiers. Keep them distinct without persisting the text or a hash of it.
    private string Opaque(string label)
    {
        if (!_opaque.TryGetValue(label, out var value)) _opaque[label] = value = Guid.NewGuid().ToString("N");
        return value;
    }

    private static bool PublicSource(string value) => value is "" or "LibreHardwareMonitor" or "GlobalMemoryStatusEx" or
        "PresentMon" or "Windows" or "Codex.Usage.ReadOnly.v1" or "Cursor.UsageSummary.v1" or
        "Cursor.GrokBot.UsageStatus.v1" or "Antigravity.LocalLanguageServer.RetrieveUserQuotaSummary.v1" or
        "ArkCodingPlan.Usage.Plan.ReadOnly.v1" or "ArkCli.AgentPlanUsage.v1" or "ZCode.CodingPlan.ReadOnly.v1" or
        "GitHubCopilot.GhCli.ReadOnly.v1" or "OpenCodeGo.Usage.ReadOnly.v1" or "Kiro.Usage.ACP.v3" or
        "CommandCode.ObservedBillingApi.v1" or "QoderCN.CliControl.v1" or "OpenCode.Activity.Local.v1" or
        "GetSystemTimes" or "GetIPStatistics";

    private static bool PublicUnit(string value) => value is "" or "?" or "%" or "B" or "B/s" or "MHz" or "Hz" or
        "\u00B0C" or "RPM" or "FPS" or "ms" or "s" or "credits" or "Credits" or "AFP" or "json" or "tokens";

    // Only the catalog changes. Existing sample, rollup and session_stat foreign keys keep their numbers.
    // The marker is not a wildcard: even a new sample without descriptor metadata cannot use a legacy row.
    private static void CreateCatalog(SqliteHandle db, bool legacy)
    {
        if (legacy)
        {
            if (db.ScalarInt64("SELECT count(*) FROM pragma_table_info('metric')") != 3)
                throw new InvalidDataException("Unexpected legacy metric catalog.");
            using (var rows = db.Prepare("SELECT id,name,kind FROM metric"))
                while (rows.Step()) ValidateEntry(rows);
            db.Execute("ALTER TABLE metric RENAME TO metric_legacy");
        }
        db.Execute("""
            CREATE TABLE metric(id INTEGER PRIMARY KEY, name TEXT NOT NULL, kind INTEGER NOT NULL,
                source TEXT NOT NULL, unit TEXT NOT NULL, scope TEXT NOT NULL, window_ticks INTEGER NOT NULL,
                UNIQUE(name,source,unit,scope,window_ticks))
            """);
        if (!legacy) return;
        db.Execute("INSERT INTO metric SELECT id,name,kind,'','','legacy',0 FROM metric_legacy");
        db.Execute("DROP TABLE metric_legacy");
    }

    private static void CheckCatalogReferences(SqliteHandle db)
    {
        // A new catalog or session row could otherwise inherit another series' retained history.
        CheckSeries("sample", "");
        CheckSeries("rollup", $"bucket={MinuteMs} AND ");
        CheckSeries("rollup", $"bucket={HourMs} AND ");
        if (db.ScalarInt64($"""
            SELECT 1 FROM rollup WHERE bucket<{MinuteMs} OR (bucket>{MinuteMs} AND bucket<{HourMs})
                OR bucket>{HourMs} LIMIT 1
            """) == 1)
            throw new InvalidDataException("History contains an unknown rollup tier.");
        if (db.ScalarInt64("""
            SELECT 1 FROM session_stat s LEFT JOIN metric m ON m.id=s.metric
                LEFT JOIN session g ON g.id=s.session WHERE m.id IS NULL OR g.id IS NULL LIMIT 1
            """) == 1)
            throw new InvalidDataException("History contains an unknown session or metric reference.");

        // Seek once per distinct series in the primary key, not once per retained observation.
        void CheckSeries(string table, string tier)
        {
            if (db.ScalarInt64($"""
                WITH RECURSIVE refs(id) AS (
                    SELECT min(metric) FROM {table} WHERE {tier}1
                    UNION ALL
                    SELECT (SELECT min(metric) FROM {table} WHERE {tier}metric>refs.id)
                    FROM refs WHERE id IS NOT NULL
                )
                SELECT 1 FROM refs LEFT JOIN metric m ON m.id=refs.id
                    WHERE refs.id IS NOT NULL AND m.id IS NULL LIMIT 1
                """) == 1)
                throw new InvalidDataException("History contains an unknown metric reference.");
        }
    }

    private static void ValidateEntry(SqliteHandle.Statement row)
    {
        if (!row.IsInteger(0) || !row.IsText(1) || !row.IsInteger(2) ||
            row.Text(1) is not { } name || string.IsNullOrWhiteSpace(name) || name != name.Trim() ||
            row.Int64(2) is < 0 or > int.MaxValue || !Enum.IsDefined((MetricValueKind)row.Int64(2)))
            throw new InvalidDataException("Invalid metric catalog entry.");
    }

    private void LoadMetrics()
    {
        using var rows = _db.Prepare("SELECT id,name,kind,source,unit,scope,window_ticks FROM metric");
        while (rows.Step())
        {
            ValidateEntry(rows);
            var (source, unit, scope) = (rows.Text(3), rows.Text(4), rows.Text(5));
            if (source is null || unit is null || scope is null || !rows.IsInteger(6) || rows.Int64(6) < 0 ||
                (!PublicSource(source) && !Guid.TryParseExact(source, "N", out _)) ||
                (!PublicUnit(unit) && !Guid.TryParseExact(unit, "N", out _)) ||
                (scope is not ("" or "legacy") && !Guid.TryParseExact(scope, "N", out _)) ||
                !_metrics.TryAdd(new(rows.Text(1)!, source, unit, scope, rows.Int64(6)),
                    (rows.Int64(0), (MetricValueKind)rows.Int64(2))))
                throw new InvalidDataException("Invalid series identity.");
        }
    }

    /// <summary>Each recorded identity separately, newest catalog entry first within a name.</summary>
    public IReadOnlyList<HistoryMetric> ReadCatalog(bool numericOnly = false)
    {
        // The writer can upgrade between opening the reader and selecting the version-specific columns.
        _db.Execute("BEGIN");
        try { return ReadCatalogSnapshot(numericOnly); }
        finally { _db.Execute("ROLLBACK"); }
    }

    private IReadOnlyList<HistoryMetric> ReadCatalogSnapshot(bool numericOnly)
    {
        var result = new List<HistoryMetric>();
        var fields = _db.ScalarInt64("PRAGMA user_version") >= 5 ? "source,unit,window_ticks,scope='legacy'" : "'','',0,1";
        var where = numericOnly ? $"WHERE kind IN ({(DecimalIndexReady ? NumericKinds : LegacyNumericKinds)})" : "";
        using var rows = _db.Prepare($"SELECT id,name,kind,{fields} FROM metric {where} ORDER BY name,id DESC");
        while (rows.Step())
        {
            ValidateEntry(rows);
            var (source, unit) = (rows.Text(3) ?? "", rows.Text(4) ?? "");
            var name = rows.Text(1)!;
            var label = source.Length > 0 && PublicSource(source) ? source : ManualQuota.PublicName(name, source);
            result.Add(new(rows.Int64(0), new(name), (MetricValueKind)rows.Int64(2), label,
                unit is not ("" or "?") && PublicUnit(unit) ? unit : ManualQuota.PublicUnit(name, label, unit),
                rows.Int64(5) > 0 ? TimeSpan.FromTicks(rows.Int64(5)) : null, rows.Int64(6) != 0));
        }
        return result;
    }

    private bool TryLookup(MetricId id, long? seriesId, out (long Id, MetricValueKind Kind) metric)
    {
        metric = default;
        using var statement = _db.Prepare("SELECT id,kind FROM metric WHERE name=?1" +
            (seriesId.HasValue ? " AND id=?2" : " LIMIT 2"));
        statement.Bind(1, id.Value);
        if (seriesId.HasValue) statement.Bind(2, seriesId.Value);
        if (!statement.Step()) return false;
        metric = (statement.Int64(0), (MetricValueKind)statement.Int64(1));
        if (statement.Step()) throw new InvalidOperationException("Multiple series for this metric. Select a SeriesId from ReadCatalog.");
        return true;
    }

    // Kind stays fixed within one identity, including when its first observations had no value.
    private bool Resolve(SeriesKey key, MetricValueKind kind, out (long Id, MetricValueKind Kind) metric, out bool created)
    {
        created = false;
        if (_metrics.TryGetValue(key, out metric))
        {
            if (kind == MetricValueKind.None || metric.Kind == kind) return true;
            if (metric.Kind != MetricValueKind.None) return false;
            using var update = _db.Prepare("UPDATE metric SET kind=?1 WHERE id=?2");
            update.Bind(1, (long)kind);
            update.Bind(2, metric.Id);
            update.StepDone();
            metric = (metric.Id, kind);
            _metrics[key] = metric;
            return true;
        }

        using var insert = _db.Prepare("INSERT INTO metric(name,kind,source,unit,scope,window_ticks) VALUES(?1,?2,?3,?4,?5,?6)");
        insert.Bind(1, key.Name);
        insert.Bind(2, (long)kind);
        insert.Bind(3, key.Source);
        insert.Bind(4, key.Unit);
        insert.Bind(5, key.Scope);
        insert.Bind(6, key.WindowTicks);
        insert.StepDone();
        created = true;
        metric = (_db.ScalarInt64("SELECT last_insert_rowid()")!.Value, kind);
        _metrics[key] = metric;
        return true;
    }
}
