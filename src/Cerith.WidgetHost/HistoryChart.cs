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

    private bool AfterGap(int index) => Series.Points[index].BreakBefore ||
        (index > 0 && Series.Points[index].At - Series.Points[index - 1].At > _threshold);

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

    // No free text in cells: labels, units, account and application names stay out of the CSV.
    // These are the plotted doubles, not an export of the original Int64 or Decimal values.
    internal (int Shown, string Csv)? PreviewCsv(DateTimeOffset from, DateTimeOffset to)
    {
        // HistoryStore clips the first bucket and the exclusive end to Unix milliseconds.
        from = DateTimeOffset.FromUnixTimeMilliseconds(from.ToUnixTimeMilliseconds());
        to = DateTimeOffset.FromUnixTimeMilliseconds(to.ToUnixTimeMilliseconds());
        var level = Series.Resolution switch
        {
            HistoryResolution.Raw => "raw",
            HistoryResolution.Minute => "minute",
            HistoryResolution.Hour => "hour",
            _ => null
        };
        var points = Series.Points;
        if (level is null || points[0].At < from || points[^1].At >= to) return null;
        var count = Math.Min(8, points.Count);
        var lines = new string[count + 1];
        lines[0] = "schema,at_utc,level,after_gap,samples,value,mean,min,max";
        for (var i = 0; i < count; i++)
        {
            var point = points[i];
            if (point.At < from || point.At >= to || point.Count < 1 || !double.IsFinite(point.Average) ||
                !double.IsFinite(point.Min) || !double.IsFinite(point.Max)) return null;
            var at = point.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var values = Series.Resolution == HistoryResolution.Raw
                ? FormattableString.Invariant($"{point.Average:R},,,")
                : FormattableString.Invariant($",{point.Average:R},{point.Min:R},{point.Max:R}");
            lines[i + 1] = FormattableString.Invariant($"chart.v1,{at},{level},{(AfterGap(i) ? 1 : 0)},{point.Count},{values}");
        }
        return (count, string.Join("\r\n", lines));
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
