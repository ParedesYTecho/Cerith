#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Core.Tests;

[TestClass]
public sealed class HistoryStoreTests
{
    private static readonly MetricId Cpu = new("cpu.0.load.total");
    private static readonly DateTimeOffset T0 = new(2026, 11, 14, 10, 0, 0, TimeSpan.Zero);
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("cerith-history-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { Assert.Inconclusive("Temp history files still locked."); }
    }

    private string DbPath => Path.Combine(_dir, "history.db");

    private static MetricSnapshot Fresh(MetricId id, MetricValue value, DateTimeOffset at, MetricConfidence confidence = MetricConfidence.Measured) =>
        new(id, value, at, MetricState.Fresh, confidence);

    private static MetricSnapshot Gap(MetricId id, DateTimeOffset at, MetricState state) =>
        new(id, null, at, state, MetricConfidence.Unknown);

    [TestMethod]
    [DataRow(null, 1)]
    [DataRow("cpu.total.usage", 900)]
    [DataRow(" bad", 1)]
    [DataRow("bad", null)]
    public void MalformedMetricCatalogFailsAsInvalidDataBeforeSchemaCommit(string? name, int? kind)
    {
        using (var malformed = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
        {
            malformed.Execute("PRAGMA application_id=0x43455248");
            malformed.Execute("PRAGMA user_version=3");
            malformed.Execute("CREATE TABLE metric(id INTEGER PRIMARY KEY, name TEXT, kind INTEGER)");
            using var insert = malformed.Prepare("INSERT INTO metric VALUES(1,?1,?2)");
            if (name is null) insert.BindNull(1);
            else insert.Bind(1, name);
            if (kind is null) insert.BindNull(2);
            else insert.Bind(2, (long)kind.Value);
            insert.StepDone();
        }
        Assert.ThrowsExactly<InvalidDataException>(() => HistoryStore.OpenWriter(DbPath).Dispose());
        using var check = new SqliteHandle(DbPath, readOnly: true, busyMilliseconds: 500);
        Assert.AreEqual(3L, check.ScalarInt64("PRAGMA user_version"));
        Assert.AreEqual(1L, check.ScalarInt64("SELECT count(*) FROM metric"));
    }

    [TestMethod]
    public void DecimalMigrationFailurePreservesVersionAndRollsBackPartialUpdates()
    {
        using (HistoryStore.OpenWriter(DbPath)) { }
        using (var legacy = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
        {
            legacy.Execute("PRAGMA user_version=3");
            legacy.Execute("INSERT INTO metric VALUES(42,'test.credits',3)");
            legacy.Execute("INSERT INTO sample VALUES(42,1,0,0,NULL,'1.25'),(42,2,0,0,NULL,'3.5')");
            legacy.Execute("CREATE TRIGGER blocked BEFORE UPDATE ON sample WHEN OLD.at=2 BEGIN SELECT RAISE(FAIL,'blocked'); END");
        }
        Assert.ThrowsExactly<IOException>(() => HistoryStore.OpenWriter(DbPath));
        using var check = new SqliteHandle(DbPath, readOnly: true, busyMilliseconds: 500);
        Assert.AreEqual(3L, check.ScalarInt64("PRAGMA user_version"));
        Assert.AreEqual(2L, check.ScalarInt64("SELECT count(*) FROM sample WHERE num IS NULL AND txt IS NOT NULL"));
    }

    [TestMethod]
    public void DecimalCreditsKeepExactRawTextAndFreshOnlyAnalysisAcrossRetention()
    {
        var id = new MetricId("test.credits");
        const decimal exact = 1.25000000000000000000000001m;
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(HistoryStore.SessionMetric, MetricValue.From("sample"), T0),
            Fresh(id, MetricValue.From(exact), T0),
            new(id, MetricValue.From(999m), T0.AddSeconds(1), MetricState.Stale, MetricConfidence.Measured),
            Fresh(id, MetricValue.From(2.75m), T0.AddSeconds(2)),
            Gap(HistoryStore.SessionMetric, T0.AddSeconds(3), MetricState.Stopped)
        ]);
        Assert.AreEqual(exact, store.ReadRaw(id, T0, T0.AddMinutes(1))[0].Value!.Value.AsDecimal());
        Assert.AreEqual(id, store.ReadMetrics(numericOnly: true).Single());
        var raw = store.ReadSeries(id, T0, T0.AddMinutes(1));
        Assert.AreEqual(2, raw.Points.Count);
        Assert.IsTrue(raw.Points[1].BreakBefore);
        Assert.AreEqual(2d, store.ReadSessions(T0, T0.AddHours(1)).Single().Stats.Single().Average);
        Assert.AreEqual(2d, store.ReadSeries(id, T0, T0.AddDays(1)).Points.Single().Average);

        store.Maintain(T0.AddHours(2), HistoryRetention.Default);
        var late = Fresh(id, MetricValue.From(5m), T0.AddSeconds(4));
        store.Append([late, late]);
        store.Maintain(T0.AddDays(1), HistoryRetention.Default);
        Assert.AreEqual(0, store.ReadRaw(id, T0, T0.AddHours(1)).Count);
        Assert.AreEqual(3L, store.ReadSeries(id, T0, T0.AddHours(1)).Points.Single().Count);
        store.Maintain(T0.AddDays(100), HistoryRetention.Default);
        var hour = store.ReadSeries(id, T0, T0.AddHours(1)).Points.Single();
        Assert.AreEqual(3L, hour.Count);
        Assert.AreEqual(3d, hour.Average);
        Assert.AreEqual(1.25d, hour.Min);
        Assert.AreEqual(5d, hour.Max);
    }

