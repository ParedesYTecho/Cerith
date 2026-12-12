using System;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class HistoryChartTests
{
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
    public void BreaksAtMissingStatesAndLongRawSilence()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(start, 1, 1, 1), new(start.AddSeconds(1), 2, 2, 2, BreakBefore: true),
            new(start.AddSeconds(2), 3, 3, 3), new(start.AddMinutes(1), 4, 4, 4)
        ]));
        Assert.AreEqual(3, chart.Segments.Count);
        Assert.AreEqual(1..3, chart.Segments[1]);
    }
}
