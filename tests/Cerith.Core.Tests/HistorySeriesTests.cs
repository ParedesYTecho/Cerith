#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Core.Tests;

[TestClass]
public sealed class HistorySeriesTests
{
    private static readonly MetricId Cpu = new("cpu.total.usage");
    private static readonly DateTimeOffset T0 = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("cerith-series-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { Assert.Inconclusive("Temp history files still locked."); }
    }

    private string DbPath => Path.Combine(_dir, "history.db");

    private static MetricSnapshot Fresh(double value, DateTimeOffset at) =>
        new(Cpu, MetricValue.From(value), at, MetricState.Fresh, MetricConfidence.Measured);

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void DelayedGapsOnOppositeSidesOfAReadingStaySeparate(bool reopen, bool newestFirst)
    {
        var first = new[] { Fresh(10, T0), Fresh(20, T0.AddMinutes(2)) };
        if (reopen)
        {
            using var previous = HistoryStore.OpenWriter(DbPath);
            previous.Append(first);
        }

        using var store = HistoryStore.OpenWriter(DbPath);
        if (!reopen) store.Append(first);
        MetricSnapshot Missing(int minute) =>
            new(Cpu, null, T0.AddMinutes(minute), MetricState.Unavailable, MetricConfidence.Unknown);
        store.Append([Missing(newestFirst ? 3 : 1)]);
        store.Append([Missing(newestFirst ? 1 : 3), Missing(4), Fresh(30, T0.AddMinutes(5))]);

        using var reader = HistoryStore.OpenReader(DbPath);
        var rows = reader.ReadRaw(Cpu, T0, T0.AddMinutes(6));
        CollectionAssert.AreEqual(new[] { 1, 3 },
            rows.Where(r => r.State == MetricState.Unavailable).Select(r => r.At.Minute).ToArray());
        var raw = reader.ReadSeries(Cpu, T0, T0.AddMinutes(6));
        CollectionAssert.AreEqual(new[] { false, true, true }, raw.Points.Select(p => p.BreakBefore).ToArray());

        store.Maintain(T0.AddHours(1), HistoryRetention.Default);
        var minutes = reader.ReadSeries(Cpu, T0, T0.AddHours(3));
        Assert.AreEqual(HistoryResolution.Minute, minutes.Resolution);
        CollectionAssert.AreEqual(new[] { false, true, true }, minutes.Points.Select(p => p.BreakBefore).ToArray());
        CollectionAssert.AreEqual(new[] { 10d, 20d, 30d }, minutes.Points.Select(p => p.Average).ToArray());
    }

