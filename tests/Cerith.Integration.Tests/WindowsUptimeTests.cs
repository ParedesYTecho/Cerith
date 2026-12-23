#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class WindowsUptimeTests
{
    [TestMethod]
    [DataRow("system.uptime.seconds", "duration", MetricValueKind.Int64, "s", 90061d)]
    [DataRow("system.battery.charge", "percentage", MetricValueKind.Double, "%", 0d)]
    public async Task ExplicitHardwareTextRowAndHistoryConsumeTheSameReading(
        string name, string semantic, MetricValueKind kind, string unit, double expected)
    {
        var defaults = MetricComposition.Default;
        Assert.IsFalse(defaults.Rows.Any(r => r.Id == name));
        var rows = defaults.Rows.ToList();
        if (name == "system.uptime.seconds") rows.Add(MetricComposition.UptimeExample);
        else Assert.IsNotNull(new CompositionTemplates(rows).AddBattery());
        var draft = new MetricComposition(rows);
        var saved = MetricComposition.Parse(Encoding.UTF8.GetBytes(draft.Serialize()));
        CollectionAssert.AreEqual(defaults.Rows.ToArray(), saved.Rows.SkipLast(1).ToArray());
        var row = saved.Rows[^1];
        Assert.AreEqual(new CompositionRow(CompositionKind.Text, name, "0"), row);
        var id = new MetricId(row.Id);
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        using var provider = new HardwareTelemetryProvider(registry, bus, () => [],
            () => null, () => [], readMemory: () => (4096, 1024), readUptimeMs: () => 90_061_999,
            readBattery: () => (4, 0));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipe = "cerith-uptime-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        var folder = Directory.CreateTempSubdirectory("cerith-uptime-");
        try
        {
            await using var client = new NamedPipeMetricClient(pipe);
            await client.ConnectAsync(id, stop.Token);
            await using var frames = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            await provider.PublishNextAsync(stop.Token);
            Assert.IsTrue(await frames.MoveNextAsync());
            Assert.IsNotNull(client.Descriptor);
            Assert.AreEqual(semantic, client.Descriptor.SemanticType);
            Assert.AreEqual(kind, client.Descriptor.ValueKind);
            var sample = frames.Current;
            var view = MetricPresentation.Create(new(id, row.Format), client.Descriptor, sample);
            Assert.AreEqual(unit == "s" ? "1\u00a0d 1\u00a0h" : $"{expected:0} {unit}", view.ValueText);

            using var store = HistoryStore.OpenWriter(Path.Combine(folder.FullName, "synthetic.db"), registry);
            Assert.AreEqual(1, store.Append([sample]).Written);
            var metric = store.ReadCatalog(numericOnly: true).Single();
            Assert.AreEqual(id, metric.MetricId);
            Assert.AreEqual("Windows", metric.Source);
            Assert.AreEqual(unit, metric.Unit);
            var series = store.ReadSeries(id, sample.ObservedAt.AddSeconds(-1), sample.ObservedAt.AddSeconds(1), metric.SeriesId);
            Assert.AreEqual(expected, series.Points.Single().Average);
        }
        finally
        {
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
            folder.Delete(recursive: true);
        }
    }
}
