#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal static class ImportedHistory
{
    // Do not turn Stale snapshots into live chart samples or rollups.
    internal static string Describe(HistoryStore store, HistoryMetric metric, DateTimeOffset from, DateTimeOffset to)
    {
        if (metric.IsLegacy || !ManualQuota.Matches(metric.MetricId, metric.Source))
            throw new ArgumentException("Expected an imported series.", nameof(metric));

        const int limit = 8;
        var points = store.ReadRaw(metric.MetricId, from, to, limit + 1, metric.SeriesId);
        var lines = new List<string> { "Manual import · Unverified · Not live or included in statistics." };
        for (int i = 0; i < Math.Min(limit, points.Count); i++)
        {
            var point = points[i];
            if (point.State != MetricState.Stale || point.Value is not { } value) continue;
            var text = value.Kind switch
            {
                MetricValueKind.Decimal => value.AsDecimal().ToString(CultureInfo.InvariantCulture),
                MetricValueKind.Double => value.AsDouble().ToString("G", CultureInfo.InvariantCulture),
                _ => null
            };
            if (text is null) continue;
            lines.Add($"{point.At.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff} UTC · {text} {metric.Unit}");
        }
        if (lines.Count == 1) lines.Add("No retained imported reading in this range.");
        if (points.Count > limit) lines.Add("First eight records only. Narrow the time range to inspect more.");
        return string.Join(Environment.NewLine, lines);
    }
}
