#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal sealed class HistoryChart
{
    internal HistorySeries Series { get; }
    internal long Count { get; }
    internal double Minimum { get; }
    internal double Maximum { get; }
    internal double Mean { get; }
    internal IReadOnlyList<Range> Segments { get; }

    internal HistoryChart(HistorySeries series)
    {
        Series = series;
        var points = series.Points;
        Count = points.Sum(p => p.Count);
        Minimum = points.Min(p => p.Min);
        Maximum = points.Max(p => p.Max);
        Mean = points.Sum(p => p.Average * (p.Count / (double)Count));

        var threshold = series.Resolution switch
        {
            HistoryResolution.Hour => TimeSpan.FromHours(1),
            HistoryResolution.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromSeconds(2)
        };
        var segments = new List<Range>();
        var first = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (!points[i].BreakBefore && points[i].At - points[i - 1].At <= threshold) continue;
            segments.Add(first..i);
            first = i;
        }
        segments.Add(first..points.Count);
        Segments = segments;
    }

    internal int Nearest(DateTimeOffset time)
    {
        var points = Series.Points;
        var low = 0;
        var high = points.Count - 1;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (points[mid].At < time) low = mid + 1;
            else high = mid;
        }
        return low > 0 && time - points[low - 1].At < points[low].At - time ? low - 1 : low;
    }
}
