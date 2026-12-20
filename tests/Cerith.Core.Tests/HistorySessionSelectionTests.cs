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
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void ValueAlreadyAtNewGamesStartDoesNotFollowTheNewGame(bool restart, bool prune)
    {
        if (restart)
        {
            using var previous = HistoryStore.OpenWriter(PathName);
            previous.Append([App("before", 10), Frame(44, 60)]);
        }
        using (var writer = HistoryStore.OpenWriter(PathName))
        {
            if (!restart) writer.Append([App("before", 10), Frame(44, 60)]);
            writer.Append([App("after", 60), Frame(120, 60), Frame(120, 75), Frame(135, 130), Stop(185)]);
            if (prune) writer.Maintain(T0.AddHours(15), HistoryRetention.Default);
        }
        using var store = HistoryStore.OpenReader(PathName);
        var game = store.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single(g => g.Label == "after");
        var report = store.ReadSessionSeries(game, store.ReadCatalog(numericOnly: true).Single(), T0, T0.AddMinutes(3));

        Assert.IsNotNull(report);
        Assert.AreEqual(T0.AddMinutes(1).AddMilliseconds(1), report.From);
        CollectionAssert.AreEqual(prune ? new[] { 135d } : new[] { 120d, 135d },
            report.Series.Points.Select(p => p.Average).ToArray());
    }

    [TestMethod]
    [DataRow(1)]  // raw expired, minute retained
    [DataRow(92)] // only the previous game's hour remains
    public void PriorRollupIsStillAmbiguousWhenTheNewSessionBeginsAfterDetailExpired(int days)
    {
        using (var first = HistoryStore.OpenWriter(PathName))
            first.Append([App("before", 5), Frame(44, 3600)]);
        using var store = HistoryStore.OpenWriter(PathName);
        store.Maintain(T0.AddDays(days), HistoryRetention.Default);
        Assert.IsEmpty(store.ReadRaw(Fps, T0, T0.AddHours(2)));
        store.Append([App("after", 3600), Frame(120, 7201), Stop(10801)]);
        var game = store.ReadRecentSessions(T0, T0.AddHours(4), 5).Single(g => g.Label == "after");
        var report = store.ReadSessionSeries(game, store.ReadCatalog(numericOnly: true).Single(), T0, T0.AddHours(3));

        Assert.IsNotNull(report);
        Assert.AreEqual(T0.AddHours(1).AddMilliseconds(1), report.From);
        Assert.AreEqual(120d, report.Series.Points.Single().Average);
    }

    [TestMethod]
    public void RecordingAnAmbiguousStartIsAtomicScopedAndPrunedWithItsSession()
    {
        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("before", 10), Frame(44, 60)]);
        using var connection = new SqliteHandle(PathName, readOnly: false, busyMilliseconds: 500);
        connection.Execute("""
            CREATE TRIGGER reject_marker BEFORE INSERT ON meta WHEN NEW.key GLOB 'session_edge_v2/*'
            BEGIN SELECT RAISE(FAIL,'fixture'); END
            """);
        Assert.ThrowsExactly<IOException>(() => store.Append([App("after", 60)]));
        Assert.AreEqual("before", store.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single().Label);
        Assert.AreEqual(0L, connection.ScalarInt64("SELECT count(*) FROM meta WHERE key GLOB 'session_edge_v2/*'"));
        connection.Execute("DROP TRIGGER reject_marker");

        var temperature = new MetricId("cpu.test.temperature");
        store.Append([App("after", 60), Frame(90, 75), new MetricSnapshot(temperature, MetricValue.From(47d),
            T0.AddMinutes(1), MetricState.Fresh, MetricConfidence.Measured), Stop(95)]);
        var game = store.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single(g => g.Label == "after");
        var catalog = store.ReadCatalog(numericOnly: true);
        Assert.AreEqual(2, catalog.Count);
        var unaffected = store.ReadSessionSeries(game, catalog.Single(m => m.MetricId == temperature), T0, T0.AddMinutes(2));
        Assert.IsNotNull(unaffected);
        Assert.AreEqual(T0.AddMinutes(1), unaffected.From);
        Assert.AreEqual(47d, unaffected.Series.Points.Single().Average);
        Assert.AreEqual(1L, connection.ScalarInt64("SELECT count(*) FROM meta WHERE key GLOB 'session_edge_v2/*'"));
        Assert.AreEqual(5L, connection.ScalarInt64("PRAGMA user_version"));

        store.Maintain(T0.AddDays(735), HistoryRetention.Default);
        Assert.IsEmpty(store.ReadRecentSessions(T0, T0.AddMinutes(4), 5));
        Assert.AreEqual(0L, connection.ScalarInt64("SELECT count(*) FROM meta WHERE key GLOB 'session_edge_v2/*'"));
    }

    [TestMethod]
    public void APreMarkerV5PruneCannotTransferTheMarkerToAReusedSession()
    {
        using (var first = HistoryStore.OpenWriter(PathName))
            first.Append([App("before", 10), Frame(44, 60)]);

        long oldId;
        using (var writer = HistoryStore.OpenWriter(PathName))
        {
            writer.Append([App("after", 60), Frame(120, 60), Frame(90, 75), Frame(135, 130), Stop(185)]);
            var after = writer.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single(game => game.Label == "after");
            oldId = after.Id;
            var original = writer.ReadSessionSeries(after, writer.ReadCatalog(numericOnly: true).Single(),
                T0, T0.AddMinutes(3));
            Assert.IsNotNull(original);
            CollectionAssert.AreEqual(new[] { 90d, 135d }, original.Series.Points.Select(p => p.Average).ToArray());
        }

        // Older v5 pruning deletes rows but has no knowledge of the optional metadata keys.
        // Leave the catalog as Maintain does, so the reused game also sees the original series id.
        using (var old = new SqliteHandle(PathName, readOnly: false, busyMilliseconds: 500))
        {
            old.Execute("BEGIN IMMEDIATE");
            old.Execute("DELETE FROM sample");
            old.Execute("DELETE FROM rollup");
            old.Execute("DELETE FROM session_stat");
            old.Execute("DELETE FROM session");
            old.Execute("COMMIT");
        }

        using var store = HistoryStore.OpenWriter(PathName);
        store.Append([App("padding", 10), Stop(50), App("after", 60), Frame(101, 60), Frame(135, 130), Stop(185)]);
        var reused = store.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single(game => game.Label == "after");
        Assert.AreEqual(oldId, reused.Id);
        Assert.AreEqual(T0.AddSeconds(60), reused.Start);
        var report = store.ReadSessionSeries(reused, store.ReadCatalog(numericOnly: true).Single(), T0, T0.AddMinutes(3));
        Assert.IsNotNull(report);
        Assert.AreEqual(reused.Start, report.From);
        CollectionAssert.AreEqual(new[] { 101d, 135d }, report.Series.Points.Select(p => p.Average).ToArray());
    }

    [TestMethod]
    public void MarkerWrittenWithoutDatabaseLifetimeGuardIsNotTrustedByANewReader()
    {
        using (var writer = HistoryStore.OpenWriter(PathName))
            writer.Append([App("unique", 60), Frame(101, 60), Stop(185)]);

        using (var database = new SqliteHandle(PathName, readOnly: false, busyMilliseconds: 500))
        {
            database.Execute("DROP TRIGGER IF EXISTS session_edge_v2_delete");
            var metric = database.ScalarInt64("SELECT id FROM metric WHERE name='game.fps.display'")!.Value;
            var session = database.ScalarInt64("SELECT id FROM session")!.Value;
            database.Execute(FormattableString.Invariant(
                $"INSERT INTO meta VALUES('session_edge/{session}/{T0.AddSeconds(60).ToUnixTimeMilliseconds()}/{metric}',{session})"));
        }

        // A reader can inspect a v5 database before any upgraded writer opens it.
        using var store = HistoryStore.OpenReader(PathName);
        var game = store.ReadRecentSessions(T0, T0.AddMinutes(4), 5).Single();
        var report = store.ReadSessionSeries(game, store.ReadCatalog(numericOnly: true).Single(), T0, T0.AddMinutes(3));
        Assert.IsNotNull(report);
        Assert.AreEqual(101d, report.Series.Points.Single().Average);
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
