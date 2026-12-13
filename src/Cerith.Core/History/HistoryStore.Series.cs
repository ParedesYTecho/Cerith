#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Cerith.Core.History;

public enum HistoryResolution
{
    Raw,
    Minute,
    Hour
}

public sealed record HistorySeriesPoint(DateTimeOffset At, double Min, double Max, double Average, long Count = 1, bool BreakBefore = false);

/// <summary>Chart-ready numeric series. Points exist only where Fresh values were recorded; a missing stretch is a gap, never zero.</summary>
public sealed record HistorySeries(HistoryResolution Resolution, IReadOnlyList<HistorySeriesPoint> Points);

public sealed partial class HistoryStore
{
    private static readonly TimeSpan RawSpanLimit = TimeSpan.FromHours(2), MinuteSpanLimit = TimeSpan.FromDays(3);

    /// <summary>Every metric the store has recorded, by name.</summary>
    public IReadOnlyList<MetricId> ReadMetrics(bool numericOnly = false)
    {
        var ids = new List<MetricId>();
        using var statement = _db.Prepare(numericOnly
            ? $"SELECT DISTINCT name FROM metric WHERE kind IN ({(DecimalIndexReady ? NumericKinds : LegacyNumericKinds)}) ORDER BY name"
            : "SELECT DISTINCT name FROM metric ORDER BY name");
        while (statement.Step()) ids.Add(new MetricId(statement.Text(0)!));
        return ids;
    }

    /// <summary>
    /// Numeric samples in [from, to). Prefer raw up to two hours, minutes up to three days,
    /// then hours. Fall back to retained aggregates if a finer tier has been pruned.
    /// </summary>
    public HistorySeries ReadSeries(MetricId id, DateTimeOffset from, DateTimeOffset to, long? seriesId = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        // Keep watermarks and their underlying rows in the same WAL snapshot across maintenance.
        _db.Execute("BEGIN");
        try { return ReadSeriesSnapshot(id, from, to, seriesId); }
        finally { _db.Execute("ROLLBACK"); }
    }

    private HistorySeries ReadSeriesSnapshot(MetricId id, DateTimeOffset from, DateTimeOffset to, long? seriesId)
    {
        var span = to - from;
        var resolution = span <= RawSpanLimit ? HistoryResolution.Raw : span <= MinuteSpanLimit ? HistoryResolution.Minute : HistoryResolution.Hour;
        if (from >= to) return new HistorySeries(resolution, []);

        if (!TryLookup(id, seriesId, out var metric) || !IsNumeric(metric.Kind) ||
            (metric.Kind == MetricValueKind.Decimal && !DecimalIndexReady))
            return new HistorySeries(resolution, []);

        var start = from.ToUnixTimeMilliseconds();
        var end = to.ToUnixTimeMilliseconds();
        var minuteUntil = Meta("minute_until") ?? start;
        var hourUntil = Meta("hour_until") ?? start;

        if (resolution != HistoryResolution.Hour && MissingDetail(metric.Id, HourMs, start, Math.Min(end, hourUntil)))
            resolution = HistoryResolution.Hour;
        if (resolution == HistoryResolution.Raw && MissingDetail(metric.Id, MinuteMs, start, Math.Min(end, minuteUntil)))
            resolution = HistoryResolution.Minute;

        if (resolution == HistoryResolution.Raw)
        {
            var points = new List<HistorySeriesPoint>();
            var gap = false;
            foreach (var point in ReadRaw(id, from, to, int.MaxValue, metric.Id))
            {
                if (point.State != MetricState.Fresh || point.Value is not { } value)
                {
                    gap = true;
                    continue;
                }
                var number = Number(value);
                points.Add(new(point.At, number, number, number, BreakBefore: gap));
                gap = false;
            }
            return new HistorySeries(resolution, points);
        }

        var width = resolution == HistoryResolution.Minute ? MinuteMs : HourMs;
        var buckets = new SortedDictionary<long, (long N, double Min, double Max, double Sum)>();
        Collect(start, end, width);
        if (buckets.Count == 0) return new HistorySeries(resolution, []);
        var breaks = RetainedBreaks(metric.Id, width, start, end);
        return new HistorySeries(resolution, buckets.Select(b => new HistorySeriesPoint(
            DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(start, b.Key)), b.Value.Min, b.Value.Max,
            b.Value.Sum / b.Value.N, b.Value.N, BreakBefore: breaks.Contains(b.Key))).ToArray());

