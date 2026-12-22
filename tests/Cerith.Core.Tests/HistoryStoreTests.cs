#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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

    private static void UseLegacyCatalog(SqliteHandle db, int version)
    {
        db.Execute($"PRAGMA user_version={version}");
        db.Execute("ALTER TABLE metric RENAME TO current_metric");
        db.Execute("CREATE TABLE metric(id INTEGER PRIMARY KEY,name TEXT NOT NULL UNIQUE,kind INTEGER NOT NULL)");
        db.Execute("INSERT INTO metric SELECT id,name,kind FROM current_metric");
        db.Execute("DROP TABLE current_metric");
    }

    [TestMethod]
    [DataRow("DROP TABLE metric")]
    [DataRow("INSERT INTO sample VALUES(42,1,0,0,7,NULL)")]
    [DataRow("INSERT INTO rollup VALUES(60000,42,0,1,7,7,7)")]
    [DataRow("INSERT INTO session_stat VALUES(1,42,1,7,7,7)")]
    public void UpgradeCannotReassignOrphanedHistoryToNewCatalogEntries(string damage)
    {
        using (HistoryStore.OpenWriter(DbPath)) { }
        using (var raw = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
        {
            UseLegacyCatalog(raw, 4);
            raw.Execute(damage);
        }
        Assert.ThrowsExactly<InvalidDataException>(() => HistoryStore.OpenWriter(DbPath).Dispose());
        using var check = new SqliteHandle(DbPath, readOnly: true, busyMilliseconds: 500);
        Assert.AreEqual(4L, check.ScalarInt64("PRAGMA user_version"));
        Assert.AreEqual(damage == "DROP TABLE metric" ? 0L : 3L, check.ScalarInt64("SELECT count(*) FROM pragma_table_info('metric')"));
        Assert.AreEqual(damage == "DROP TABLE metric" ? 0L : 1L, check.ScalarInt64(
            "SELECT (SELECT count(*) FROM sample)+(SELECT count(*) FROM rollup)+(SELECT count(*) FROM session_stat)"));
    }

    [TestMethod]
    public void UpgradeNeverAttributesLegacySamplesRollupsOrStatsToTheCurrentDescriptor()
    {
        var registry = new MetricRegistry();
        registry.TryRegister(new(Cpu, "Load", "percentage", MetricValueKind.Double, unit: "%"));
        using (var seed = HistoryStore.OpenWriter(DbPath))
        {
            seed.Append([Fresh(HistoryStore.SessionMetric, MetricValue.From("demo"), T0), Fresh(Cpu, MetricValue.From(11d), T0)]);
            seed.Maintain(T0.AddHours(2), HistoryRetention.Default);
        }
        using (var raw = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
            UseLegacyCatalog(raw, 4);
        long oldId;
        using (var reader = HistoryStore.OpenReader(DbPath))
        {
            var old = reader.ReadCatalog(numericOnly: true).Single();
            Assert.IsTrue(old.IsLegacy);
            oldId = old.SeriesId;
        }

        for (var pass = 0; pass < 2; pass++)
        {
            using var store = HistoryStore.OpenWriter(DbPath, registry);
            store.Append([Fresh(Cpu, MetricValue.From(99d), T0)]);
            var catalog = store.ReadCatalog(numericOnly: true);
            Assert.AreEqual(2, catalog.Count);
            var prior = catalog.Single(m => m.IsLegacy);
            var current = catalog.Single(m => !m.IsLegacy);
            Assert.AreEqual(oldId, prior.SeriesId);
            Assert.IsNull(prior.Unit);
            Assert.AreEqual("%", current.Unit);
            Assert.AreEqual(oldId, store.ReadSessions(T0, T0.AddHours(1)).Single().Stats.Single().SeriesId);
            foreach (var m in catalog)
            {
                var value = m.IsLegacy ? 11d : 99d;
                Assert.AreEqual(value, store.ReadRaw(Cpu, T0, T0.AddHours(1), seriesId: m.SeriesId).Single().Value!.Value.AsDouble());
                foreach (var width in new[] { TimeSpan.FromMinutes(1), TimeSpan.FromHours(1) })
                {
                    var bucket = store.ReadRollup(Cpu, width, T0, T0.AddHours(1), m.SeriesId).Single();
                    Assert.AreEqual((value, 1L), (bucket.Average, bucket.Count));
                }
                Assert.AreEqual(value, store.ReadSeries(Cpu, T0, T0.AddDays(7), m.SeriesId).Points.Single().Average);
            }
            Assert.ThrowsExactly<InvalidOperationException>(() => store.ReadSeries(Cpu, T0, T0.AddHours(1)));
            Assert.ThrowsExactly<InvalidOperationException>(() => store.ReadRaw(Cpu, T0, T0.AddHours(1)));
            Assert.ThrowsExactly<InvalidOperationException>(() => store.ReadRollup(Cpu, TimeSpan.FromHours(1), T0, T0.AddHours(1)));
        }
    }

    [TestMethod]
    [DataRow("gpu")]
    [DataRow("network")]
    [DataRow("storage")]
    public void ReplacementAndReorderingDoNotSpliceOrdinalSeries(string prefix)
    {
        var first = new MetricId(prefix + ".0.usage");
        var second = new MetricId(prefix + ".1.usage");
        void Discover(double a, double b)
        {
            var registry = new MetricRegistry();
            foreach (var id in new[] { first, second })
                registry.TryRegister(new(id, "Adapter", "percentage", MetricValueKind.Double, unit: "%"));
            using var writer = HistoryStore.OpenWriter(DbPath, registry);
            writer.Append([Fresh(first, MetricValue.From(a), T0), Fresh(second, MetricValue.From(b), T0),
                Fresh(first, MetricValue.From(a), T0.AddSeconds(1)), Fresh(second, MetricValue.From(b), T0.AddSeconds(1))]);
        }
        Discover(10, 20);
        Discover(20, 10);
        Discover(90, 10);
        using var store = HistoryStore.OpenReader(DbPath);
        var all = store.ReadCatalog();
        Assert.AreEqual(6, all.Count);
        var series = all.Where(m => m.MetricId == first)
            .Select(m => store.ReadSeries(first, T0, T0.AddHours(1), m.SeriesId)).ToArray();
        CollectionAssert.AreEquivalent(new[] { 10d, 20d, 90d }, series.Select(s => s.Points.First().Average).ToArray());
        Assert.IsTrue(series.All(s => s.Points.Count == 2 && s.Points.First().Average == s.Points.Last().Average));
        Assert.AreEqual(0, store.ReadRaw(second, T0, T0.AddHours(1), seriesId: all.First(m => m.MetricId == first).SeriesId).Count);
    }

    [TestMethod]
    public void SameNameAndSourceWithChangedUnitsAndUntrustedLabelsRemainDistinct()
    {
        foreach (var unit in new[] { "%", "B", "unit-canary" })
        {
            var registry = new MetricRegistry();
            registry.TryRegister(new(Cpu, "Sensor", "value", MetricValueKind.Double, unit: unit));
            using var store = HistoryStore.OpenWriter(DbPath, registry);
            store.Append([
                new(Cpu, MetricValue.From(10d), T0, MetricState.Fresh, MetricConfidence.Measured, "Windows"),
                new(Cpu, MetricValue.From(20d), T0, MetricState.Fresh, MetricConfidence.Measured, "source-canary"),
                new(Cpu, MetricValue.From(30d), T0, MetricState.Fresh, MetricConfidence.Measured, "other-canary")
            ]);
        }
        using var reader = HistoryStore.OpenReader(DbPath);
        var catalog = reader.ReadCatalog();
        Assert.AreEqual(9, catalog.Count);
        CollectionAssert.AreEquivalent(new string?[] { "%", "B", null }, catalog.Where(m => m.Source == "Windows").Select(m => m.Unit).ToArray());
        Assert.IsFalse(Encoding.UTF8.GetString(File.ReadAllBytes(DbPath)).Contains("canary", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task QuotaEpochAndWindowSeparateCollisionsGapsAndAggregatesButOnlyWindowTravelsOnIpc()
    {
        var id = new MetricId("ai.codex.quota.primary.remaining");
        var a = new MetricScope();
        var b = new MetricScope();
        MetricSnapshot Sample(MetricScope? scope, int? hours, double? value = null) =>
            new(id, value is null ? null : MetricValue.From(value.Value), value is null ? T0.AddSeconds(1) : T0,
                value is null ? MetricState.Unavailable : MetricState.Fresh,
                value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, "Codex.Usage.ReadOnly.v1")
            { Scope = scope, WindowDuration = hours is null ? null : TimeSpan.FromHours(hours.Value) };

        using var store = HistoryStore.OpenWriter(DbPath);
        var result = store.Append([Sample(a, 5, 10), Sample(b, 5, 20), Sample(b, 24, 30), Sample(b, null, 40),
            Sample(a, 5), Sample(b, 5), Sample(b, 24), Sample(b, null), Sample(b, 5),
            Sample(null, 5, 100), Sample(b, 0, 100)]);
        Assert.AreEqual(new HistoryAppendResult(9, 2), result);
        var catalog = store.ReadCatalog();
        Assert.AreEqual(4, catalog.Count);
        Assert.IsTrue(catalog.All(m => store.ReadRaw(id, T0, T0.AddHours(1), seriesId: m.SeriesId).Count == 2));
        store.Maintain(T0.AddDays(100), HistoryRetention.Default);
        var means = catalog.Select(m => store.ReadSeries(id, T0, T0.AddDays(7), m.SeriesId).Points.Single().Average);
        CollectionAssert.AreEquivalent(new[] { 10d, 20d, 30d, 40d }, means.ToArray());
        using var wire = new MemoryStream();
        await MetricIpcProtocol.WriteSnapshotAsync(wire, Sample(a, 5, 10));
        Assert.IsFalse(Encoding.UTF8.GetString(wire.ToArray()).Contains(a.Epoch, StringComparison.Ordinal));
        wire.Position = 0;
        var decoded = await MetricIpcProtocol.ReadSnapshotAsync(wire);
        Assert.IsNull(decoded.Scope);
        Assert.AreEqual(TimeSpan.FromHours(5), decoded.WindowDuration);
    }

    [TestMethod]
    public void SameInstantDifferentOriginsKeepSeparateSessionStats()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([
            Fresh(HistoryStore.SessionMetric, MetricValue.From("demo"), T0),
            new(Cpu, MetricValue.From(10d), T0, MetricState.Fresh, MetricConfidence.Measured, "LibreHardwareMonitor"),
            new(Cpu, MetricValue.From(90d), T0, MetricState.Fresh, MetricConfidence.Measured, "GetSystemTimes")
        ]);
        var stats = store.ReadSessions(T0, T0.AddMinutes(1)).Single().Stats;
        CollectionAssert.AreEquivalent(new[] { 10d, 90d }, stats.Select(stat => stat.Average).ToArray());
    }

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
            UseLegacyCatalog(legacy, 3);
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
            UseLegacyCatalog(legacy, 3);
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
    [DataRow(0x12345678, 0)]
    [DataRow(0, 1)]
    public void EmptyForeignCatalogIsNotAnInvitationToClaimTheFile(int owner, int version)
    {
        using (var foreign = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
        {
            foreign.Execute($"PRAGMA application_id={owner}");
            foreign.Execute($"PRAGMA user_version={version}");
        }
        var original = File.ReadAllBytes(DbPath);
        Assert.ThrowsExactly<InvalidDataException>(() => HistoryStore.OpenWriter(DbPath).Dispose());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(DbPath));
    }

    [TestMethod]
    public void FutureStoreIsPreservedByBothReadersAndWriters()
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
            store.Append([Fresh(Cpu, MetricValue.From(7d), T0)]);
        using (var future = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
            future.Execute("PRAGMA user_version=9999");
        var original = File.ReadAllBytes(DbPath);
        Assert.ThrowsExactly<NotSupportedException>(() => HistoryStore.OpenReader(DbPath).Dispose());
        Assert.ThrowsExactly<NotSupportedException>(() => HistoryStore.OpenWriter(DbPath).Dispose());
        CollectionAssert.AreEqual(original, File.ReadAllBytes(DbPath));
    }

    [TestMethod]
    [DataRow("INSERT INTO sample VALUES(2,1,0,0,7,NULL)")]
    [DataRow("INSERT INTO rollup VALUES(60000,2,0,1,7,7,7)")]
    [DataRow("INSERT INTO rollup VALUES(3600000,2,0,1,7,7,7)")]
    [DataRow("INSERT INTO rollup VALUES(500,1,0,1,7,7,7)")]
    [DataRow("INSERT INTO session_stat VALUES(1,2,1,7,7,7)")]
    [DataRow("INSERT INTO session_stat VALUES(1,1,1,7,7,7)")]
    public void CurrentCatalogCannotGiveOrphanedHistoryANewIdentity(string damage)
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
        {
            store.Append([Fresh(Cpu, MetricValue.From(10d), T0)]);
            store.Maintain(T0.AddHours(2), HistoryRetention.Default);
        }
        using (var raw = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 500))
            raw.Execute(damage);
        Assert.ThrowsExactly<InvalidDataException>(() => HistoryStore.OpenWriter(DbPath).Dispose());
        using var check = new SqliteHandle(DbPath, readOnly: true, busyMilliseconds: 500);
        Assert.AreEqual(1L, check.ScalarInt64("SELECT count(*) FROM metric"));
        Assert.AreEqual(4L, check.ScalarInt64(
            "SELECT (SELECT count(*) FROM sample)+(SELECT count(*) FROM rollup)+(SELECT count(*) FROM session_stat)"));
    }

    private static SqliteHandle Connection(HistoryStore store) =>
        (SqliteHandle)typeof(HistoryStore).GetField("_db", System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(store)!;

    [TestMethod]
    public void FailedSessionRestoreCannotReplacePreviouslyCommittedStatistics()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(HistoryStore.SessionMetric, MetricValue.From("demo"), T0),
            Fresh(Cpu, MetricValue.From(10d), T0)]);
        var db = Connection(store);
        // Hide the stats for both the failed write and any recovery read, on this connection only.
        db.Execute("CREATE TEMP VIEW session_stat AS SELECT * FROM offline");
        try { Assert.ThrowsExactly<IOException>(() => store.Append([Fresh(Cpu, MetricValue.From(80d), T0.AddSeconds(1))])); }
        finally { db.Execute("DROP VIEW temp.session_stat"); }

        store.Append([Fresh(Cpu, MetricValue.From(200d), T0.AddMilliseconds(-1)),
            Fresh(Cpu, MetricValue.From(30d), T0.AddSeconds(2))]);
        var stats = store.ReadSessions(T0, T0.AddMinutes(1)).Single().Stats.Single();
        Assert.AreEqual((2L, 10d, 30d, 20d), (stats.Count, stats.Min, stats.Max, stats.Average));
    }

    [TestMethod]
    public void FullDatabaseRollsBackTheWholeBatchAndAcceptsTheNextOne()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(HistoryStore.SessionMetric, MetricValue.From("demo"), T0),
            Fresh(Cpu, MetricValue.From(10d), T0)]);
        var db = Connection(store);
        var pages = db.ScalarInt64("PRAGMA page_count")!.Value;
        var previous = db.ScalarInt64("PRAGMA max_page_count")!.Value;
        var text = new MetricId("test.payload");
        var payload = MetricValue.From(new string('x', 1024));
        var batch = Enumerable.Range(1, 200).Select(i => Fresh(text, payload, T0.AddMilliseconds(i)))
            .Prepend(Fresh(Cpu, MetricValue.From(99d), T0.AddSeconds(1))).ToArray();
        // Force SQLITE_FULL on this disposable database, never on the volume.
        Assert.AreEqual(pages, db.ScalarInt64($"PRAGMA max_page_count={pages}"));
        try
        {
            var failure = Assert.ThrowsExactly<IOException>(() => store.Append(batch));
            StringAssert.Contains(failure.Message, "(13)");
        }
        finally { db.ScalarInt64($"PRAGMA max_page_count={previous}"); }

        Assert.IsFalse(store.ReadMetrics().Contains(text));
        store.Append([Fresh(Cpu, MetricValue.From(30d), T0.AddSeconds(2))]);
        var stats = store.ReadSessions(T0, T0.AddMinutes(1)).Single().Stats.Single();
        Assert.AreEqual((2L, 20d), (stats.Count, stats.Average));
        Assert.AreEqual(2, store.ReadRaw(Cpu, T0, T0.AddMinutes(1)).Count);
    }

    [TestMethod]
    public void BusyWalPreservesReadsAndAllowsWritesAgainAfterRelease()
    {
        using var store = HistoryStore.OpenWriter(DbPath);
        store.Append([Fresh(Cpu, MetricValue.From(10d), T0)]);
        var db = Connection(store);
        db.ScalarInt64("PRAGMA busy_timeout=0");
        using var reader = HistoryStore.OpenReader(DbPath);
        using (var blocker = new SqliteHandle(DbPath, readOnly: false, busyMilliseconds: 0))
        {
            blocker.Execute("BEGIN IMMEDIATE");
            var failure = Assert.ThrowsExactly<IOException>(() => store.Append([Fresh(Cpu, MetricValue.From(80d), T0.AddSeconds(1))]));
            StringAssert.Contains(failure.Message, "(5)");
            Assert.ThrowsExactly<IOException>(() => store.Maintain(T0.AddDays(1), HistoryRetention.Default));
            Assert.AreEqual(10d, reader.ReadRaw(Cpu, T0, T0.AddMinutes(1)).Single().Value!.Value.AsDouble());
            blocker.Execute("ROLLBACK");
        }
        store.Append([Fresh(Cpu, MetricValue.From(30d), T0.AddSeconds(2))]);
        store.Maintain(T0.AddHours(2), HistoryRetention.Default);
        Assert.AreEqual(2L, reader.ReadRollup(Cpu, TimeSpan.FromMinutes(1), T0, T0.AddMinutes(1)).Single().Count);
    }

    [TestMethod]
    public void InterruptedCloseLeavesRecoveryToTheNextWriter()
    {
        using (var store = HistoryStore.OpenWriter(DbPath))
        {
            store.Append([Fresh(HistoryStore.SessionMetric, MetricValue.From("demo"), T0),
                Fresh(Cpu, MetricValue.From(10d), T0.AddSeconds(1))]);
            Connection(store).Execute("PRAGMA query_only=ON");
        }
        using var reader = HistoryStore.OpenReader(DbPath);
        Assert.IsNull(reader.ReadSessions(T0, T0.AddMinutes(1)).Single().End);
        using var reopened = HistoryStore.OpenWriter(DbPath);
        Assert.AreEqual(T0.AddSeconds(1), reader.ReadSessions(T0, T0.AddMinutes(1)).Single().End);
    }

    [TestMethod]
    public void RefusesAndPreservesAForeignFile()
    {
        File.WriteAllText(DbPath, "not a database");

        Assert.ThrowsExactly<IOException>(() => HistoryStore.OpenWriter(DbPath));
        Assert.AreEqual("not a database", File.ReadAllText(DbPath));
    }
}