    [TestMethod]
    public void UpgradeIndexesRetainedTextCreditsOnceAcrossClosedAndOpenBuckets()
    {
        var id = new MetricId("test.credits");
        using (var store = HistoryStore.OpenWriter(DbPath))
        {
            store.Append([Fresh(Cpu, MetricValue.From(5d), T0)]);
            store.Maintain(T0.AddHours(2), HistoryRetention.Default);
        }
        using (var legacy = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
        {
            legacy.Execute("PRAGMA user_version=3");
            legacy.Execute("INSERT INTO metric VALUES(42,'test.credits',3)");
            var start = T0.ToUnixTimeMilliseconds();
            for (var index = 0; index < 550; index++)
                legacy.Execute($"INSERT INTO sample VALUES(42,{start + index},0,0,NULL,'1.25')");
            legacy.Execute($"INSERT INTO sample VALUES(42,{start + 7200000},0,0,NULL,'4.75')");
            legacy.Execute($"INSERT INTO sample VALUES(42,{start + 800},0,0,NULL,'bad')");
        }
        using (var reader = HistoryStore.OpenReader(DbPath))
        {
            Assert.AreEqual(Cpu, reader.ReadMetrics(numericOnly: true).Single());
            Assert.AreEqual(0, reader.ReadSeries(id, T0, T0.AddMinutes(1)).Points.Count);
            Assert.AreEqual(1.25m, reader.ReadRaw(id, T0, T0.AddSeconds(1), limit: 1).Single().Value!.Value.AsDecimal());
        }
        for (var pass = 0; pass < 2; pass++)
        {
            using var store = HistoryStore.OpenWriter(DbPath);
            var series = store.ReadSeries(id, T0, T0.AddDays(7));
            Assert.AreEqual(2, series.Points.Count);
            Assert.AreEqual(550L, series.Points[0].Count);
            Assert.AreEqual(1.25d, series.Points[0].Average);
            Assert.AreEqual(4.75d, series.Points[1].Average);
            Assert.AreEqual(550, store.ReadSeries(id, T0, T0.AddMinutes(1)).Points.Count);
            Assert.AreEqual(1L, store.ReadSeries(Cpu, T0, T0.AddDays(7)).Points.Single().Count);
            store.Maintain(T0.AddHours(4), HistoryRetention.Default);
        }
    }

    [TestMethod]
    public void RoundTripsEveryValueKindWithStateAndConfidence()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var ids = new[] { "d", "i", "m", "b", "s", "t", "o" }.Select(n => new MetricId("test." + n)).ToArray();
        var values = new[]
        {
            MetricValue.From(12.5), MetricValue.From(9_007_199_254_740_993L), MetricValue.From(1234.5678901234567890123m),
            MetricValue.From(true), MetricValue.From("ok"), MetricValue.From(TimeSpan.FromSeconds(90)),
            MetricValue.From(T0.AddMinutes(3))
        };
        var result = store.Append(ids.Select((id, i) =>
            Fresh(id, values[i], T0.AddSeconds(i), i == 0 ? MetricConfidence.Estimated : MetricConfidence.Measured)).ToArray());

        Assert.AreEqual(new HistoryAppendResult(7, 0), result);
        for (var i = 0; i < ids.Length; i++)
        {
            var point = store.ReadRaw(ids[i], T0, T0.AddHours(1)).Single();
            Assert.AreEqual(values[i], point.Value, ids[i].Value);
            Assert.AreEqual(MetricState.Fresh, point.State);
            Assert.AreEqual(i == 0 ? MetricConfidence.Estimated : MetricConfidence.Measured, point.Confidence);
        }
    }

