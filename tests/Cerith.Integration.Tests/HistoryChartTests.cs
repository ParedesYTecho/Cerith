using System;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class HistoryChartTests
{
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
