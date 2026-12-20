#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.Core.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Core.Tests;

[TestClass]
public sealed class HistorySessionSelectionTests
{
    private static readonly MetricId Fps = new("game.fps.display");
    private static readonly DateTimeOffset T0 = new(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
    private string _dir = "";
    private string PathName => Path.Combine(_dir, "history.db");

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("cerith-selection-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_dir, recursive: true);

    private static MetricSnapshot App(string name, double seconds) =>
        new(HistoryStore.SessionMetric, MetricValue.From(name), T0.AddSeconds(seconds), MetricState.Fresh, MetricConfidence.Measured);

    private static MetricSnapshot Frame(double value, double seconds) =>
        new(Fps, MetricValue.From(value), T0.AddSeconds(seconds), MetricState.Fresh, MetricConfidence.Measured);

    private static MetricSnapshot Stop(double seconds) =>
        new(HistoryStore.SessionMetric, null, T0.AddSeconds(seconds), MetricState.Stopped, MetricConfidence.Unknown);

    [TestMethod]
    public void RecentListIsBoundedAndSelectionSurvivesReorderingButNotIdentityReuse()
    {
        using var writer = HistoryStore.OpenWriter(PathName);
        for (var i = 0; i < 80; i++)
            writer.Append([App("same", i * 10), Frame(i, i * 10), Stop(i * 10 + 3)]);
        using var reader = HistoryStore.OpenReader(PathName);
        var games = reader.ReadRecentSessions(T0, T0.AddHours(1), 5);
        Assert.AreEqual(5, games.Count);
        Assert.AreEqual(T0.AddSeconds(790), games[0].Start);
        Assert.AreEqual(T0.AddSeconds(750), games[^1].Start);
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadRecentSessions(T0, T0.AddHours(1), -1));
        var metric = reader.ReadCatalog(numericOnly: true).Single();
        writer.Append([App("same", 810), Frame(900, 810)]);
        var selected = reader.ReadSessionSeries(games[0], metric, T0, T0.AddHours(1));
        Assert.IsNotNull(selected);
        Assert.AreEqual(79d, selected.Series.Points.Single().Average);
        Assert.IsNull(reader.ReadSessionSeries(games[0] with { Start = T0 }, metric, T0, T0.AddHours(1)));
        Assert.IsNull(reader.ReadSessionSeries(games[0] with { Label = "other" }, metric, T0, T0.AddHours(1)));
        Assert.IsNull(reader.ReadSessionSeries(games[0], metric, T0, T0.AddSeconds(790)));
    }

    [TestMethod]
    public void FirstConfirmedFrameAndGapAreKeptWithoutIncludingTheNextTarget()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([Frame(999, 0), App("one", 1), Frame(60, 1),
            new MetricSnapshot(Fps, null, T0.AddSeconds(1.5), MetricState.Unavailable, MetricConfidence.Unknown),
            Frame(75, 2), App("two", 3), Frame(120, 3)]);
        var games = store.ReadRecentSessions(T0, T0.AddHours(1), 5);
        var metric = store.ReadCatalog(numericOnly: true).Single();
        var report = store.ReadSessionSeries(games[1], metric, T0, T0.AddHours(1));
        Assert.IsNotNull(report);
        Assert.AreEqual(T0.AddSeconds(1), report.From);
        Assert.AreEqual(T0.AddSeconds(3), report.ToExclusive);
        Assert.AreEqual(HistoryResolution.Raw, report.Series.Resolution);
        CollectionAssert.AreEqual(new[] { 60d, 75d }, report.Series.Points.Select(p => p.Average).ToArray());
        Assert.IsTrue(report.Series.Points.Last().BreakBefore);
        Assert.AreEqual(120d, store.ReadSessionSeries(games[0], metric, T0,
            T0.AddHours(1))!.Series.Points.Single().Average);
    }