    [TestMethod]
    public void StoresMissingValuesAsStateNeverAsZeroAndOnlyOnChange()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(Cpu, MetricValue.From(1.0), T0),
            Gap(Cpu, T0.AddSeconds(1), MetricState.Unavailable),
            Gap(Cpu, T0.AddSeconds(2), MetricState.Unavailable),
            Gap(Cpu, T0.AddSeconds(3), MetricState.Unavailable),
            Fresh(Cpu, MetricValue.From(2.0), T0.AddSeconds(4)),
            Gap(Cpu, T0.AddSeconds(5), MetricState.Error)
        ]);

        var points = store.ReadRaw(Cpu, T0, T0.AddHours(1));

        CollectionAssert.AreEqual(
            new[] { MetricState.Fresh, MetricState.Unavailable, MetricState.Fresh, MetricState.Error },
            points.Select(p => p.State).ToArray());
        Assert.IsNull(points[1].Value);
        Assert.IsNull(points[3].Value);
    }

    [TestMethod]
    public void RejectsNonFiniteValuesAndKindChangesAndCountsThem()
    {
        using var store = HistoryStore.OpenWriter(DbPath);

        var result = store.Append([
            Fresh(Cpu, MetricValue.From(1.0), T0),
            Fresh(Cpu, MetricValue.From(double.NaN), T0.AddSeconds(1)),
            Fresh(Cpu, MetricValue.From(5L), T0.AddSeconds(2))
        ]);

        Assert.AreEqual(new HistoryAppendResult(1, 2), result);
        Assert.AreEqual(1, store.ReadRaw(Cpu, T0, T0.AddHours(1)).Count);
    }

    [TestMethod]
    public void ReaderSeesCommittedDataWhileWriterIsOpenAndCannotWrite()
    {
        using var writer = HistoryStore.OpenWriter(DbPath);
        writer.Append([Fresh(Cpu, MetricValue.From(7.0), T0)]);
        using var reader = HistoryStore.OpenReader(DbPath);

        Assert.AreEqual(MetricValue.From(7.0), reader.ReadRaw(Cpu, T0, T0.AddHours(1)).Single().Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => reader.Append([Fresh(Cpu, MetricValue.From(8.0), T0.AddSeconds(1))]));
    }

    [TestMethod]
    public void DataSurvivesReopen()
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
            store.Append([Fresh(Cpu, MetricValue.From(3.0), T0)]);

        using var reopened = HistoryStore.OpenWriter(DbPath);
        reopened.Append([Fresh(Cpu, MetricValue.From(4.0), T0.AddSeconds(1))]);

        Assert.AreEqual(2, reopened.ReadRaw(Cpu, T0, T0.AddHours(1)).Count);
    }

    [TestMethod]
    public void MaintainRollsUpFreshNumericOnlyThenPrunesRawAndKeepsRollups()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var staleOnly = new MetricId("test.stale");
        store.Append([
            Fresh(Cpu, MetricValue.From(10.0), T0.AddSeconds(5)),
            Fresh(Cpu, MetricValue.From(30.0), T0.AddSeconds(35)),
            new MetricSnapshot(Cpu, MetricValue.From(999.0), T0.AddSeconds(40), MetricState.Stale, MetricConfidence.Measured),
            Fresh(Cpu, MetricValue.From(50.0), T0.AddMinutes(1).AddSeconds(5)),
            new MetricSnapshot(staleOnly, MetricValue.From(1.0), T0, MetricState.Stale, MetricConfidence.Measured)
        ]);

        store.Maintain(T0.AddHours(3), new HistoryRetention(TimeSpan.FromHours(1), TimeSpan.FromDays(1), TimeSpan.FromDays(10)));

        var minutes = store.ReadRollup(Cpu, TimeSpan.FromMinutes(1), T0, T0.AddHours(1));
        Assert.AreEqual(2, minutes.Count);
        Assert.AreEqual(2, minutes[0].Count);
        Assert.AreEqual(10.0, minutes[0].Min);
        Assert.AreEqual(30.0, minutes[0].Max);
        Assert.AreEqual(20.0, minutes[0].Average);
        var hours = store.ReadRollup(Cpu, TimeSpan.FromHours(1), T0, T0.AddHours(2));
        Assert.AreEqual(3, hours.Single().Count);
        Assert.AreEqual(0, store.ReadRollup(staleOnly, TimeSpan.FromMinutes(1), T0, T0.AddHours(1)).Count);
        Assert.AreEqual(0, store.ReadRaw(Cpu, T0, T0.AddHours(1)).Count, "raw older than retention is gone once rolled up");
    }

    [TestMethod]
    public void MaintainNeverDeletesRawDataThatIsNotRolledUpYet()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var now = T0.AddHours(1);
        store.Append([Fresh(Cpu, MetricValue.From(1.0), now.AddMinutes(-2))]);

        store.Maintain(now, new HistoryRetention(TimeSpan.Zero, TimeSpan.FromDays(1), TimeSpan.FromDays(10)));

        Assert.AreEqual(1, store.ReadRaw(Cpu, T0, T0.AddHours(2)).Count, "within the rollup delay the raw row must be kept");
    }

    [TestMethod]
    public void StaleRepublishNeverOverwritesTheFreshSampleAtTheSameInstant()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(Cpu, MetricValue.From(10.0), T0),
            new MetricSnapshot(Cpu, MetricValue.From(10.0), T0, MetricState.Stale, MetricConfidence.Measured)
        ]);

        Assert.AreEqual(MetricState.Fresh, store.ReadRaw(Cpu, T0, T0.AddHours(1)).Single().State);
    }

    [TestMethod]
    public void LateSamplesBehindTheWatermarkAreRolledUpOnTheNextMaintenance()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var retention = new HistoryRetention(TimeSpan.FromDays(1), TimeSpan.FromDays(10), TimeSpan.FromDays(100));
        store.Append([Fresh(Cpu, MetricValue.From(10.0), T0.AddHours(1))]);
        store.Maintain(T0.AddHours(3), retention);

        store.Append([Fresh(Cpu, MetricValue.From(30.0), T0.AddHours(1).AddSeconds(10))]);
        store.Maintain(T0.AddHours(3), retention);

        var bucket = store.ReadRollup(Cpu, TimeSpan.FromMinutes(1), T0, T0.AddHours(2)).Single();
        Assert.AreEqual(2, bucket.Count);
        Assert.AreEqual(20.0, bucket.Average);
    }

    [TestMethod]
    public void LateSamplesCannotReplaceAggregatesWithPrunedDetail()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(Cpu, MetricValue.From(10d), T0), Fresh(Cpu, MetricValue.From(30d), T0.AddSeconds(40))]);
        var now = T0.AddHours(12).AddSeconds(30);
        store.Maintain(now, HistoryRetention.Default);

        var replay = store.Append([Fresh(Cpu, MetricValue.From(30d), T0.AddSeconds(40))]);
        Assert.AreEqual(new HistoryAppendResult(1, 0), replay);
        var late = store.Append([Fresh(Cpu, MetricValue.From(900d), T0.AddSeconds(10))]);
        Assert.AreEqual(1, late.Rejected);
        store.Maintain(now.AddHours(1), HistoryRetention.Default);

        foreach (var width in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromHours(1) })
        {
            var bucket = store.ReadRollup(Cpu, width, T0, T0.AddHours(1)).Single();
            Assert.AreEqual((2L, 20d), (bucket.Count, bucket.Average));
        }
    }

    [TestMethod]
    public void LateWriteSurvivesClockRollbackWithoutReprocessingPrunedBuckets()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        var retention = new HistoryRetention(TimeSpan.FromDays(1), TimeSpan.FromDays(10), TimeSpan.FromDays(100));
        store.Append([Fresh(Cpu, MetricValue.From(1.0), T0)]);
        store.Maintain(T0.AddDays(5), retention);
        store.Append([Fresh(Cpu, MetricValue.From(2.0), T0.AddHours(2))]);

        store.Maintain(T0.AddHours(4), retention);

        Assert.AreEqual(2, store.ReadRollup(Cpu, TimeSpan.FromMinutes(1), T0, T0.AddHours(3)).Count);
    }

    [TestMethod]
    public void AStateRowPrunedAwayIsStoredAgainSoTheStateStaysVisible()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Gap(Cpu, T0, MetricState.Unavailable)]);
        store.Maintain(T0.AddHours(30), new HistoryRetention(TimeSpan.FromHours(12), TimeSpan.FromDays(10), TimeSpan.FromDays(100)));

        store.Append([Gap(Cpu, T0.AddHours(30), MetricState.Unavailable)]);

        Assert.AreEqual(1, store.ReadRaw(Cpu, T0.AddHours(29), T0.AddHours(31)).Count);
    }

    [TestMethod]
    public void HugeIntegersDoNotBreakRollups()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(Cpu, MetricValue.From(long.MaxValue - 1), T0),
            Fresh(Cpu, MetricValue.From(long.MaxValue - 2), T0.AddSeconds(1))
        ]);

        store.Maintain(T0.AddHours(3), HistoryRetention.Default);

        Assert.AreEqual(2, store.ReadRollup(Cpu, TimeSpan.FromMinutes(1), T0, T0.AddHours(1)).Single().Count);
    }

    [TestMethod]
    public void RefusesAndPreservesAForeignFile()
    {
        File.WriteAllText(DbPath, "not a database");

        Assert.ThrowsExactly<IOException>(() => HistoryStore.OpenWriter(DbPath));
        Assert.AreEqual("not a database", File.ReadAllText(DbPath));
    }
}
