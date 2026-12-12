#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using LibreHardwareMonitor.Hardware;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class HardwareTelemetryProviderTests
{
    [TestMethod]
    public async Task MultiplePackagesDoNotRegisterOrReportOneSocketAsTheSystemTotal()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var a = new Device("a", HardwareType.Cpu);
        var b = new Device("b", HardwareType.Cpu);
        a.Expose("CPU Total", 20);
        b.Expose("CPU Total", 80);
        using var provider = new HardwareTelemetryProvider(registry, bus, () => [b, a]);
        var points = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => points.Add(s.MetricId.Value, s));
        await provider.PublishNextAsync();

        Assert.AreEqual(MetricState.Unavailable, points["cpu.total.usage"].State);
        Assert.IsNull(points["cpu.total.usage"].Value);
        Assert.AreEqual(1, points.Keys.Count(k => k.StartsWith("cpu.", StringComparison.Ordinal)));
        Assert.IsTrue(points.ContainsKey("ram.usage"));
    }

    [TestMethod]
    public async Task LateActivationRemovalAndAmbiguityAreReevaluatedAfterEachRefresh()
    {
        using var bus = new MetricBus(1);
        var gpu = new Device("gpu", HardwareType.GpuIntel);
        using var provider = new HardwareTelemetryProvider(new MetricRegistry(), bus, () => [gpu]);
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

    private sealed class Device(string name, HardwareType type) : Hardware(name, new Identifier(name), new Settings())
    {
        public override HardwareType HardwareType => type;
        public override void Update() { }
        public void Expose(string sensor, float load) => ActivateSensor(new Load(this, sensor, load));
        public void Clear() => _active.Clear();
    }

    private sealed class Settings : ISettings
    {
        public bool Contains(string name) => false;
        public void SetValue(string name, string value) => throw new NotSupportedException();
        public string GetValue(string name, string value) => value;
        public void Remove(string name) => throw new NotSupportedException();
    }

    private sealed class Load(IHardware device, string name, float load) : ISensor
    {
        public string Name { get; set; } = name;
        public SensorType SensorType => SensorType.Load;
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