        // Only entire, completed buckets are safe. Resolve partial edges and the unrolled tail at finer resolution.
        void Collect(long left, long right, long tier)
        {
            if (left >= right) return;
            if (tier == 1)
            {
                using var raw = _db.Prepare($"SELECT at / {width} * {width}, count(*), min(num), max(num), total(num) " +
                    $"FROM sample WHERE metric=?1 AND at>=?2 AND at<?3 AND state={(int)MetricState.Fresh} AND num IS NOT NULL GROUP BY 1");
                raw.Bind(1, metric.Id);
                raw.Bind(2, left);
                raw.Bind(3, right);
                while (raw.Step()) Add(buckets, raw.Int64(0), raw.Int64(1), raw.Double(2), raw.Double(3), raw.Double(4));
                return;
            }

            var next = tier == HourMs ? MinuteMs : 1;
            var first = Ceiling(left, tier);
            var until = Math.Min(right, tier == HourMs ? hourUntil : minuteUntil) / tier * tier;
            if (first >= until)
            {
                Collect(left, right, next);
                return;
            }
            Collect(left, first, next);
            AddRollups(buckets, metric.Id, tier, width, first, until);
            Collect(until, right, next);
        }
    }

    private static long Ceiling(long time, long width) => (time + width - 1) / width * width;

    // Rollups retain numeric Fresh statistics, not state transitions. Follow the raw path's
    // gap rule within this series and selection only; expired state rows cannot be inferred.
    private HashSet<long> RetainedBreaks(long metric, long width, long from, long to)
    {
        // The uncorrelated lookup and the ordered suffix both use (metric, at). No rows
        // cross the interop boundary when the selected interval has no retained gaps.
        using var rows = _db.Prepare($"""
            SELECT at, state={(int)MetricState.Fresh} AND num IS NOT NULL
            FROM sample WHERE metric=?1 AND at<?3 AND at>=(
                SELECT at FROM sample WHERE metric=?1 AND at>=?2 AND at<?3
                    AND (state<>{(int)MetricState.Fresh} OR num IS NULL)
                ORDER BY at LIMIT 1
            ) ORDER BY at
            """);
        rows.Bind(1, metric);
        rows.Bind(2, from);
        rows.Bind(3, to);
        var breaks = new HashSet<long>();
        var gap = false;
        while (rows.Step())
        {
            if (rows.Int64(1) == 0)
            {
                gap = true;
                continue;
            }
            if (gap) breaks.Add(rows.Int64(0) / width * width);
            gap = false;
        }
        return breaks;
    }

    private bool MissingDetail(long metric, long tier, long from, long to)
    {
        var first = Ceiling(from, tier);
        var until = to / tier * tier;
        if (first >= until) return false;

        // A retained suffix can start part-way through a bucket. Compare counts, not just row existence.
        var detail = tier == MinuteMs
            ? $"SELECT count(*) FROM sample WHERE metric=?1 AND at>=r.start AND at<r.start+{MinuteMs} AND state={(int)MetricState.Fresh} AND num IS NOT NULL"
            : $"SELECT coalesce(sum(n),0) FROM rollup WHERE bucket={MinuteMs} AND metric=?1 AND start>=r.start AND start<r.start+{HourMs}";
        using var rows = _db.Prepare($"SELECT 1 FROM rollup r WHERE metric=?1 AND bucket={tier} AND start>=?2 AND start<?3 AND n>({detail}) LIMIT 1");
        rows.Bind(1, metric);
        rows.Bind(2, first);
        rows.Bind(3, until);
        return rows.Step();
    }

    private void AddRollups(SortedDictionary<long, (long N, double Min, double Max, double Sum)> buckets, long metric, long sourceWidth, long targetWidth, long from, long to)
    {
        if (from >= to) return;
        using var statement = _db.Prepare("SELECT start, n, min, max, sum FROM rollup WHERE bucket=?1 AND metric=?2 AND start>=?3 AND start<?4");
        statement.Bind(1, sourceWidth);
        statement.Bind(2, metric);
        statement.Bind(3, from);
        statement.Bind(4, to);
        while (statement.Step())
            Add(buckets, statement.Int64(0) / targetWidth * targetWidth, statement.Int64(1), statement.Double(2), statement.Double(3), statement.Double(4));
    }

    private static void Add(SortedDictionary<long, (long N, double Min, double Max, double Sum)> buckets, long key, long n, double min, double max, double sum)
    {
        buckets[key] = buckets.TryGetValue(key, out var current)
            ? (current.N + n, Math.Min(current.Min, min), Math.Max(current.Max, max), current.Sum + sum)
            : (n, min, max, sum);
    }
}
