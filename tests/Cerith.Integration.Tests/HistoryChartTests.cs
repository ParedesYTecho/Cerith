using System;
using System.Globalization;
using System.Linq;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class HistoryChartTests
{
    [TestMethod]
    public void PreviewShowsOnlyTheFirstEightPointsInUtcWithInvariantNumbersAndExplicitGaps()
    {
        var before = new DateTimeOffset(2026, 10, 25, 2, 30, 0, 123, TimeSpan.FromHours(2));
        var chart = new HistoryChart(new(HistoryResolution.Raw, Enumerable.Range(0, 10)
            .Select(i => new HistorySeriesPoint(before.AddHours(i), -1.5, -1.5, -1.5)).ToArray()));
        var preview = chart.PreviewCsv(before, before.AddHours(10));
        Assert.IsNotNull(preview);
        var lines = preview.Value.Csv.Split("\r\n");
        Assert.AreEqual(8, preview.Value.Shown);
        Assert.AreEqual(9, lines.Length);
        Assert.AreEqual("schema,at_utc,level,after_gap,samples,value,mean,min,max", lines[0]);
        Assert.AreEqual("chart.v1,2026-10-25T00:30:00.123Z,raw,0,1,-1.5,,,", lines[1]);
        Assert.AreEqual("chart.v1,2026-10-25T01:30:00.123Z,raw,1,1,-1.5,,,", lines[2]);
        Assert.AreEqual("chart.v1,2026-10-25T07:30:00.123Z,raw,1,1,-1.5,,,", lines[^1]);
    }

    [TestMethod]
    public void PreviewDefinesBucketColumnsAndRejectsOutOfRangeOrInvalidData()
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddMinutes(2);
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(start, 1, 4, 2.5, 6), new(start.AddMinutes(1), 1, 1, 1)
        ]));
        var preview = chart.PreviewCsv(start, end);
        Assert.IsNotNull(preview);
        Assert.AreEqual(2, preview.Value.Shown);
        StringAssert.Contains(preview.Value.Csv, ",minute,0,6,,2.5,1,4\r\n");
        StringAssert.EndsWith(preview.Value.Csv, ",minute,0,1,,1,1,1");
        Assert.IsNull(chart.PreviewCsv(start.AddMilliseconds(1), end));
        Assert.IsNull(chart.PreviewCsv(start, start.AddMinutes(1)));

        var invalid = new HistoryChart(new(HistoryResolution.Hour, [
            new(start, 0, double.PositiveInfinity, 1)
        ]));
        Assert.IsNull(invalid.PreviewCsv(start, end));
    }

    [TestMethod]
    public void PreviewMatchesMillisecondStoreBoundsForPartialBuckets()
    {
        var cut = new DateTimeOffset(2026, 10, 25, 12, 1, 2, 123, TimeSpan.Zero);
        var from = cut.AddTicks(4567);
        var to = from.AddHours(6);
        var first = new HistoryChart(new(HistoryResolution.Minute, [new(cut, 1, 3, 2, 5)]));
        var preview = first.PreviewCsv(from, to);
        Assert.IsNotNull(preview);
        StringAssert.Contains(preview.Value.Csv, "2026-10-25T12:01:02.123Z,minute");
        Assert.IsNull(first.PreviewCsv(from.AddMilliseconds(1), to));

        var atEnd = new HistoryChart(new(HistoryResolution.Raw, [new(cut.AddHours(6), 7, 7, 7)]));
        Assert.IsNull(atEnd.PreviewCsv(from, to));
    }

    [TestMethod]
    public void UserNumberFormatsCannotInjectFormulaCellsIntoThePreview()
    {
        var original = CultureInfo.CurrentCulture;
        var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        custom.NumberFormat.NegativeSign = "=SYNTHETIC,";
        custom.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = custom;
            var start = DateTimeOffset.UnixEpoch;
            var chart = new HistoryChart(new(HistoryResolution.Hour, [
                new(start, -5, 1, -2.25, 4, BreakBefore: true)
            ]));
            var preview = chart.PreviewCsv(start, start.AddHours(1));
            Assert.IsNotNull(preview);
            Assert.AreEqual("chart.v1,1970-01-01T00:00:00.000Z,hour,1,4,,-2.25,-5,1", preview.Value.Csv.Split("\r\n")[1]);
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public void RepeatedLocalTimesKeepTheirDistinctOffsetsAndShowTheGap()
    {
        var before = new DateTimeOffset(2026, 10, 25, 0, 30, 0, 123, TimeSpan.Zero);
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(before, 42, 42, 42), new(before.AddHours(1), 55, 55, 55)
        ]));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var first = chart.DescribePoint(0, "FPS", zone);
        var second = chart.DescribePoint(1, "FPS", zone);
        StringAssert.Contains(first, "2026-10-25 02:30:00.123 UTC+02:00");
        StringAssert.Contains(second, "2026-10-25 02:30:00.123 UTC+01:00");
        StringAssert.Contains(first, "1/2");
        StringAssert.Contains(second, "2/2");
        StringAssert.Contains(first, "FPS");
        Assert.IsFalse(first.Contains("gap"));
        StringAssert.Contains(second, "after gap");
    }

    [TestMethod]
    public void BucketReadoutDistinguishesPointOrdinalFromSampleCountAndDoesNotInventAUnit()
    {
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(DateTimeOffset.UnixEpoch, 3, 10, 5, 37)
        ]));
        var readout = chart.DescribePoint(0, null, TimeZoneInfo.Utc);
        foreach (var label in new[] { "1/1", "minute", "mean 5", "min 3", "max 10", "37 samples", "unit unknown" })
            StringAssert.Contains(readout, label);

        var sparse = new HistoryChart(new(HistoryResolution.Hour, [
            new(DateTimeOffset.UnixEpoch, 40, 40, 40)
        ]));
        var single = sparse.DescribePoint(0, "ms", TimeZoneInfo.Utc);
        StringAssert.Contains(single, "hour");
        StringAssert.Contains(single, "ms");
        StringAssert.Contains(single, "1 sample");
        Assert.IsFalse(single.Contains("1 samples"));
    }

    [TestMethod]
    public void WeightsBySamplesPreservesExtremesAndSplitsMissingMinutes()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(start, 0, 40, 20, 3), new(start.AddMinutes(1), 60, 60, 60),
            new(start.AddMinutes(4), 40, 40, 40)
        ]));
        Assert.AreEqual(32d, chart.Mean, 0.0001);
        Assert.AreEqual((5L, 0d, 60d), (chart.Count, chart.Minimum, chart.Maximum));
        Assert.AreEqual(2, chart.Segments.Count);
        Assert.AreEqual(0..2, chart.Segments[0]);
        Assert.AreEqual(2..3, chart.Segments[1]);
        Assert.AreEqual(1, chart.Nearest(start.AddSeconds(50)));
        Assert.AreEqual(2, chart.Nearest(start.AddDays(1)));
    }

    [TestMethod]
    public void FirstReadingAfterAMissingStateReportsTheGapWithoutAnEmptySegment()
    {
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(DateTimeOffset.UnixEpoch, 4, 4, 4, BreakBefore: true)
        ]));

        StringAssert.Contains(chart.DescribePoint(0, "ms", TimeZoneInfo.Utc), "after gap");
        Assert.AreEqual(1, chart.Segments.Count);
        Assert.AreEqual(0..1, chart.Segments[0]);
    }

    [TestMethod]
    public void BreaksAtMissingStatesAndLongRawSilence()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(start, 1, 1, 1), new(start.AddSeconds(1), 2, 2, 2, BreakBefore: true),
            new(start.AddSeconds(2), 3, 3, 3), new(start.AddMinutes(1), 4, 4, 4)
        ]));
        Assert.AreEqual(3, chart.Segments.Count);
        Assert.AreEqual(1..3, chart.Segments[1]);
        StringAssert.Contains(chart.DescribePoint(1, "ms", TimeZoneInfo.Utc), "after gap");
        Assert.IsFalse(chart.DescribePoint(2, "ms", TimeZoneInfo.Utc).Contains("gap"));
    }
}
