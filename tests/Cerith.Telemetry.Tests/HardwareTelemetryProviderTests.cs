#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using LibreHardwareMonitor.Hardware;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class HardwareTelemetryProviderTests
{
    private static (ulong, ulong)? Memory() => (1024, 256);
    private static ulong UptimeMs() => 60_000;
    private static CpuTimes Cpu(ulong tick) => new(1, tick, tick * 2, tick * 2);

    internal static HardwareTelemetryProvider CreateSyntheticProvider(MetricRegistry registry, MetricBus bus)
    {
        ulong tick = 0;
        return new(registry, bus, static () => [], () => Cpu(++tick), readMemory: Memory, readUptimeMs: UptimeMs);
    }

    [TestMethod]
    [DataRow("cpu.total.usage")]
    [DataRow("network.0.usage")]
    public async Task CachedCpuAndNetworkValuesCannotStandInForAnUnobservedInterval(string id)
    {
        using var bus = new MetricBus(1);
        var cpu = new Device("cpu", HardwareType.Cpu);
        var nic = new Device("nic", HardwareType.Network);
        cpu.Expose("CPU Total", 73);
        nic.Expose("Network Utilization", 42);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [cpu, nic],
            () => new CpuTimes(1, 250, 500, 800), () => [], readMemory: Memory, readUptimeMs: UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));

        await provider.PublishNextAsync();

        Assert.AreEqual(MetricState.Unavailable, points[id].State, id);
        Assert.IsNull(points[id].Value);
    }

    [TestMethod]
    public async Task MultiplePackagesDoNotRegisterOrReportOneSocketAsTheSystemTotal()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var a = new Device("a", HardwareType.Cpu);
        var b = new Device("b", HardwareType.Cpu);
        a.Expose("CPU Total", 20);
        b.Expose("CPU Total", 80);
        var times = new CpuTimes(1, 250, 500, 800);
        using var provider = new HardwareTelemetryProvider(registry, bus, () => [b, a], () => times,
            readMemory: Memory, readUptimeMs: UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));
        await provider.PublishNextAsync();

        Assert.AreEqual(MetricState.Unavailable, points["cpu.total.usage"].State);
        Assert.IsNull(points["cpu.total.usage"].Value);
        Assert.AreEqual(1, points.Keys.Count(k => k.StartsWith("cpu.", StringComparison.Ordinal)));
        Assert.IsTrue(points.ContainsKey("ram.usage"));

        points.Clear();
        times = new CpuTimes(1, 280, 550, 850);
        await provider.PublishNextAsync();
        Assert.AreEqual(70d, points["cpu.total.usage"].Value!.Value.AsDouble());
        Assert.AreEqual("GetSystemTimes", points["cpu.total.usage"].Source);
    }

    [TestMethod]
    public async Task BatteryDropsPreviousChargeOnRemovalUnknownAndFailureThenRecovers()
    {
        using var bus = new MetricBus(1);
        var step = 0;
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [], () => null,
            readMemory: Memory, readUptimeMs: UptimeMs, readBattery: () => (step++) switch
            {
                0 => (8, 100),
                1 => (128, 100),
                2 => (255, 40),
                3 => (0, 255),
                4 => (0, 101),
                5 => null,
                6 => throw new InvalidOperationException("private-test-value"),
                _ => (4, 0)
            });
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "system.battery.charge") samples.Add(s); });
        for (var i = 0; i < 8; i++) await provider.PublishNextAsync();
        CollectionAssert.AreEqual(new[] { MetricState.Fresh, MetricState.Unavailable, MetricState.Unavailable,
            MetricState.Unavailable, MetricState.Error, MetricState.Error, MetricState.Error, MetricState.Fresh },
            samples.Select(s => s.State).ToArray());
        Assert.AreEqual(100d, samples[0].Value!.Value.AsDouble());
        Assert.IsTrue(samples.Skip(1).Take(6).All(s => s.Value == null && s.Confidence == MetricConfidence.Unknown));
        Assert.AreEqual("invalid_battery_status", samples[4].ErrorCode);
        Assert.AreEqual("battery_read_failed", samples[5].ErrorCode);
        Assert.AreEqual("battery_read_failed", samples[6].ErrorCode);
        Assert.AreEqual(0d, samples[^1].Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task FrequencyLimitPublishesWindowsMHzWithoutRepeatingAValueAfterFailure()
    {
        const string id = "cpu.clock.limit.windows.min";
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var state = 0;
        var cpuTick = 0UL;
        using var provider = new HardwareTelemetryProvider(registry, bus, () => [],
            () => Cpu(++cpuTick), readMemory: Memory, readUptimeMs: UptimeMs,
            readCpuFrequencyLimit: () => (state++) switch
            {
                0 => (2800d, null),
                1 => (null, WindowsCpuFrequencyLimit.ReadFailed),
                2 => (null, null),
                _ => (3900d, null)
            });
        var values = new List<MetricSnapshot>();
        var cpu = new List<MetricSnapshot>();
        using var tap = bus.Tap(sample =>
        {
            if (sample.MetricId.Value == id) values.Add(sample);
            if (sample.MetricId.Value == "cpu.total.usage") cpu.Add(sample);
        });

        for (var poll = 0; poll < 4; poll++) await provider.PublishNextAsync();

        Assert.AreEqual(4, state);
        Assert.IsTrue(registry.TryGet(new MetricId(id), out var descriptor));
        Assert.AreEqual("MHz", descriptor!.Unit);
        Assert.AreEqual("frequency", descriptor.SemanticType);
        Assert.IsTrue(values.All(sample => sample.Source == "Windows"));
        CollectionAssert.AreEqual(new[] { MetricState.Fresh, MetricState.Error, MetricState.Unavailable, MetricState.Fresh },
            values.Select(sample => sample.State).ToArray());
        Assert.AreEqual(2800d, values[0].Value!.Value.AsDouble());
        Assert.IsNull(values[1].Value);
        Assert.AreEqual(WindowsCpuFrequencyLimit.ReadFailed, values[1].ErrorCode);
        Assert.IsNull(values[2].Value);
        Assert.AreEqual(3900d, values[3].Value!.Value.AsDouble());
        Assert.AreEqual(MetricState.Fresh, cpu[1].State);
    }

    private static (ISensor Sensor, Action<float> Report) VramSensor(Device gpu, bool capacity = false) =>
        GpuSensor(gpu, SensorType.SmallData, capacity ? "GPU Memory Total" : "GPU Memory Used", capacity ? 2 : 0);

    private static (ISensor Sensor, Action<float> Report) GpuSensor(Device gpu, SensorType kind, string name, int index = 0)
    {
        // Exercise the real Sensor setter without opening Computer, a driver or the AMD provider.
        var assembly = typeof(ISensor).Assembly;
        var type = assembly.GetType("LibreHardwareMonitor.Hardware.Sensor", throwOnError: true)!;
        var key = new Identifier(gpu.Identifier, kind.ToString().ToLowerInvariant(),
            index.ToString(System.Globalization.CultureInfo.InvariantCulture), "values");
        var sensor = Activator.CreateInstance(type, name, index, kind, gpu,
            new Settings(key.ToString())) as ISensor;
        Assert.IsNotNull(sensor);
        var value = type.GetProperty(nameof(ISensor.Value))!;
        return (sensor, reading => value.SetValue(sensor, reading));
    }

    [TestMethod]
    public async Task AmdCoreAndFanRequireIndividualUpdatesEvenWhenReadingsRepeat()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("gpu", HardwareType.GpuAmd);
        var (load, usage) = GpuSensor(gpu, SensorType.Load, "GPU Core");
        var (temperature, heat) = GpuSensor(gpu, SensorType.Temperature, "GPU Core");
        var (frequency, clock) = GpuSensor(gpu, SensorType.Clock, "GPU Core");
        var (fan, rpm) = GpuSensor(gpu, SensorType.Fan, "GPU Fan");
        foreach (var sensor in new[] { load, temperature, frequency, fan }) gpu.Expose(sensor);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [gpu],
            () => Cpu(1), () => [], readMemory: Memory, readUptimeMs: UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points[s.MetricId.Value] = s);
        void ReportAll() { usage(35); heat(48); heat(51); clock(1300); rpm(0); }
        gpu.Refresh = ReportAll;
        await provider.PublishNextAsync();

        gpu.Refresh = () => heat(51);
        points.Clear();
        await provider.PublishNextAsync();
        foreach (var suffix in new[] { "usage", "clock.core", "fan.rpm" })
        {
            var point = points["gpu.0." + suffix];
            Assert.AreEqual(MetricState.Unavailable, point.State, suffix);
            Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
            Assert.IsNull(point.Value);
        }
        Assert.AreEqual(51d, points["gpu.0.temperature.core"].Value!.Value.AsDouble());

        gpu.Refresh = null;
        points.Clear();
        await provider.PublishNextAsync();
        Assert.AreEqual(MetricState.Unavailable, points["gpu.0.temperature.core"].State);

        gpu.Refresh = ReportAll;
        points.Clear();
        await provider.PublishNextAsync();
        Assert.AreEqual(35d, points["gpu.0.usage"].Value!.Value.AsDouble());
        Assert.AreEqual(51d, points["gpu.0.temperature.core"].Value!.Value.AsDouble());
        Assert.AreEqual(1300d, points["gpu.0.clock.core"].Value!.Value.AsDouble());
        Assert.AreEqual(0d, points["gpu.0.fan.rpm"].Value!.Value.AsDouble());
    }

    [TestMethod]
    public void AmdVramMarkerDistinguishesARepeatedAssignmentFromARetainedValueInPinnedLhm()
    {
        Assert.AreEqual("0.9.6+3d331e3370efb858411f19511373eff65a218701",
            typeof(ISensor).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
        var (sensor, report) = VramSensor(new Device("gpu", HardwareType.GpuAmd));
        for (var i = 0; i < 4; i++) report(2048f);
        var history = sensor.Values.ToArray();
        Assert.AreEqual(1, history.Length);

        sensor.ResetMin();
        Assert.IsNull(sensor.Min);
        Assert.AreEqual<float?>(2048f, sensor.Value);
        Assert.AreEqual<float?>(2048f, sensor.Max);
        CollectionAssert.AreEqual(history, sensor.Values.ToArray());

        report(2048f);
        Assert.AreEqual<float?>(2048f, sensor.Min);
        CollectionAssert.AreEqual(history, sensor.Values.ToArray());
        sensor.ResetMin();
        report(0f);
        Assert.AreEqual<float?>(0f, sensor.Min);
        Assert.AreEqual<float?>(2048f, sensor.Max);
    }

    [TestMethod]
    public async Task AmdVramUsedNeedsANewAssignmentEvenIfTheDriverRepeatsTheValue()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("a", HardwareType.GpuAmd);
        var other = new Device("b", HardwareType.GpuNvidia);
        var (used, report) = VramSensor(gpu);
        var (total, capacity) = VramSensor(gpu, capacity: true);
        var (unrelated, otherReport) = VramSensor(other);
        capacity(16384f);
        otherReport(512f);
        gpu.Expose(total);
        gpu.Expose("GPU Memory Used", 50);
        other.Expose(unrelated);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [gpu, other],
            () => Cpu(1), () => [], readMemory: Memory, readUptimeMs: UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));
        async Task<MetricSnapshot> Poll(Action? refresh)
        {
            points.Clear();
            gpu.Refresh = refresh;
            await provider.PublishNextAsync();
            return points["gpu.0.vram.used.bytes"];
        }

        report(2048f);
        var activated = await Poll(() => gpu.Expose(used));
        var current = await Poll(() => report(2048f));
        Assert.AreEqual(MetricState.Fresh, current.State);
        Assert.AreEqual(MetricConfidence.Measured, current.Confidence);
        Assert.AreEqual(2_147_483_648d, current.Value!.Value.AsDouble());
        var retained = await Poll(null);
        Assert.AreEqual(MetricState.Unavailable, retained.State);
        Assert.AreEqual(MetricConfidence.Unknown, retained.Confidence);
        Assert.IsNull(retained.Value);
        Assert.AreEqual(MetricState.Unavailable, activated.State);
        Assert.IsNull(activated.Value);
        Assert.AreEqual<float?>(2048f, used.Value);
        Assert.AreEqual<float?>(16384f, total.Min);
        Assert.AreEqual<float?>(512f, unrelated.Min);
        Assert.AreEqual(MetricState.Fresh, points["gpu.0.vram.total.bytes"].State);

        var recovered = await Poll(() => report(2048f));
        Assert.AreEqual(MetricState.Fresh, recovered.State);
        var zero = await Poll(() => report(0f));
        Assert.AreEqual(0d, zero.Value!.Value.AsDouble());
        Assert.AreEqual(MetricConfidence.Measured, zero.Confidence);
        var bad = await Poll(() => report(float.NaN));
        Assert.AreEqual("invalid_reading", bad.ErrorCode);
        Assert.IsNull(bad.Value);
    }

    [TestMethod]
    public async Task AmdVramEvidenceCannotCrossAReplacementOrAmbiguousSensors()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("gpu", HardwareType.GpuAmd);
        var (first, report) = VramSensor(gpu);
        var (second, replacement) = VramSensor(gpu);
        gpu.Expose(first);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [gpu],
            () => Cpu(1), () => [], readMemory: Memory, readUptimeMs: UptimeMs);
        var points = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "gpu.0.vram.used.bytes") points.Add(s); });
        gpu.Refresh = () =>
        {
            report(512f);
            gpu.Clear();
            replacement(512f);
            gpu.Expose(second);
        };
        await provider.PublishNextAsync();
        gpu.Refresh = () => replacement(512f);
        await provider.PublishNextAsync();
        gpu.Expose(first);
        await provider.PublishNextAsync();

        CollectionAssert.AreEqual(new[] { MetricState.Unavailable, MetricState.Fresh, MetricState.Error },
            points.Select(x => x.State).ToArray());
        Assert.IsNull(points[0].Value);
        Assert.AreEqual("ambiguous_sensor", points[2].ErrorCode);
        Assert.IsNull(points[2].Value);
    }

    [TestMethod]
    public async Task LateActivationRemovalAndAmbiguityAreReevaluatedAfterEachRefresh()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("gpu", HardwareType.GpuIntel);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [gpu],
            () => new CpuTimes(2, 0, 0, 0), readMemory: Memory, readUptimeMs: UptimeMs);
        var readings = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "gpu.0.usage") readings.Add(s); });
        await provider.PublishNextAsync();
        gpu.Expose("GPU Core", 25);
        await provider.PublishNextAsync();
        gpu.Expose("GPU Core", 65);
        await provider.PublishNextAsync();
        gpu.Clear();
        await provider.PublishNextAsync();

        CollectionAssert.AreEqual(new[] { MetricState.Unavailable, MetricState.Fresh, MetricState.Error, MetricState.Unavailable },
            readings.Select(s => s.State).ToArray());
        Assert.AreEqual(25d, readings[1].Value!.Value.AsDouble());
        Assert.AreEqual("ambiguous_sensor", readings[2].ErrorCode);
        Assert.IsNull(readings[3].Value);
    }

    [TestMethod]
    public async Task CpuFailureDropsTheBaselineAndNeverRestampsAnOldLoad()
    {
        using var bus = new MetricBus(1);
        var cpu = new Device("cpu", HardwareType.Cpu);
        cpu.Expose("CPU Total", 73);
        var samples = new Queue<CpuTimes?>([
            new(1, 100, 150, 100), new(1, 125, 200, 150), null,
            new(1, 400, 450, 200), new(1, 500, 550, 200), new(2, 0, 0, 0),
            new(1, 520, 600, 210), new(1, 520, 650, 260)
        ]);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [cpu], samples.Dequeue,
            readMemory: Memory, readUptimeMs: UptimeMs);
        var results = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "cpu.total.usage") results.Add(s); });
        for (var remaining = samples.Count; remaining > 0; remaining--)
            await provider.PublishNextAsync();
        Assert.AreEqual(0, samples.Count);

        CollectionAssert.AreEqual(new[] { MetricState.Unavailable, MetricState.Fresh, MetricState.Error,
            MetricState.Unavailable, MetricState.Fresh, MetricState.Unavailable, MetricState.Unavailable, MetricState.Fresh },
            results.Select(s => s.State).ToArray());
        Assert.IsTrue(results.All(s => s.Source == "GetSystemTimes"));
        Assert.AreEqual("cpu_refresh_failed", results[2].ErrorCode);
        Assert.IsTrue(results.Where(s => s.State != MetricState.Fresh).All(s =>
            s.Value is null && s.Confidence == MetricConfidence.Unknown));
        CollectionAssert.AreEqual(new[] { 75d, 0d, 100d }, results.Where(s => s.Value.HasValue)
            .Select(s => s.Value!.Value.AsDouble()).ToArray());
    }

    [TestMethod]
    public async Task MemoryFailureDoesNotAbortThePollOrReissueOldValues()
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var mode = 0;
        ulong tick = 0;
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [],
            () => Cpu(++tick), clock: clock, readMemory: () => mode switch
            {
                0 => (1024UL, 256UL),
                1 => throw new InvalidOperationException("private-memory-canary"),
                2 => null,
                _ => (2048UL, 1024UL)
            }, readUptimeMs: UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));
        await provider.PublishNextAsync();
        Assert.AreEqual(768L, points["ram.used.bytes"].Value!.Value.AsInt64());

        for (mode = 1; mode < 3; mode++)
        {
            points.Clear();
            clock.Utc = clock.Utc.AddSeconds(1);
            var summary = await provider.PublishNextAsync();
            Assert.AreEqual("fresh=2 stale=0 unavailable=0 error=4 codes=memory_read_failed:4", summary.ToString());
            Assert.AreEqual(MetricState.Fresh, points["cpu.total.usage"].State);
            Assert.AreEqual(60L, points["system.uptime.seconds"].Value!.Value.AsInt64());
            var memory = points.Values.Where(s => s.MetricId.Value.StartsWith("ram.", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(4, memory);
            Assert.IsTrue(memory.All(s => s.State == MetricState.Error && s.Value == null &&
                s.ObservedAt == clock.Utc && s.Confidence == MetricConfidence.Unknown &&
                s.ErrorCode == "memory_read_failed"));
        }

        points.Clear();
        await provider.PublishNextAsync();
        Assert.AreEqual(MetricState.Fresh, points["ram.used.bytes"].State);
        Assert.AreEqual(1024L, points["ram.used.bytes"].Value!.Value.AsInt64());
    }

    [TestMethod]
    public async Task MemoryReadCancellationPropagatesWithoutPublishingSpuriousErrors()
    {
        using var stop = new CancellationTokenSource();
        using var bus = new MetricBus(1);
        var points = new List<MetricSnapshot>();
        using var tap = bus.Tap(points.Add);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [],
            () => Cpu(1), readMemory: () =>
            {
                stop.Cancel();
                throw new InvalidOperationException("private-memory-canary");
            }, readUptimeMs: UptimeMs);
        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => provider.PublishNextAsync(stop.Token).AsTask());
        Assert.AreEqual(stop.Token, error.CancellationToken);
        Assert.IsTrue(points.All(s => !s.MetricId.Value.StartsWith("ram.", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task UptimeUsesWholeSecondsOfTheUnsignedCounterNotWallOrProcessTime()
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        ulong milliseconds = 0;
        int reads = 0;
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [],
            () => Cpu(1), clock: clock, readMemory: Memory, readUptimeMs: () =>
            {
                reads++;
                clock.Utc = clock.Utc.AddSeconds(-1);
                return milliseconds;
            });
        var points = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "system.uptime.seconds") points.Add(s); });
        foreach (var (ms, expected) in new (ulong, long)[]
        {
            (0, 0), (999, 0), (1000, 1), (4_294_967_296, 4_294_967), (ulong.MaxValue, 18_446_744_073_709_551)
        })
        {
            milliseconds = ms;
            await provider.PublishNextAsync();
            var point = points[^1];
            Assert.AreEqual(expected, point.Value!.Value.AsInt64());
            Assert.AreEqual(MetricState.Fresh, point.State);
            Assert.AreEqual(MetricConfidence.Measured, point.Confidence);
            Assert.AreEqual("Windows", point.Source);
            Assert.AreEqual(clock.Utc, point.ObservedAt);
            Assert.IsNull(point.WindowDuration);
        }
        Assert.AreEqual(5, reads);
        Assert.HasCount(5, points);
    }

    [TestMethod]
    public async Task UptimeFailureIsSanitizedAndCannotReplayOrInterruptOtherCounters()
    {
        using var bus = new MetricBus(1);
        ulong tick = 0;
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [],
            () => Cpu(++tick), readMemory: Memory, readUptimeMs: () =>
                tick == 2 ? throw new InvalidOperationException("private-uptime-canary") : tick * 1000);
        var points = new List<MetricSnapshot>();
        using var tap = bus.Tap(s => { if (s.MetricId.Value == "system.uptime.seconds") points.Add(s); });
        await provider.PublishNextAsync();
        var failed = await provider.PublishNextAsync();
        await provider.PublishNextAsync();
        Assert.AreEqual("fresh=5 stale=0 unavailable=0 error=1 codes=uptime_read_failed:1", failed.ToString());
        Assert.AreEqual(1L, points[0].Value!.Value.AsInt64());
        Assert.AreEqual(MetricState.Error, points[1].State);
        Assert.AreEqual("Windows", points[1].Source);
        Assert.AreEqual(MetricConfidence.Unknown, points[1].Confidence);
        Assert.AreEqual("uptime_read_failed", points[1].ErrorCode);
        Assert.IsNull(points[1].Value);
        Assert.AreEqual(3L, points[2].Value!.Value.AsInt64());
        Assert.AreEqual(MetricState.Fresh, points[2].State);
    }

    [TestMethod]
    public async Task CancellationDuringUptimeReadDoesNotPublishASample()
    {
        using var stop = new CancellationTokenSource();
        using var bus = new MetricBus(1);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [],
            () => Cpu(1), readMemory: Memory, readUptimeMs: () => { stop.Cancel(); return 1000; });
        var points = new List<MetricSnapshot>();
        using var tap = bus.Tap(points.Add);
        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => provider.PublishNextAsync(stop.Token).AsTask());
        Assert.AreEqual(stop.Token, error.CancellationToken);
        Assert.IsFalse(points.Any(p => p.MetricId.Value == "system.uptime.seconds"));
    }

    [TestMethod]
    public void CpuNeverGuessesWhenTimeDoesNotAdvanceOrCountersDisagree()
    {
        CpuTimes? baseline = new(1, 10, 100, 100);
        Assert.IsNull(CpuTimes.Observe(ref baseline, baseline).Usage);
        Assert.AreEqual("invalid_cpu_times", CpuTimes.Observe(ref baseline, new(1, 15, 103, 105)).Error);
        Assert.IsNull(baseline);
        Assert.IsNull(CpuTimes.Observe(ref baseline, new(1, 15, 103, 105)).Usage);
        Assert.AreEqual("invalid_cpu_times", CpuTimes.Observe(ref baseline, new(1, 1, 2, 1)).Error);
        Assert.AreEqual("cpu_refresh_failed", CpuTimes.Observe(ref baseline, new(0, 0, 0, 0)).Error);
        Assert.IsNull(baseline);
    }

    [TestMethod]
    public async Task StorageFreeSpaceRequiresOneValidUsageReadingFromTheSamePoll()
    {
        using var bus = new MetricBus(1);
        var disk = new Device("disk", HardwareType.Storage);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [disk],
            () => new CpuTimes(2, 0, 0, 0), () => [], new Clock(), Memory, UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));

        async Task Poll(float free, double? expected, MetricState usageState, params float[] readings)
        {
            points.Clear();
            disk.Clear();
            disk.Expose(new Load(disk, "Free Space", free, SensorType.Data));
            disk.Expose(new Load(disk, "Total Space", 10, SensorType.Data));
            foreach (var reading in readings) disk.Expose("Used Space", reading);
            await provider.PublishNextAsync();
            Assert.AreEqual(usageState, points["storage.0.usage"].State);
            Assert.AreEqual(10_000_000_000d, points["storage.0.total.bytes"].Value!.Value.AsDouble());
            var point = points["storage.0.free.bytes"];
            Assert.AreEqual(expected.HasValue ? MetricState.Fresh : MetricState.Unavailable, point.State);
            Assert.AreEqual(expected, point.Value?.AsDouble());
        }

        await Poll(0, 0, MetricState.Fresh, 100);
        await Poll(0, null, MetricState.Unavailable);
        await Poll(0, null, MetricState.Error, float.NaN);
        await Poll(11, null, MetricState.Error, -10);
        await Poll(0, null, MetricState.Error, 101);
        await Poll(0, null, MetricState.Error, 100, 25);
        await Poll(2, 2_000_000_000d, MetricState.Fresh, 80);
    }

    [TestMethod]
    public async Task FailedRediscoveryDoesNotInterruptIndependentCounters()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("gpu", HardwareType.GpuIntel);
        var disk = new Device("disk", HardwareType.Storage);
        var nic = new Device("test", HardwareType.Network);
        gpu.Expose("GPU Core", 25);
        disk.Expose("Used Space", 63);
        var clock = new Clock();
        var adapter = new Adapter();
        int reads = 0;
        ulong tick = 0;
        bool fail = false;
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus,
            () => fail ? throw new InvalidOperationException("private-canary") : [gpu, disk, nic],
            () => Cpu(++tick),
            () => { reads++; return [adapter]; }, clock, Memory, UptimeMs);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));
        async Task<HardwareDiagnosticSummary> Poll(long bytes)
        {
            points.Clear();
            clock.Ticks += 1000;
            clock.Utc = clock.Utc.AddSeconds(1);
            adapter.Stats = new Statistics(bytes, bytes);
            return await provider.PublishNextAsync();
        }

        const string down = "network.0.download.bytes_per_second";
        const string up = "network.0.upload.bytes_per_second";
        await Poll(100);
        await Poll(200);
        Assert.AreEqual(100d, points[down].Value!.Value.AsDouble());
        Assert.AreEqual(25d, points["gpu.0.usage"].Value!.Value.AsDouble());
        Assert.AreEqual(63d, points["storage.0.usage"].Value!.Value.AsDouble());

        fail = true;
        var summary = await Poll(50000);
        Assert.AreEqual("fresh=6 stale=0 unavailable=0 error=12 codes=hardware_rediscovery_failed:12", summary.ToString());
        Assert.AreEqual(60L, points["system.uptime.seconds"].Value!.Value.AsInt64());
        Assert.AreEqual(2, reads);
        Assert.AreEqual(75d, points["cpu.total.usage"].Value!.Value.AsDouble());
        Assert.AreEqual(768L, points["ram.used.bytes"].Value!.Value.AsInt64());
        foreach (var point in points.Values.Where(p => p.MetricId.Value.Split('.')[0] is "gpu" or "storage" or "network"))
        {
            Assert.AreEqual(MetricState.Error, point.State);
            Assert.AreEqual("hardware_rediscovery_failed", point.ErrorCode);
            Assert.IsNull(point.Value);
            Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
            Assert.AreEqual(clock.Utc, point.ObservedAt);
        }

        fail = false;
        await Poll(100000);
        Assert.AreEqual(MetricState.Fresh, points["gpu.0.usage"].State);
        Assert.AreEqual(MetricState.Fresh, points["storage.0.usage"].State);
        foreach (var id in new[] { down, up, "network.0.usage" })
        {
            Assert.AreEqual(MetricState.Unavailable, points[id].State);
            Assert.IsNull(points[id].Value);
        }
        await Poll(100100);
        Assert.AreEqual(100d, points[down].Value!.Value.AsDouble());
        Assert.AreEqual(100d, points[up].Value!.Value.AsDouble());
        Assert.AreEqual(20d, points["network.0.usage"].Value!.Value.AsDouble());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancellationIsNotReportedAsRediscoveryFailure(bool beforePoll)
    {
        using var stop = new CancellationTokenSource();
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var started = false;
        IList<IHardware> Discover()
        {
            if (!started) return [];
            stop.Cancel();
            throw new InvalidOperationException("cancelled during discovery");
        }
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, Discover,
            () => new CpuTimes(1, 0, 0, 0), readMemory: Memory, readUptimeMs: UptimeMs);
        started = true;
        if (beforePoll) stop.Cancel();
        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => provider.PublishNextAsync(stop.Token).AsTask());
        Assert.AreEqual(stop.Token, error.CancellationToken);
        Assert.AreEqual(beforePoll ? 0 : 1, samples.Count);
        Assert.IsTrue(samples.All(p => p.MetricId.Value == "cpu.total.usage"));
    }

    [TestMethod]
    public async Task NetworkRatesRequireAdjacentSuccessfulSamplesAndAStableLink()
    {
        using var bus = new MetricBus(1);
        var nic = new Device("test", HardwareType.Network);
        nic.Expose("Network Utilization", 42);
        var clock = new Clock();
        var adapter = new Adapter();
        var enumerationFails = false;
        var present = true;
        var registry = new MetricRegistry();
        using var provider = new HardwareTelemetryProvider(registry, bus, () => present ? [nic] : [],
            () => new CpuTimes(2, 0, 0, 0), () => enumerationFails ? throw new NetworkInformationException() : [adapter],
            clock, Memory, UptimeMs);
        Assert.IsTrue(registry.TryGet(new("network.0.download.bytes_per_second"), out var descriptor));
        Assert.AreEqual("test download", descriptor!.DisplayName, "the adapter's own name, not its index");
        var events = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s =>
        {
            events.Add(s.MetricId.Value, s);
            clock.Utc = clock.Utc.AddMilliseconds(10); // Delivery time is not the time of the underlying sample.
        });

        async Task Poll(long received, long sent, double? down, double? up, double? usage, bool failure = false)
        {
            events.Clear();
            adapter.Stats = new Statistics(received, sent);
            clock.Ticks += 1500; // 1.5 s, not 1500 TimeSpan ticks.
            await provider.PublishNextAsync();
            var at = events["network.0.download.bytes_per_second"].ObservedAt;
            Check("download.bytes_per_second", down);
            Check("upload.bytes_per_second", up);
            Check("usage", usage);
            Assert.AreEqual(events["ram.usage"].ObservedAt, events["ram.used.bytes"].ObservedAt);

            void Check(string suffix, double? expected)
            {
                var point = events["network.0." + suffix];
                Assert.AreEqual(at, point.ObservedAt);
                Assert.AreEqual("GetIPStatistics", point.Source);
                Assert.AreEqual(failure ? MetricState.Error : expected.HasValue ? MetricState.Fresh : MetricState.Unavailable,
                    point.State, suffix);
                Assert.AreEqual(failure ? "network_refresh_failed" : null, point.ErrorCode);
                Assert.AreEqual(expected, point.Value?.AsDouble());
            }
        }

        int Offered() => registry.GetPickerSnapshot().Count(m => m.Id.Value.StartsWith("network.", StringComparison.Ordinal));
        await Poll(1500, 3000, null, null, null);
        await Poll(1500, 3000, 0, 0, 0);
        Assert.AreEqual(0, Offered());
        Assert.AreEqual(registry.Count - 3, registry.GetPickerSnapshot().Count);
        await Poll(1500, 3150, 0, 100, 10);
        Assert.AreEqual(3, Offered());
        await Poll(1650, 3300, 100, 100, 20);
        await Poll(15, 3450, null, 100, null);
        await Poll(165, 5, 100, null, null);
        await Poll(165, 5, 0, 0, 0);
        Assert.AreEqual(3, Offered());
        adapter.Fail = true;
        await Poll(165, 5, null, null, null, failure: true);
        adapter.Fail = false;
        await Poll(999, 999, null, null, null);
        await Poll(1149, 999, 100, 0, 10);
        adapter.Up = false;
        await Poll(1149, 999, null, null, null);
        adapter.Up = true;
        await Poll(2200, 9900, null, null, null);
        adapter.Index++;
        await Poll(2500, 9990, null, null, null);
        await Poll(2650, 9990, 100, 0, 10);
        clock.Ticks -= 1500;
        await Poll(3000, 9990, null, null, null);
        enumerationFails = true;
        await Poll(3150, 9990, null, null, null, failure: true);
        enumerationFails = false;
        await Poll(3300, 9990, null, null, null);
        present = false;
        await Poll(3450, 9990, null, null, null);
        present = true;
        await Poll(3600, 9990, null, null, null);
        await Poll(5100, 11490, 1000, 1000, null); // Full duplex can exceed the nominal one-way rate.
        adapter.LinkSpeed = 0;
        await Poll(5250, 11490, 100, 0, null);
        adapter.LinkSpeed = 8000;
        await Poll(5400, 11490, 100, 0, null);
        adapter.Index = 0;
        await Poll(5550, 11490, null, null, null);
    }

    private sealed class Clock : TimeProvider
    {
        public long Ticks { get; set; }
        public DateTimeOffset Utc { get; set; } = DateTimeOffset.UnixEpoch;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Ticks;
        public override DateTimeOffset GetUtcNow() => Utc;
    }

    private sealed class Adapter : NetworkInterface
    {
        public bool Up { get; set; } = true;
        public int Index { get; set; } = 1;
        public bool Fail { get; set; }
        public Statistics Stats { get; set; } = new(0, 0);
        public override string Id => "test";
        public long LinkSpeed { get; set; } = 8000;
        public override long Speed => LinkSpeed;
        public override OperationalStatus OperationalStatus => Up ? OperationalStatus.Up : OperationalStatus.Down;
        public override bool Supports(NetworkInterfaceComponent component) => component == NetworkInterfaceComponent.IPv4;
        public override IPInterfaceProperties GetIPProperties() => new Properties(Index);
        public override IPInterfaceStatistics GetIPStatistics() => Fail ? throw new NetworkInformationException() : Stats;
    }

    private sealed class Statistics(long received, long sent) : IPInterfaceStatistics
    {
        public override long BytesReceived => received;
        public override long BytesSent => sent;
        public override long IncomingPacketsDiscarded => throw new NotSupportedException();
        public override long IncomingPacketsWithErrors => throw new NotSupportedException();
        public override long IncomingUnknownProtocolPackets => throw new NotSupportedException();
        public override long NonUnicastPacketsReceived => throw new NotSupportedException();
        public override long NonUnicastPacketsSent => throw new NotSupportedException();
        public override long OutgoingPacketsDiscarded => throw new NotSupportedException();
        public override long OutgoingPacketsWithErrors => throw new NotSupportedException();
        public override long OutputQueueLength => throw new NotSupportedException();
        public override long UnicastPacketsReceived => throw new NotSupportedException();
        public override long UnicastPacketsSent => throw new NotSupportedException();
    }

    private sealed class Properties(int index) : IPInterfaceProperties
    {
        public override IPv4InterfaceProperties GetIPv4Properties() => new IPv4(index);
        public override IPv6InterfaceProperties GetIPv6Properties() => throw new NotSupportedException();
        public override bool IsDnsEnabled => throw new NotSupportedException();
        public override string DnsSuffix => throw new NotSupportedException();
        public override bool IsDynamicDnsEnabled => throw new NotSupportedException();
        public override UnicastIPAddressInformationCollection UnicastAddresses => throw new NotSupportedException();
        public override MulticastIPAddressInformationCollection MulticastAddresses => throw new NotSupportedException();
        public override IPAddressInformationCollection AnycastAddresses => throw new NotSupportedException();
        public override IPAddressCollection DnsAddresses => throw new NotSupportedException();
        public override GatewayIPAddressInformationCollection GatewayAddresses => throw new NotSupportedException();
        public override IPAddressCollection DhcpServerAddresses => throw new NotSupportedException();
        public override IPAddressCollection WinsServersAddresses => throw new NotSupportedException();
    }

    private sealed class IPv4(int index) : IPv4InterfaceProperties
    {
        public override int Index => index;
        public override bool UsesWins => throw new NotSupportedException();
        public override bool IsDhcpEnabled => throw new NotSupportedException();
        public override bool IsAutomaticPrivateAddressingActive => throw new NotSupportedException();
        public override bool IsAutomaticPrivateAddressingEnabled => throw new NotSupportedException();
        public override bool IsForwardingEnabled => throw new NotSupportedException();
        public override int Mtu => throw new NotSupportedException();
    }

    private sealed class Device(string name, HardwareType type) : Hardware(name,
        type == HardwareType.Network ? new Identifier("nic", name) : new Identifier(name), new Settings())
    {
        public override HardwareType HardwareType => type;
        public Action? Refresh { get; set; }
        public override void Update() => Refresh?.Invoke();
        public void Expose(ISensor sensor) => ActivateSensor(sensor);
        public void Expose(string sensor, float load) => ActivateSensor(new Load(this, sensor, load));
        public void Clear() => _active.Clear();
    }

    private sealed class Settings(string? emptyHistoryKey = null) : ISettings
    {
        public bool Contains(string name) => false;
        public void SetValue(string name, string value) => throw new NotSupportedException();
        public string GetValue(string name, string value) => value;
        public void Remove(string name)
        {
            // Sensor removes its own previous history key on construction even for an empty store.
            if (emptyHistoryKey is null || name != emptyHistoryKey) throw new NotSupportedException();
        }
    }

    private sealed class Load(IHardware device, string name, float load, SensorType type = SensorType.Load) : ISensor
    {
        public string Name { get; set; } = name;
        public SensorType SensorType => type;
        public float? Value => load;
        public IHardware Hardware => device;
        public Identifier Identifier => new(device.Identifier, Name);
        public int Index => 0;
        public bool IsDefaultHidden => false;
        public IControl Control => throw new NotSupportedException();
        public float? Max => throw new NotSupportedException();
        public float? Min => throw new NotSupportedException();
        public IReadOnlyList<IParameter> Parameters => [];
        public IEnumerable<SensorValue> Values => [];
        public TimeSpan ValuesTimeWindow { get; set; }
        public void Accept(IVisitor visitor) => visitor.VisitSensor(this);
        public void Traverse(IVisitor visitor) => throw new NotSupportedException();
        public void ResetMin() => throw new NotSupportedException();
        public void ResetMax() => throw new NotSupportedException();
        public void ClearValues() => throw new NotSupportedException();
    }

    [TestMethod]
    public void DiagnosticSummarySeparatesMeasuredZeroAbsenceAndKnownFailure()
    {
        var summary = new HardwareDiagnosticSummary();
        var id = new MetricId("cpu.total.usage");
        var now = DateTimeOffset.UtcNow;
        summary.Record(new MetricSnapshot(id, MetricValue.From(0d), now, MetricState.Fresh, MetricConfidence.Measured));
        summary.Record(new MetricSnapshot(id, null, now, MetricState.Unavailable, MetricConfidence.Unknown));
        summary.Record(new MetricSnapshot(id, null, now, MetricState.Error, MetricConfidence.Unknown,
            errorCode: "cpu_refresh_failed"));

        Assert.AreEqual("fresh=1 stale=0 unavailable=1 error=1 codes=cpu_refresh_failed:1", summary.ToString());
    }

    [TestMethod]
    public void NormalizesProviderUnitsAndRejectsInvalidReadings()
    {
        Assert.IsTrue(HardwareTelemetryProvider.TryNormalize(HardwareType.Storage, SensorType.Data, 1.5f, false, out var bytes));
        Assert.AreEqual(1_500_000_000d, bytes);
        Assert.IsTrue(HardwareTelemetryProvider.TryNormalize(HardwareType.Storage, SensorType.Throughput, 125f, false, out var rate));
        Assert.AreEqual(125d, rate);
        Assert.IsTrue(HardwareTelemetryProvider.TryNormalize(HardwareType.GpuAmd, SensorType.SmallData, 2f, false, out var vram));
        Assert.AreEqual(2_097_152d, vram);
        Assert.IsTrue(HardwareTelemetryProvider.TryNormalize(HardwareType.Network, SensorType.Load, 0f, false, out var zero));
        Assert.AreEqual(0d, zero);
        Assert.IsFalse(HardwareTelemetryProvider.TryNormalize(HardwareType.Storage, SensorType.Data, 0f, true, out _));
        Assert.IsFalse(HardwareTelemetryProvider.TryNormalize(HardwareType.Network, SensorType.Load, 101f, false, out _));
        Assert.IsFalse(HardwareTelemetryProvider.TryNormalize(HardwareType.Network, SensorType.Throughput, -1f, false, out _));
        Assert.IsFalse(HardwareTelemetryProvider.TryNormalize(HardwareType.Network, SensorType.Load, float.NaN, false, out _));
    }
}
