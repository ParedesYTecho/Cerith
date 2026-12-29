#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class HistoryRecorderTests
{
    private static readonly MetricId Cpu = new("cpu.0.load.total");
    private string _dir = "";

    [TestInitialize]
    public void Init() => _dir = Directory.CreateTempSubdirectory("cerith-recorder-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { Assert.Inconclusive("Temp history files still locked."); }
    }

    private static MetricSnapshot Sample(double value, DateTimeOffset at) =>
        new(Cpu, MetricValue.From(value), at, MetricState.Fresh, MetricConfidence.Measured);

    [TestMethod]
    public async Task LossCountersDistinguishQueueDropsFromStoreRejectionsWithoutRecordingThemselves()
    {
        var path = Path.Combine(_dir, "history.db");
        using var bus = new MetricBus(1);
        using var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path), HistoryRetention.Default,
            TimeSpan.FromSeconds(30), capacity: 1);
        var now = DateTimeOffset.UtcNow;
        await bus.PublishAsync(Sample(double.NaN, now));
        await bus.PublishAsync(Sample(1, now));
        await bus.PublishAsync(Sample(2, now));
        recorder.Flush();
        var counters = await ReadCounters(recorder, bus);
        Assert.AreEqual(2L, counters.Single(s => s.MetricId.Value == "cerith.history.dropped").Value!.Value.AsInt64());
        Assert.AreEqual(1L, counters.Single(s => s.MetricId.Value == "cerith.history.rejected").Value!.Value.AsInt64());
        recorder.Flush();
        Assert.AreEqual(2L, recorder.Dropped);
        using var reader = HistoryStore.OpenReader(path);
        Assert.IsFalse(reader.ReadMetrics().Any(id => id.Value.StartsWith("cerith.history.", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task NoRecorderReportsDisabledInsteadOfZeroLoss()
    {
        using var bus = new MetricBus(1);
        var counters = await ReadCounters(null, bus);
        Assert.IsTrue(counters.All(s => s.Value is null && s.State == MetricState.Error &&
            s.ErrorCode == "history_disabled" && s.Confidence == MetricConfidence.Unknown));
    }

    // Faults are local to the synthetic connection. Do not change filesystem permissions or fill a disk.
    private static Action<string> Sql(HistoryStore store)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var connection = typeof(HistoryStore).GetField("_db", flags)!.GetValue(store)!;
        return connection.GetType().GetMethod("Execute", flags)!.CreateDelegate<Action<string>>(connection);
    }

    [TestMethod]
    public async Task AFailureInTheNextBoundedBatchCannotRollBackTheFirst()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        var store = HistoryStore.OpenWriter(path);
        using var recorder = new HistoryRecorder(bus, store, HistoryRetention.Default, TimeSpan.FromMinutes(10), 2048);
        Sql(store)("CREATE TEMP TRIGGER fail_second BEFORE INSERT ON sample WHEN NEW.num=1024 " +
            "BEGIN SELECT RAISE(ABORT, 'synthetic'); END");
        for (var i = 0; i <= 1024; i++) await bus.PublishAsync(Sample(i, at.AddMilliseconds(i)));
        recorder.Flush();
        Assert.AreEqual(1L, recorder.Dropped);
        using var reader = HistoryStore.OpenReader(path);
        var committed = reader.ReadRaw(Cpu, at, at.AddSeconds(2));
        Assert.AreEqual(1024, committed.Count);
        Assert.AreEqual(1023d, committed[^1].Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task FlushLeavesUnattemptedRowsForNextCycleAfterAnError()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        var store = HistoryStore.OpenWriter(path);
        using var recorder = new HistoryRecorder(bus, store, HistoryRetention.Default, TimeSpan.FromMinutes(10), 2500);
        for (var i = 0; i < 2600; i++) await bus.PublishAsync(Sample(i, at.AddMilliseconds(i)));
        var sql = Sql(store);
        sql("PRAGMA query_only=ON");
        try { recorder.Flush(); }
        finally { sql("PRAGMA query_only=OFF"); }
        Assert.AreEqual(1124L, recorder.Dropped); // 100 overflow + one failed batch
        recorder.Flush();
        using var reader = HistoryStore.OpenReader(path);
        var points = reader.ReadRaw(Cpu, at, at.AddSeconds(5));
        Assert.AreEqual(1476, points.Count);
        Assert.AreEqual(1024d, points[0].Value!.Value.AsDouble());
        Assert.AreEqual(2499d, points[^1].Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task ShutdownCountsUnattemptedRowsAfterTheFinalBatchFails()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        var store = HistoryStore.OpenWriter(path);
        var recorder = new HistoryRecorder(bus, store, HistoryRetention.Default, TimeSpan.FromMinutes(10), 3072);
        using (recorder)
        {
            Sql(store)("CREATE TEMP TRIGGER fail_second BEFORE INSERT ON sample WHEN NEW.num=1024 " +
                "BEGIN SELECT RAISE(ABORT, 'synthetic'); END");
            for (var i = 0; i < 2500; i++) await bus.PublishAsync(Sample(i, at.AddMilliseconds(i)));
        }
        using var reader = HistoryStore.OpenReader(path);
        Assert.AreEqual(1024, reader.ReadRaw(Cpu, at, at.AddSeconds(5)).Count);
        Assert.AreEqual(1476L, recorder.Dropped);
    }

    [TestMethod]
    public async Task HealthReflectsOnlyCommittedBatchesAndActualMaintenanceAttempts()
    {
        var path = Path.Combine(_dir, "history.db");
        using var bus = new MetricBus(1);
        var store = HistoryStore.OpenWriter(path);
        var clock = new Clock();
        using var recorder = new HistoryRecorder(bus, store, HistoryRetention.Default, TimeSpan.FromMinutes(10), 16, clock);
        var sql = Sql(store);
        var at = DateTimeOffset.UtcNow.AddMinutes(-5);
        var initial = await ReadCounters(recorder, bus);
        Assert.AreEqual(MetricState.Unavailable, Commit(initial).State);
        Assert.AreEqual(MetricState.Unavailable, Maintenance(initial).State);

        var before = DateTimeOffset.UtcNow;
        await bus.PublishAsync(Sample(42, at));
        recorder.Flush();
        var committed = Commit(await ReadCounters(recorder, bus)).Value!.Value.AsDateTimeOffset();
        Assert.IsTrue(committed >= before && committed <= DateTimeOffset.UtcNow);
        sql("PRAGMA query_only=ON");
        try
        {
            await RunMaintenance();
            var failed = await ReadCounters(recorder, bus);
            Assert.IsTrue(Maintenance(failed).Value!.Value.AsBoolean());
            Assert.AreEqual(0L, recorder.Dropped);
            await bus.PublishAsync(Sample(43, at.AddSeconds(1)));
            recorder.Flush();
            Assert.AreEqual(1L, recorder.Dropped);
            Assert.AreEqual(committed, Commit(await ReadCounters(recorder, bus)).Value!.Value.AsDateTimeOffset());
        }
        finally { sql("PRAGMA query_only=OFF"); }

        clock.Utc = at.AddDays(1);
        clock.Milliseconds = 59_999;
        recorder.MaintainIfDue();
        Assert.IsTrue(Maintenance(await ReadCounters(recorder, bus)).Value!.Value.AsBoolean());
        clock.Utc = at.AddDays(-1);
        clock.Milliseconds = 60_000;
        recorder.MaintainIfDue();
        await bus.PublishAsync(Sample(double.NaN, at.AddSeconds(2)));
        recorder.Flush();
        var recovered = await ReadCounters(recorder, bus);
        Assert.IsFalse(Maintenance(recovered).Value!.Value.AsBoolean());
        Assert.AreEqual(committed, Commit(recovered).Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(1L, recorder.Rejected);
        await bus.PublishAsync(Sample(44, at.AddSeconds(3)));
        recorder.Flush();
        using var reader = HistoryStore.OpenReader(path);
        CollectionAssert.AreEqual(new[] { 42d, 44d },
            reader.ReadRaw(Cpu, at, at.AddSeconds(5)).Select(p => p.Value!.Value.AsDouble()).ToArray());
        Assert.IsFalse(reader.ReadMetrics().Any(id => id.Value.StartsWith("cerith.history.", StringComparison.Ordinal)));

        sql("PRAGMA query_only=ON");
        try
        {
            clock.Milliseconds += 3_599_999;
            recorder.MaintainIfDue();
            Assert.IsFalse(Maintenance(await ReadCounters(recorder, bus)).Value!.Value.AsBoolean());
            clock.Milliseconds++;
            recorder.MaintainIfDue();
            Assert.IsTrue(Maintenance(await ReadCounters(recorder, bus)).Value!.Value.AsBoolean());
        }
        finally { sql("PRAGMA query_only=OFF"); }

        static MetricSnapshot Commit(MetricSnapshot[] points) => points.Single(p => p.MetricId.Value == "cerith.history.last_commit");
        static MetricSnapshot Maintenance(MetricSnapshot[] points) => points.Single(p => p.MetricId.Value == "cerith.history.maintenance_failed");
        async Task RunMaintenance()
        {
            using var stop = new CancellationTokenSource();
            var run = recorder.RunAsync(stop.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public DateTimeOffset? Utc { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        public override DateTimeOffset GetUtcNow() => Utc ?? DateTimeOffset.UtcNow;
    }

    private static async Task<MetricSnapshot[]> ReadCounters(HistoryRecorder? recorder, MetricBus bus)
    {
        var registry = new MetricRegistry();
        var points = new System.Collections.Generic.List<MetricSnapshot>();
        using var tap = bus.Tap(points.Add);
        using var stop = new CancellationTokenSource();
        var run = HistoryRecorder.ReportLossAsync(recorder, registry, bus, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        Assert.AreEqual(4, points.Count);
        foreach (var point in points)
        {
            Assert.IsTrue(registry.TryGet(point.MetricId, out var descriptor));
            var expected = point.MetricId.Value switch
            {
                "cerith.history.last_commit" => MetricValueKind.DateTimeOffset,
                "cerith.history.maintenance_failed" => MetricValueKind.Boolean,
                _ => MetricValueKind.Int64
            };
            Assert.AreEqual(expected, descriptor!.ValueKind);
            if (point.Value is { } value) Assert.AreEqual(expected, value.Kind);
        }
        return points.ToArray();
    }

    [TestMethod]
    public async Task BusyWriterRecoversWithoutReplayingTheOtherWritersInterval()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        using var owner = HistoryStore.OpenWriter(path);
        owner.Append([Sample(1, at)]);
        var clock = new Clock();
        var attempts = 0;
        using var recorder = Program.OpenHistory(bus, () =>
        {
            attempts++;
            return HistoryStore.OpenWriter(path);
        }, clock);
        Assert.IsNotNull(recorder, "The service needs a recovery path after a startup sharing violation.");
        await bus.PublishAsync(Sample(2, at.AddSeconds(1)));
        var blocked = await ReadCounters(recorder, bus);
        Assert.IsTrue(blocked.All(s => s.State == MetricState.Error && s.Value is null && s.ErrorCode == "history_disabled"));

        clock.Milliseconds = 10_000;
        recorder.MaintainIfDue();
        Assert.AreEqual(2, attempts);
        owner.Dispose();
        clock.Milliseconds = 19_999;
        recorder.MaintainIfDue();
        Assert.AreEqual(2, attempts);
        clock.Milliseconds++;
        recorder.MaintainIfDue();
        Assert.AreEqual(3, attempts);
        await bus.PublishAsync(Sample(3, at.AddSeconds(2)));
        recorder.Flush();
        using var reader = HistoryStore.OpenReader(path);
        var rows = reader.ReadRaw(Cpu, at, at.AddMinutes(1));
        CollectionAssert.AreEqual(new[] { 1d, 3d }, rows.Select(r => r.Value!.Value.AsDouble()).ToArray());
        var recovered = await ReadCounters(recorder, bus);
        Assert.AreEqual(1L, recovered.Single(s => s.MetricId.Value == "cerith.history.dropped").Value!.Value.AsInt64());
        Assert.AreEqual(MetricState.Fresh, recovered.Single(s => s.MetricId.Value == "cerith.history.last_commit").State);
    }

    [TestMethod]
    public void DeniedHistoryDirectoryDoesNotAbortServiceStartup()
    {
        using var bus = new MetricBus(1);
        using var recorder = Program.OpenHistory(bus, () => throw new UnauthorizedAccessException("private path"));
        Assert.IsNull(recorder);
    }

    [TestMethod]
    public async Task RecordsPublishedSnapshotsEvenWithoutSubscribers()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        using (var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path), HistoryRetention.Default, TimeSpan.FromSeconds(30), 16))
        {
            await bus.PublishAsync(Sample(1, at));
            await bus.PublishAsync(Sample(2, at.AddSeconds(1)));
            recorder.Flush();
        }

        using var reader = HistoryStore.OpenReader(path);
        var points = reader.ReadRaw(Cpu, at.AddSeconds(-1), at.AddMinutes(1));
        CollectionAssert.AreEqual(new[] { 1.0, 2.0 }, points.Select(p => p.Value!.Value.AsDouble()).ToArray());
    }

    [TestMethod]
    public async Task DropsAndCountsOnOverflowWithoutBlockingThePublisher()
    {
        using var bus = new MetricBus(1);
        using var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(Path.Combine(_dir, "history.db")),
            HistoryRetention.Default, TimeSpan.FromSeconds(30), capacity: 2);
        var at = DateTimeOffset.UtcNow;

        var publishing = Task.Run(async () =>
        {
            for (var i = 0; i < 5; i++) await bus.PublishAsync(Sample(i, at.AddSeconds(i)));
        });

        Assert.AreSame(publishing, await Task.WhenAny(publishing, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.AreEqual(3, recorder.Dropped);
    }

    [TestMethod]
    public async Task RunFlushesPendingSnapshotsWhenStopped()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        using var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path), HistoryRetention.Default, TimeSpan.FromMinutes(10), 16);
        using var stop = new CancellationTokenSource();
        var run = recorder.RunAsync(stop.Token);

        await bus.PublishAsync(Sample(9, at));
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);

        using var reader = HistoryStore.OpenReader(path);
        Assert.AreEqual(1, reader.ReadRaw(Cpu, at.AddSeconds(-1), at.AddMinutes(1)).Count);
    }

    [TestMethod]
    public async Task DisposeFlushesSnapshotsPublishedAfterTheLoopStopped()
    {
        var path = Path.Combine(_dir, "history.db");
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        using var bus = new MetricBus(1);
        var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path), HistoryRetention.Default, TimeSpan.FromMinutes(10), 16);

        await bus.PublishAsync(Sample(4, at));
        recorder.Dispose();

        using var reader = HistoryStore.OpenReader(path);
        Assert.AreEqual(1, reader.ReadRaw(Cpu, at.AddSeconds(-1), at.AddMinutes(1)).Count);
    }
}
