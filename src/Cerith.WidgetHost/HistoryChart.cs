#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal readonly record struct HistoryTimePin(HistorySessionHeader Session, DateTimeOffset At)
{
    internal bool IsFor(HistorySessionHeader session) =>
        session.Id == Session.Id && session.Start == Session.Start && StringComparer.Ordinal.Equals(session.Label, Session.Label);
}

internal sealed class HistoryChart
{
    private const int PreviewRows = 8;
    private static readonly TimeSpan PinnedTimeSkewLimit = TimeSpan.FromSeconds(1);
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
        var raw = Series.Resolution == HistoryResolution.Raw;
        var extreme = Minimum == Maximum ? "" : (point.Min == Minimum, point.Max == Maximum) switch
        {
            (true, true) => "  ·  Contains view minimum and maximum",
            (true, false) => raw ? "  ·  Lowest in view" : "  ·  Contains view minimum",
            (false, true) => raw ? "  ·  Highest in view" : "  ·  Contains view maximum",
            _ => ""
        };
        if (raw) return $"{label}  ·  {Format(point.Average)} {suffix}{extreme}";

        var bucket = Series.Resolution == HistoryResolution.Minute ? "minute" : "hour";
        return $"{label}  ·  {bucket} bucket  ·  mean {Format(point.Average)} {suffix}" +
            $"  ·  min {Format(point.Min)}  ·  max {Format(point.Max)}  ·  {point.Count:N0} {(point.Count == 1 ? "sample" : "samples")}{extreme}";
    }

    internal (int Shown, string Csv)? PreviewCsv(DateTimeOffset from, DateTimeOffset to)
    {
        var csv = ProjectChartCsv(from, to, previewOnly: true);
        return csv is null ? null : (Math.Min(PreviewRows, Series.Points.Count), csv);
    }

    // chart.v1 contains plotted doubles, not original Int64 or Decimal values.
    // No free text in cells: labels, units, account and application names stay out.
    internal string? ProjectChartCsv(DateTimeOffset from, DateTimeOffset to, bool previewOnly = false)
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
        if (level is null || points.Count is 0 or > 10_000) return null;
        const string header = "schema,at_utc,level,after_gap,samples,value,mean,min,max";
        var csv = new StringBuilder(header);
        var bytes = Encoding.UTF8.GetByteCount(header);
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point.At < from || point.At >= to || point.Count < 1 || !double.IsFinite(point.Average) ||
                !double.IsFinite(point.Min) || !double.IsFinite(point.Max) || point.Min > point.Max ||
                (i > 0 && point.At.ToUnixTimeMilliseconds() <= points[i - 1].At.ToUnixTimeMilliseconds()) ||
                (Series.Resolution == HistoryResolution.Raw &&
                    (point.Count != 1 || point.Min != point.Average || point.Max != point.Average))) return null;
            // A rounded sum/count can fall just outside an extreme. Allow one binary64
            // epsilon per addition, at most one sample/ms in an hour. Never clamp the result.
            var tolerance = Math.ScaleB(Math.Min(point.Count, 3_600_000L), -52);
            if (point.Min - point.Average > Math.Abs(point.Min) * tolerance ||
                point.Average - point.Max > Math.Abs(point.Max) * tolerance) return null;
            // Validate the entire selection even when only formatting its visible prefix.
            if (previewOnly && i >= PreviewRows) continue;
            var at = point.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var values = Series.Resolution == HistoryResolution.Raw
                ? FormattableString.Invariant($"{point.Average:R},,,")
                : FormattableString.Invariant($",{point.Average:R},{point.Min:R},{point.Max:R}");
            var line = FormattableString.Invariant($"\r\nchart.v1,{at},{level},{(AfterGap(i) ? 1 : 0)},{point.Count},{values}");
            bytes += Encoding.UTF8.GetByteCount(line);
            if (bytes > 2 * 1024 * 1024) return null;
            csv.Append(line);
        }
        return csv.ToString();
    }

    internal static int? LongestIntervalIndex(HistoryMetric metric, HistorySessionSeries? selection)
    {
        if (selection is null || metric.IsLegacy || metric.MetricId.Value != "game.frametime.display.interval.max" ||
            metric.Kind != MetricValueKind.Double || metric.Source != "PresentMon" || metric.Unit != "ms" ||
            metric.WindowDuration != TimeSpan.FromSeconds(1)) return null;

        // The store returns retained Fresh points in time order. Overlapping windows
        // can report the same interval; navigate to the first, never count events.
        var points = selection.Series.Points;
        int? longest = null;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point.At < selection.From || point.At >= selection.ToExclusive || point.Count < 1 ||
                !double.IsFinite(point.Max) || point.Max <= 0) continue;
            if (longest is null || point.Max > points[longest.Value].Max) longest = i;
        }
        return longest;
    }

    internal int? MatchPinnedTime(DateTimeOffset time)
    {
        var points = Series.Points;
        if (Series.Resolution != HistoryResolution.Raw || points.Count == 0) return null;
        var next = FirstAtOrAfter(time);
        if (points[next].At == time) return next;
        if (next == 0 || points[next].At < time || AfterGap(next)) return null;
        var before = time - points[next - 1].At;
        var after = points[next].At - time;
        if (before <= after) return before <= PinnedTimeSkewLimit ? next - 1 : null;
        return after <= PinnedTimeSkewLimit ? next : null;
    }

    internal string DescribePinnedTime(DateTimeOffset time, string? unit)
    {
        if (Series.Resolution != HistoryResolution.Raw) return "Only bucket summaries are available in this chart.";
        if (MatchPinnedTime(time) is not int index) return "No nearby reading in an uninterrupted stretch (±1 s).";
        var point = Series.Points[index];
        var offset = (point.At - time).TotalMilliseconds;
        var suffix = string.IsNullOrEmpty(unit) ? "(unit unknown)" : unit;
        var match = offset == 0 ? "Same stored timestamp" : $"Nearby reading ({offset:+0;-0} ms)";
        return $"{Format(point.Average)} {suffix} · {match}";
    }

    internal int Nearest(DateTimeOffset time)
    {
        var points = Series.Points;
        var next = FirstAtOrAfter(time);
        return next > 0 && time - points[next - 1].At < points[next].At - time ? next - 1 : next;
    }

    private int FirstAtOrAfter(DateTimeOffset time)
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
        return low;
    }
}
