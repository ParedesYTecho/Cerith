#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Core.Tests;

[TestClass]
public sealed class HistorySessionTests
{
    private static readonly MetricId Fps = new("game.fps.display");
    private static readonly MetricId Temp = new("gpu.0.temperature.core");
    private static readonly DateTimeOffset T0 = new(2026, 11, 14, 20, 0, 0, TimeSpan.Zero);
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("cerith-sessions-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { Assert.Inconclusive("Temp history files still locked."); }
    }

    private string DbPath => Path.Combine(_dir, "history.db");

    private static MetricSnapshot Fresh(MetricId id, MetricValue value, DateTimeOffset at) =>
        new(id, value, at, MetricState.Fresh, MetricConfidence.Measured);

    private static MetricSnapshot App(string name, DateTimeOffset at) => Fresh(HistoryStore.SessionMetric, MetricValue.From(name), at);

    private static MetricSnapshot AppStopped(DateTimeOffset at) =>
        new(HistoryStore.SessionMetric, null, at, MetricState.Stopped, MetricConfidence.Unknown);

    [TestMethod]
    public void SessionHeadersAndStatisticsShareOneSnapshotAcrossAConcurrentCommit()
    {
        using var writer = HistoryStore.OpenWriter(DbPath);
        // A clock correction puts the active session second in descending start order.
        writer.Append([App("first", T0.AddMinutes(2)), App("active", T0),
            Fresh(Fps, MetricValue.From(30d), T0.AddSeconds(1))]);
        using var reader = HistoryStore.OpenReader(DbPath);
        var end = T0.AddHours(1);
        using (var rows = reader.EnumerateSessions(T0, end).GetEnumerator())
        {
            Assert.IsTrue(rows.MoveNext());
            Assert.AreEqual("first", rows.Current.Label);
            writer.Append([Fresh(Fps, MetricValue.From(90d), T0.AddSeconds(2)), AppStopped(T0.AddSeconds(3))]);

            Assert.IsTrue(rows.MoveNext());
            Assert.AreEqual("active", rows.Current.Label);
            Assert.IsNull(rows.Current.End);
            Assert.AreEqual(1L, rows.Current.Stats.Single().Count);
        }

        var closed = reader.ReadSessions(T0, end).Single(s => s.Label == "active");
        Assert.AreEqual(T0.AddSeconds(3), closed.End);
        Assert.AreEqual(2L, closed.Stats.Single().Count);
    }

    [TestMethod]
    public void CompetingWriterCannotEndALiveSessionOrBlockReaders()
    {
        using (var writer = HistoryStore.OpenWriter(DbPath))
        {
            writer.Append([App("game", T0)]);
            using var reader = HistoryStore.OpenReader(DbPath);
            using var other = HistoryStore.OpenWriter(Path.Combine(_dir, "other.db"));
            Assert.Throws<IOException>(() => HistoryStore.OpenWriter(Path.Combine(_dir, ".", "history.db")).Dispose());
            Assert.IsNull(reader.ReadSessions(T0, T0.AddHours(1)).Single().End);
            writer.Append([Fresh(Fps, MetricValue.From(60d), T0.AddSeconds(5))]);
        }

        using var reopened = HistoryStore.OpenWriter(DbPath);
        Assert.AreEqual(T0.AddSeconds(5), reopened.ReadSessions(T0, T0.AddHours(1)).Single().End);
    }