    [TestMethod]
    public void AnExplicitStopDoesNotIncludeAnUnrelatedSampleAtTheSameTimestamp()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("game", 1), Frame(55, 1), Stop(2), Frame(999, 2)]);
        var game = store.ReadRecentSessions(T0, T0.AddMinutes(1), 5).Single();
        var report = store.ReadSessionSeries(game, store.ReadCatalog(numericOnly: true).Single(),
            T0, T0.AddMinutes(1));
        Assert.IsNotNull(report);
        Assert.AreEqual(T0.AddSeconds(2), report.ToExclusive);
        Assert.AreEqual(55d, report.Series.Points.Single().Average);
    }

    [TestMethod]
    public void OpenAndRecoveredSessionsEndAtTheLastObservationNotNow()
    {
        HistorySessionHeader game;
        HistoryMetric metric;
        using (var writer = HistoryStore.OpenWriter(PathName))
        {
            writer.Append([App("one", 1), Frame(55, 1)]);
            game = writer.ReadRecentSessions(T0, T0.AddHours(1), 5).Single();
            Assert.IsTrue(game.IsOpen);
            metric = writer.ReadCatalog(numericOnly: true).Single();
            writer.Append([Frame(70, 5)]);
            var result = writer.ReadSessionSeries(game, metric, T0.AddSeconds(3), T0.AddHours(1));
            Assert.IsNotNull(result);
            Assert.AreEqual(T0.AddSeconds(3), result.From);
            Assert.AreEqual(T0.AddSeconds(5).AddMilliseconds(1), result.ToExclusive);
            Assert.AreEqual(70d, result.Series.Points.Single().Average);
        }
        using var reader = HistoryStore.OpenReader(PathName);
        var recovered = reader.ReadSessionSeries(game, metric, T0, T0.AddHours(1));
        Assert.IsNotNull(recovered);
        Assert.IsFalse(recovered.Session.IsOpen);
        Assert.AreEqual(70d, recovered.Series.Points.Last().Average);
        Assert.AreEqual(0, reader.ReadRecentSessions(T0.AddSeconds(6), T0.AddHours(1), 5).Count);
    }

    [TestMethod]
    public void ConflictingWallClockIntervalsDoNotMixGames()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("one", 1), Frame(60, 2), Stop(9), App("two", 3), Frame(90, 4), Stop(6)]);
        var metric = store.ReadCatalog(numericOnly: true).Single();
        var games = store.ReadRecentSessions(T0, T0.AddMinutes(1), 5);
        Assert.AreEqual(2, games.Count);
        foreach (var header in games)
            Assert.IsNull(store.ReadSessionSeries(header, metric, T0, T0.AddMinutes(1)));
    }

    [TestMethod]
    public void ClockRollbackBeforeHandoffCannotReassignRetainedFramesToTheNewTarget()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("one", 1), Frame(60, 1), App("one", 8), Frame(70, 8),
            App("two", 3), Frame(90, 3), Stop(9)]);
        var metric = store.ReadCatalog(numericOnly: true).Single();
        var games = store.ReadRecentSessions(T0, T0.AddMinutes(1), 5);
        Assert.AreEqual("two", games[0].Label);
        Assert.IsNull(store.ReadSessionSeries(games[0], metric, T0, T0.AddMinutes(1)));
        Assert.AreEqual(60d, store.ReadSessionSeries(games[1], metric, T0, T0.AddMinutes(1))!.Series.Points.Single().Average);
    }

    [TestMethod]
    public void RecoveredEndpointDoesNotBecomeAnotherGamesFirstFrameAfterClockRollback()
    {
        using (var first = HistoryStore.OpenWriter(PathName))
            first.Append([App("before", 10), Frame(60, 12), Frame(75, 15)]);
        using var second = HistoryStore.OpenWriter(PathName);
        second.Append([App("after", 5), Frame(120, 20), Stop(21)]);
        var metric = second.ReadCatalog(numericOnly: true).Single();
        var after = second.ReadRecentSessions(T0, T0.AddMinutes(1), 5).Single(game => game.Label == "after");

        // The last sample of the recovered game is at the inclusive left edge of the user's range.
        var clipped = second.ReadSessionSeries(after, metric, T0.AddSeconds(15), T0.AddMinutes(1));
        Assert.IsNotNull(clipped);
        Assert.AreEqual(T0.AddSeconds(15).AddMilliseconds(1), clipped.From);
        Assert.AreEqual(120d, clipped.Series.Points.Single().Average);
        Assert.IsNull(second.ReadSessionSeries(after, metric, T0.AddSeconds(15), T0.AddSeconds(15).AddMilliseconds(1)));
        var clear = second.ReadSessionSeries(after, metric, T0.AddSeconds(15).AddMilliseconds(1), T0.AddMinutes(1));
        Assert.IsNotNull(clear);
        Assert.AreEqual(120d, clear.Series.Points.Single().Average);
    }

    [TestMethod]
    public void PrunedMinuteContainingTheRecoveredEndpointIsNotAssignedToTheOtherGame()
    {
        using (var first = HistoryStore.OpenWriter(PathName))
            first.Append([App("before", 10), Frame(30, 60)]);
        using var second = HistoryStore.OpenWriter(PathName);
        second.Append([App("after", 5), Frame(90, 70), Frame(120, 130), Stop(185)]);
        second.Maintain(T0.AddHours(15), HistoryRetention.Default);
        Assert.IsEmpty(second.ReadRaw(Fps, T0, T0.AddMinutes(4)));
        var after = second.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single(game => game.Label == "after");
        var report = second.ReadSessionSeries(after, second.ReadCatalog(numericOnly: true).Single(),
            T0.AddMinutes(1), T0.AddMinutes(3));

        Assert.IsNotNull(report);
        Assert.AreEqual(HistoryResolution.Minute, report.Series.Resolution);
        Assert.AreEqual(T0.AddMinutes(1).AddMilliseconds(1), report.From);
        Assert.AreEqual(120d, report.Series.Points.Single().Average);
        Assert.AreEqual(1L, report.Series.Points.Single().Count);
    }

    [TestMethod]
    public void PrunedDetailUsesWholeRetainedMinutesWithinTheRequestedOffsetsOnly()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("one", 0), Frame(999, 0), Frame(45, 70), Frame(75, 80), Frame(999, 121), Stop(150)]);
        store.Maintain(T0.AddHours(15), HistoryRetention.Default);
        var game = store.ReadRecentSessions(T0, T0.AddHours(1), 5).Single();
        var result = store.ReadSessionSeries(game, store.ReadCatalog(numericOnly: true).Single(),
            T0.AddMinutes(1).ToOffset(TimeSpan.FromHours(2)), T0.AddMinutes(2).ToOffset(TimeSpan.FromHours(1)));
        Assert.IsNotNull(result);
        Assert.AreEqual(HistoryResolution.Minute, result.Series.Resolution);
        Assert.AreEqual(60d, result.Series.Points.Single().Average);
        Assert.AreEqual(2L, result.Series.Points.Single().Count);
    }
}
