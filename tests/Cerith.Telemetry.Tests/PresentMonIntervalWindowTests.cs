#nullable enable

using System;
using Cerith.Core;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class PresentMonIntervalWindowTests
{
    [TestMethod]
    public void MixedDroppedRowsDoNotTurnFiftyHertzDisplayIntervalsIntoSeventyFive()
    {
        var window = Create();
        window.BeginPoll(1000, overflow: false);
        Observe(window, 1000);
        AssertUnavailable(window, 1000);

        window.BeginPoll(2000, overflow: false);
        for (var screen = 1020; screen <= 2000; screen += 20)
        {
            if (screen % 40 == 0)
                window.Observe(1, (ulong)(screen - 15), 1, double.NaN, double.NaN);
            Observe(window, screen);
        }

        AssertFresh(window, 2000, 50, 20);
    }

    [TestMethod]
    public void MaximumKeepsTheWholeCrossingIntervalUntilItsEndLeavesTheWindow()
    {
        var window = Create();
        window.BeginPoll(2000, overflow: false);
        Observe(window, 1000);
        window.Observe(1, 1030, 1, double.NaN, 0);
        window.Observe(1, 1070, 0, 10, 80);
        for (var screen = 1100; screen <= 2000; screen += 20) Observe(window, screen);

        AssertFresh(window, 2000, 47, 1000d / 47, maximum: 80);
        window.BeginPoll(2060, overflow: false);
        for (var screen = 2020; screen <= 2060; screen += 20) Observe(window, screen);
        AssertFresh(window, 2060, 1000d / 21.2, 21.2, maximum: 80);
        // The entire 1000..1080 crossing interval is included; the nominal left edge is 1060.
        Assert.AreEqual(new PresentMonDisplayBounds(1000, 2060), window.Read(2067).Bounds!.Value);

        window.BeginPoll(2080, overflow: false);
        Observe(window, 2080);
        AssertFresh(window, 2080, 50, 20);
        Assert.AreEqual(new PresentMonDisplayBounds(1080, 2080), window.Read(2087).Bounds!.Value);
    }

    [TestMethod]
    public void DistinctDisplaysOfOnePresentSurviveABatchBoundary()
    {
        var window = Create();
        window.BeginPoll(1470, overflow: false);
        for (var screen = 1000; screen <= 1460; screen += 20) Observe(window, screen);
        window.Observe(1, 1450, 0, 20, 10);

        window.BeginPoll(2000, overflow: false);
        window.Observe(1, 1450, 0, 30, 10);
        for (var screen = 1500; screen <= 2000; screen += 20) Observe(window, screen);

        AssertFresh(window, 2000, 51, 1000d / 51);
    }

    [TestMethod]
    public void LatencyContinuityRejectsMissingDisplayBeforeRestoringAWholeWindow()
    {
        var window = Create();
        Populate(window, 1000, 1);
        AssertFresh(window, 2000, 50, 20);

        window.BeginPoll(2040, overflow: false);
        Observe(window, 2040);
        AssertUnavailable(window, 2040);

        Populate(window, 2060, 1);
        AssertFresh(window, 3060, 50, 20);
    }

    [TestMethod]
    public void ANewOrAmbiguousSwapChainCannotInheritOldIntervals()
    {
        var window = Create();
        Populate(window, 1000, 1);
        AssertFresh(window, 2000, 50, 20);

        window.BeginPoll(2040, overflow: false);
        Observe(window, 2020, chain: 2);
        Observe(window, 2040, chain: 1);
        AssertUnavailable(window, 2040, "multiple_swap_chains");

        window.BeginPoll(2100, overflow: false);
        Observe(window, 2100, chain: 2);
        AssertUnavailable(window, 2100);

        Populate(window, 2120, 2);
        AssertFresh(window, 3120, 50, 20);
    }

    [TestMethod]
    public void OverflowAndStalenessNeverRepeatAnEarlierNumber()
    {
        var window = Create();
        Populate(window, 1000, 1);
        AssertFresh(window, 2000, 50, 20);

        window.BeginPoll(2020, overflow: false);
        AssertUnavailable(window, 2020);

        window.BeginPoll(2040, overflow: true);
        Observe(window, 2040);
        AssertUnavailable(window, 2040);

        Populate(window, 2060, 1);
        AssertFresh(window, 3060, 50, 20);
        window.BeginPoll(7000, overflow: false);
        Observe(window, 7000);
        AssertUnavailable(window, 7000);
    }

    [TestMethod]
    [DataRow(0, 2010, 10d, 20d, 0)]
    [DataRow(1, 2040, 10d, 20d, 0)]
    [DataRow(1, 1980, 10d, 20d, 0)]
    [DataRow(1, 2010, double.NaN, 20d, 0)]
    [DataRow(1, 2010, -10d, 20d, 0)]
    [DataRow(1, 2010, 10d, double.NaN, 0)]
    [DataRow(1, 2010, 10d, 0d, 0)]
    [DataRow(1, 2010, 10d, 20d, 2)]
    public void InvalidInputCannotPublishAnOldOrPartialWindow(
        int chain, int present, double delay, double interval, int dropped)
    {
        var window = Create();
        Populate(window, 1000, 1);
        window.BeginPoll(2020, overflow: false);
        window.Observe((ulong)chain, (ulong)present, (byte)dropped, delay, interval);
        AssertUnavailable(window, 2020);
    }

    [TestMethod]
    public void AnOverfilledBufferCannotBeMistakenForFullCoverage()
    {
        var window = new PresentMonIntervalWindow(1000, 3);
        Populate(window, 1000, 1);
        AssertUnavailable(window, 2000);
    }

    [TestMethod]
    public void CollapsedDisplayWithSameStampDoesNotPoisonTheWindowOrRefreshItsAge()
    {
        var window = Create();
        Populate(window, 1000, 1);
        window.Observe(1, 1995, 0, 5, double.NaN); // Same screen QPC, different present.
        AssertFresh(window, 2100, 50, 20);
        Assert.AreEqual(TimeSpan.FromMilliseconds(100), window.Read(2100).Age!.Value);

        window.BeginPoll(2020, overflow: false);
        window.Observe(1, 2000, 0, 20, double.NaN); // New screen QPC without usable delta.
        Observe(window, 2020);
        AssertUnavailable(window, 2020);
    }

    [TestMethod]
    public void QueueAndPollLatencyCannotRestampAgedEventsAsFresh()
    {
        var window = Create();
        window.BeginPoll(3900, overflow: false);
        for (var screen = 2000; screen <= 3000; screen += 20) Observe(window, screen);

        AssertUnavailable(window, 3900);
        Populate(window, 4020, 1);
        AssertFresh(window, 5770, 50, 20);
        Assert.AreEqual(TimeSpan.FromMilliseconds(750), window.Read(5770).Age!.Value);
        AssertUnavailable(window, 5771);
    }

    [TestMethod]
    public void FrameLayoutRejectsWrongDropFlagSizeAliasingAndTruncatedRows()
    {
        PresentMonCapture.QueryElement[] rows =
        [
            new() { DataOffset = 0, DataSize = 8 },
            new() { DataOffset = 8, DataSize = 8 },
            new() { DataOffset = 16, DataSize = 8 },
            new() { DataOffset = 24, DataSize = 8 },
            new() { DataOffset = 32, DataSize = 1 }
        ];
        Assert.IsTrue(PresentMonCapture.ValidFrameLayout(rows, 48));
        Assert.IsTrue(PresentMonCapture.ValidFrameLayout(rows[..2], 16));
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 40));
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 32));
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 1));
        rows[4].DataSize = 8;
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 48));
        rows[4].DataSize = 1;
        rows[4].DataOffset = 31;
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 48));
        rows[4].DataOffset = ulong.MaxValue;
        Assert.IsFalse(PresentMonCapture.ValidFrameLayout(rows, 48));
    }

    private static PresentMonIntervalWindow Create() => new(1000, 4096);

    private static void Populate(PresentMonIntervalWindow window, int start, ulong chain)
    {
        window.BeginPoll(start + 1000, overflow: false);
        for (var screen = start; screen <= start + 1000; screen += 20) Observe(window, screen, chain);
    }

    private static void Observe(PresentMonIntervalWindow window, int screen, ulong chain = 1) =>
        window.Observe(chain, (ulong)(screen - 10), 0, 10, 20);

    private static void AssertFresh(PresentMonIntervalWindow window, long now, double rate, double mean, double maximum = 20)
    {
        var result = window.Read(now);
        Assert.AreEqual(MetricState.Fresh, result.State);
        Assert.AreEqual(rate, result.Rate!.Value, 0.000001);
        Assert.AreEqual(mean, result.Mean!.Value, 0.000001);
        Assert.AreEqual(maximum, result.Maximum!.Value, 0.000001);
        Assert.IsNull(result.Code);
    }

    private static void AssertUnavailable(PresentMonIntervalWindow window, long now,
        string code = PresentMonIntervalWindow.Unverified)
    {
        var result = window.Read(now);
        Assert.AreEqual(MetricState.Unavailable, result.State);
        Assert.IsNull(result.Rate);
        Assert.IsNull(result.Mean);
        Assert.IsNull(result.Maximum);
        Assert.IsNull(result.Age);
        Assert.IsNull(result.Bounds);
        Assert.AreEqual(code, result.Code);
    }
}