    [TestMethod]
    public void FailedLegacyWriterProbeReleasesTheLeaseAndExistingReadersDoNotBlockRecovery()
    {
        using (HistoryStore.OpenWriter(DbPath)) { }
        using var reader = HistoryStore.OpenReader(DbPath);
        using (var legacy = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
            Assert.Throws<IOException>(() => HistoryStore.OpenWriter(DbPath).Dispose());

        using var writer = HistoryStore.OpenWriter(DbPath);
        writer.Append([App("game", T0)]);
        Assert.IsNull(reader.ReadSessions(T0, T0.AddHours(1)).Single().End);
    }

    [TestMethod]
    public void RecordsSessionBoundsAndStatisticsOnlyForValuesDuringTheSession()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(Fps, MetricValue.From(500.0), T0),
            App("game", T0.AddSeconds(10)),
            Fresh(Fps, MetricValue.From(60.0), T0.AddSeconds(11)),
            Fresh(Fps, MetricValue.From(100.0), T0.AddSeconds(12)),
            Fresh(Temp, MetricValue.From(70L), T0.AddSeconds(12)),
            App("game", T0.AddSeconds(13)),
            AppStopped(T0.AddSeconds(20)),
            Fresh(Fps, MetricValue.From(999.0), T0.AddSeconds(21))
        ]);

        var session = store.ReadSessions(T0, T0.AddHours(1)).Single();

        Assert.AreEqual("game", session.Label);
        Assert.AreEqual(T0.AddSeconds(10), session.Start);
        Assert.AreEqual(T0.AddSeconds(20), session.End);
        var fps = session.Stats.Single(s => s.MetricId == Fps);
        Assert.AreEqual((2L, 60.0, 100.0, 80.0), (fps.Count, fps.Min, fps.Max, fps.Average));
        Assert.AreEqual(70.0, session.Stats.Single(s => s.MetricId == Temp).Average);
    }

    [TestMethod]
    public void LateObservationPredatingTheGameRemainsRawButDoesNotSkewSessionStatistics()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var start = T0.AddSeconds(10);
        store.Append([App("game", start), Fresh(Fps, MetricValue.From(60d), start)]);
        store.Append([Fresh(Fps, MetricValue.From(1d), start.AddMilliseconds(-1)),
            Fresh(Fps, MetricValue.From(90d), start.AddSeconds(2)), AppStopped(start.AddSeconds(3))]);

        var to = start.AddMinutes(1);
        var raw = store.ReadRaw(Fps, T0, to);
        Assert.AreEqual(3, raw.Count);
        Assert.AreEqual(1d, raw[0].Value!.Value.AsDouble());

        var metric = store.ReadCatalog(numericOnly: true).Single();
        var session = store.ReadRecentSessions(T0, to, 1).Single();
        var series = store.ReadSessionSeries(session, metric, T0, to);
        Assert.IsNotNull(series);
        CollectionAssert.AreEqual(new[] { 60d, 90d }, series.Series.Points.Select(p => p.Average).ToArray());

        var stats = store.ReadSessions(T0, to).Single().Stats.Single();
        Assert.AreEqual((2L, 60d, 90d, 75d), (stats.Count, stats.Min, stats.Max, stats.Average));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BackwardClockCorrectionSplitsTheRunningGameSoLaterSamplesAreStillCounted(bool separateBatches)
    {
        var start = T0.AddMinutes(1);
        MetricSnapshot[] before = [App("game", start), Fresh(Fps, MetricValue.From(60d), start.AddSeconds(1))];
        MetricSnapshot[] after = [App("game", T0), Fresh(Fps, MetricValue.From(90d), T0.AddSeconds(1)),
            App("game", T0.AddSeconds(2)), Fresh(Fps, MetricValue.From(100d), T0.AddSeconds(2)), AppStopped(T0.AddSeconds(3))];
        using var store = HistoryStore.OpenWriter(DbPath);
        if (separateBatches) { store.Append(before); store.Append(after); }
        else store.Append([.. before, .. after]);

        var sessions = store.ReadSessions(T0, T0.AddHours(1));

        Assert.AreEqual(2, sessions.Count);
        Assert.AreEqual((start, start.AddSeconds(1)), (sessions[0].Start, sessions[0].End!.Value));
        Assert.AreEqual(60d, sessions[0].Stats.Single().Average);
        Assert.AreEqual((T0, T0.AddSeconds(3)), (sessions[1].Start, sessions[1].End!.Value));
        Assert.AreEqual((2L, 95d), (sessions[1].Stats.Single().Count, sessions[1].Stats.Single().Average));
    }

    [TestMethod]
    public void AGameStoppingAfterABackwardClockCorrectionKeepsItsRecordedLength()
    {
        var start = T0.AddMinutes(1);
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([App("game", start), Fresh(Fps, MetricValue.From(60d), start.AddSeconds(1)), AppStopped(T0)]);

        Assert.AreEqual(start.AddSeconds(1), store.ReadSessions(T0, T0.AddHours(1)).Single().End);
    }

    [TestMethod]
    public void NewSessionAfterClockCorrectionEndsAtLastCompressedObservation()
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
        {
            store.Append([Fresh(Temp, MetricValue.From(40d), T0.AddHours(5))]);
            store.Append([App("game", T0), MissingFps(T0.AddMinutes(1))]);
            store.Append([MissingFps(T0.AddMinutes(10))]);
        }

        using var reader = HistoryStore.OpenReader(DbPath);
        Assert.AreEqual(T0.AddMinutes(10), reader.ReadSessions(T0, T0.AddHours(1)).Single().End);

        static MetricSnapshot MissingFps(DateTimeOffset at) =>
            new(Fps, null, at, MetricState.Unavailable, MetricConfidence.Unknown);
    }

    [TestMethod]
    public void IgnoredDuplicateAndRejectedBatchCannotChangeSessionStatsOrEnd()
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
        {
            store.Append([App("game", T0), Fresh(Fps, MetricValue.From(30d), T0.AddSeconds(1))]);
            store.Append([Fresh(Fps, MetricValue.From(90d), T0.AddSeconds(1)), Fresh(Fps, MetricValue.From(60d), T0.AddSeconds(2))]);
            store.Append([Fresh(Fps, MetricValue.From(double.NaN), T0.AddHours(1))]);
        }

        using var reader = HistoryStore.OpenReader(DbPath);
        var session = reader.ReadSessions(T0, T0.AddHours(1)).Single();
        var stat = session.Stats.Single();
        Assert.AreEqual((2L, 45d), (stat.Count, stat.Average));
        Assert.AreEqual(T0.AddSeconds(2), session.End);
    }

    [TestMethod]
    public void StatisticsAccumulateAcrossBatchesAndALabelChangeStartsANewSession()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([App("one", T0), Fresh(Fps, MetricValue.From(30.0), T0.AddSeconds(1))]);
        store.Append([Fresh(Fps, MetricValue.From(50.0), T0.AddSeconds(2))]);
        store.Append([App("two", T0.AddSeconds(5)), Fresh(Fps, MetricValue.From(144.0), T0.AddSeconds(6))]);

        var sessions = store.ReadSessions(T0, T0.AddHours(1));

        Assert.AreEqual(2, sessions.Count);
        var two = sessions[0];
        var one = sessions[1];
        Assert.AreEqual(T0.AddSeconds(5), one.End);
        Assert.AreEqual(40.0, one.Stats.Single(s => s.MetricId == Fps).Average);
        Assert.IsNull(two.End);
        Assert.AreEqual(144.0, two.Stats.Single(s => s.MetricId == Fps).Max);
    }

    [TestMethod]
    public void ASessionLeftOpenByADeadWriterIsEndedAtTheLastInstantSeen()
    {
        var store = HistoryStore.OpenWriter(DbPath);
        store.Append([App("game", T0), Fresh(Fps, MetricValue.From(60.0), T0.AddSeconds(30))]);
        Assert.IsNull(store.ReadSessions(T0, T0.AddHours(1)).Single().End);
        store.Dispose();

        using var reopened = HistoryStore.OpenWriter(DbPath);

        Assert.AreEqual(T0.AddSeconds(30), reopened.ReadSessions(T0, T0.AddHours(1)).Single().End);
    }

    [TestMethod]
    public void ANonStringOrNonFreshApplicationValueNeverOpensASession()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            new MetricSnapshot(HistoryStore.SessionMetric, null, T0, MetricState.Unavailable, MetricConfidence.Unknown),
            new MetricSnapshot(HistoryStore.SessionMetric, null, T0.AddSeconds(1), MetricState.Error, MetricConfidence.Unknown, errorCode: "invalid_application_name")
        ]);

        Assert.AreEqual(0, store.ReadSessions(T0, T0.AddHours(1)).Count);
    }
}
