#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal sealed class HistoryChart
{
    private readonly TimeSpan _threshold;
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

        _threshold = series.Resolution switch
        {
            HistoryResolution.Hour => TimeSpan.FromHours(1),
            HistoryResolution.Minute => TimeSpan.FromMinutes(1),
            _ => TimeSpan.FromSeconds(2)
        };
        var segments = new List<Range>();
        var first = 0;
        for (var i = 1; i < points.Count; i++)
        {
            if (!AfterGap(i)) continue;
            segments.Add(first..i);
            first = i;
        }
        segments.Add(first..points.Count);
        Segments = segments;
    }

    private bool AfterGap(int index) => index > 0 && (Series.Points[index].BreakBefore ||
        Series.Points[index].At - Series.Points[index - 1].At > _threshold);

    internal static string Format(double value) => value.ToString(
        Math.Abs(value) >= 1_000_000 || Math.Abs(value) is > 0 and < 0.01 ? "G6" : "N2");

    internal string DescribePoint(int index, string? unit, TimeZoneInfo zone)
    {
        var point = Series.Points[index];
        var time = TimeZoneInfo.ConvertTime(point.At, zone).ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'zzz", CultureInfo.InvariantCulture);
        var label = $"{index + 1}/{Series.Points.Count}  ·  {time}" + (AfterGap(index) ? "  ·  after gap" : "");
        var suffix = string.IsNullOrEmpty(unit) ? "(unit unknown)" : unit;
        if (Series.Resolution == HistoryResolution.Raw) return $"{label}  ·  {Format(point.Average)} {suffix}";

        var bucket = Series.Resolution == HistoryResolution.Minute ? "minute" : "hour";
        return $"{label}  ·  {bucket} bucket  ·  mean {Format(point.Average)} {suffix}" +
            $"  ·  min {Format(point.Min)}  ·  max {Format(point.Max)}  ·  {point.Count:N0} {(point.Count == 1 ? "sample" : "samples")}";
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