    [TestMethod]
    public void ShortRangesUseRawFreshPointsAndSkipGaps()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(10, T0),
            new MetricSnapshot(Cpu, null, T0.AddSeconds(1), MetricState.Unavailable, MetricConfidence.Unknown),
            Fresh(30, T0.AddSeconds(2))
        ]);

        var series = store.ReadSeries(Cpu, T0, T0.AddHours(1));

        Assert.AreEqual(HistoryResolution.Raw, series.Resolution);
        Assert.IsTrue(series.Points.Last().BreakBefore);
        CollectionAssert.AreEqual(new[] { 10.0, 30.0 }, series.Points.Select(p => p.Average).ToArray());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void AggregateBreaksAtRetainedRecoveryWithoutChangingFreshStatistics(bool hours, bool maintained)
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var width = hours ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
        var boundary = T0 + width;
        store.Append([
            Fresh(10, T0),
            new MetricSnapshot(Cpu, MetricValue.From(99d), boundary.AddSeconds(-1), MetricState.Stale, MetricConfidence.Measured),
            Fresh(20, boundary.AddSeconds(1)), Fresh(30, boundary.AddSeconds(2)), Fresh(40, boundary + width)
        ]);
        if (maintained) store.Maintain(T0.AddHours(5), HistoryRetention.Default);

        using var reader = HistoryStore.OpenReader(DbPath);
        var series = reader.ReadSeries(Cpu, T0, hours ? T0.AddDays(4) : T0.AddHours(3));
        Assert.AreEqual(hours ? HistoryResolution.Hour : HistoryResolution.Minute, series.Resolution);
        CollectionAssert.AreEqual(new[] { false, true, false }, series.Points.Select(p => p.BreakBefore).ToArray());
        CollectionAssert.AreEqual(new[] { 10d, 25d, 40d }, series.Points.Select(p => p.Average).ToArray());
        Assert.AreEqual((20d, 30d, 2L), (series.Points[1].Min, series.Points[1].Max, series.Points[1].Count));
    }

    [TestMethod]
    [DataRow("window")]
    [DataRow("owner")]
    [DataRow("source")]
    public void RetainedQuotaGapBelongsOnlyToItsSelectedSeriesAndTimeRange(string distinction)
    {
        var id = new MetricId("ai.codex.quota.primary.remaining");
        var owner = new MetricScope();
        var siblingOwner = distinction == "owner" ? new MetricScope() : owner;
        MetricSnapshot Quota(int seconds, double? value, bool sibling = false) => new(id,
            value is double number ? MetricValue.From(number) : null, T0.AddSeconds(seconds),
            value.HasValue ? MetricState.Fresh : MetricState.Unavailable,
            value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
            source: sibling && distinction == "source" ? "synthetic.alternate" : "Codex.Usage.ReadOnly.v1")
        {
            Scope = sibling ? siblingOwner : owner,
            WindowDuration = TimeSpan.FromHours(sibling && distinction == "window" ? 168 : 5)
        };

        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Quota(0, 60)]);
        var selected = store.ReadCatalog(numericOnly: true).Single().SeriesId;
        store.Append([
            Quota(0, 80, sibling: true), Quota(62, null),
            Quota(64, 78, sibling: true), Quota(65, 98), Quota(125, 97)
        ]);
        store.Maintain(T0.AddHours(4), HistoryRetention.Default);
        using var reader = HistoryStore.OpenReader(DbPath);
        var catalog = reader.ReadCatalog(numericOnly: true);
        var other = catalog.Single(m => m.SeriesId != selected);
        var end = T0.AddHours(3);

        var series = reader.ReadSeries(id, T0, end, selected);
        CollectionAssert.AreEqual(new[] { false, true, false }, series.Points.Select(p => p.BreakBefore).ToArray());
        var siblingSeries = reader.ReadSeries(id, T0, end, other.SeriesId);
        CollectionAssert.AreEqual(new[] { false, false }, siblingSeries.Points.Select(p => p.BreakBefore).ToArray());
        var clipped = reader.ReadSeries(id, T0.AddSeconds(63), end, selected);
        CollectionAssert.AreEqual(new[] { 98d, 97d }, clipped.Points.Select(p => p.Average).ToArray());
        Assert.IsFalse(clipped.Points.Any(p => p.BreakBefore));
    }

    [TestMethod]
    public void RecoveryRemainsVisibleAcrossPrunedPrefixButIsNotInventedAfterRawExpiry()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(10, T0),
            new MetricSnapshot(Cpu, null, T0.AddSeconds(45), MetricState.Error, MetricConfidence.Unknown,
                errorCode: "offline"),
            new MetricSnapshot(Cpu, null, T0.AddSeconds(50), MetricState.Unavailable, MetricConfidence.Unknown),
            Fresh(20, T0.AddSeconds(65))
        ]);
        store.Maintain(T0.AddHours(12).AddSeconds(30), HistoryRetention.Default);
        using var reader = HistoryStore.OpenReader(DbPath);
        var partial = reader.ReadSeries(Cpu, T0, T0.AddHours(1));
        Assert.AreEqual(HistoryResolution.Minute, partial.Resolution);
        Assert.IsTrue(partial.Points[1].BreakBefore);

        store.Maintain(T0.AddDays(1), HistoryRetention.Default);
        var aggregateOnly = reader.ReadSeries(Cpu, T0, T0.AddHours(1));
        CollectionAssert.AreEqual(new[] { 10d, 20d }, aggregateOnly.Points.Select(p => p.Average).ToArray());
        Assert.IsFalse(aggregateOnly.Points.Any(p => p.BreakBefore));
    }

    [TestMethod]
    public void ShortRangeUsesRetainedTierEvenWhenSomeRawSamplesRemain()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(10, T0), Fresh(30, T0.AddMinutes(40))]);
        store.Maintain(T0.AddHours(12.5), HistoryRetention.Default);
        using var reader = HistoryStore.OpenReader(DbPath);

        var minutes = reader.ReadSeries(Cpu, T0, T0.AddHours(1));
        Assert.AreEqual(HistoryResolution.Minute, minutes.Resolution);
        CollectionAssert.AreEqual(new[] { 10d, 30d }, minutes.Points.Select(p => p.Average).ToArray());

        store.Maintain(T0.AddDays(100), HistoryRetention.Default);
        var hours = reader.ReadSeries(Cpu, T0, T0.AddHours(1));
        Assert.AreEqual(HistoryResolution.Hour, hours.Resolution);
        Assert.AreEqual(20d, hours.Points.Single().Average);
        Assert.AreEqual(2L, hours.Points.Single().Count);
    }

    [TestMethod]
    public void PartialBucketsExcludeBothOutOfRangeValuesAfterMaintenance()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(900, T0), Fresh(20, T0.AddSeconds(40)), Fresh(30, T0.AddHours(3)), Fresh(999, T0.AddHours(3).AddSeconds(30))]);
        store.Maintain(T0.AddHours(4), HistoryRetention.Default);

        var series = store.ReadSeries(Cpu, T0.AddSeconds(30), T0.AddHours(3).AddSeconds(30));
        CollectionAssert.AreEqual(new[] { 20d, 30d }, series.Points.Select(p => p.Average).ToArray());
    }

    [TestMethod]
    public void MinuteSeriesCombinesRollupsWithTheNotYetRolledTail()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var now = T0.AddHours(10);
        store.Append([Fresh(10, T0.AddHours(5)), Fresh(30, T0.AddHours(5).AddSeconds(10)), Fresh(50, now.AddMinutes(-1))]);
        store.Maintain(now, HistoryRetention.Default);

        var series = store.ReadSeries(Cpu, T0, now);

        Assert.AreEqual(HistoryResolution.Minute, series.Resolution);
        Assert.AreEqual(2, series.Points.Count);
        Assert.AreEqual((10.0, 30.0, 20.0), (series.Points[0].Min, series.Points[0].Max, series.Points[0].Average));
        Assert.AreEqual(50.0, series.Points[1].Average, "tail inside the rollup delay comes from raw samples");
    }

    [TestMethod]
    public void HourSeriesAggregatesAcrossTiersAndNonNumericMetricsAreEmpty()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var now = T0.AddDays(10);
        store.Append([
            Fresh(10, T0.AddDays(1)), Fresh(20, T0.AddDays(1).AddMinutes(10)),
            new MetricSnapshot(new MetricId("game.session.application"), MetricValue.From("g"), now, MetricState.Fresh, MetricConfidence.Measured)
        ]);
        store.Maintain(now, new HistoryRetention(TimeSpan.FromHours(1), TimeSpan.FromDays(30), TimeSpan.FromDays(100)));

        var series = store.ReadSeries(Cpu, T0, now);

        Assert.AreEqual(HistoryResolution.Hour, series.Resolution);
        Assert.AreEqual(15.0, series.Points.Single().Average);
        Assert.AreEqual(0, store.ReadSeries(HistoryStore.SessionMetric, T0, now).Points.Count);
        Assert.AreEqual(Cpu, store.ReadMetrics(numericOnly: true).Single());
        CollectionAssert.AreEqual(new[] { "cpu.total.usage", "game.session.application" }, store.ReadMetrics().Select(m => m.Value).ToArray());
    }
}
