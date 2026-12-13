#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService.Providers.AI.Muse;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.Muse;

[TestClass]
public sealed class MuseUsageProjectionTests
{
    private static readonly DateTimeOffset Observed = DateTimeOffset.FromUnixTimeMilliseconds(1797159600000);
    private const string Sample = """
        {"usage":{"observedAtMs":1797159600000,"tier":"redacted",
         "window":{"usedPercent":0,"windowDurationMins":240,"resetsAtMs":1797170400000},
         "weekly":{"usedPercent":102,"resetsAtMs":1797246000000}}}
        """;

    private static IReadOnlyList<MetricSnapshot> Read(string json, DateTimeOffset? now = null,
        DateTimeOffset? stamp = null, MetricScope? scope = null)
    {
        using var doc = JsonDocument.Parse(json);
        return MuseUsageProjection.Project(doc.RootElement, stamp ?? Observed, now ?? Observed, scope ?? new());
    }

    [TestMethod]
    public async Task IpcPreservesObservationOverageAndOnlyTheReportedDuration()
    {
        var rows = Read(Sample, Observed.AddMinutes(1));
        Assert.AreEqual(4, rows.Count);
        var descriptors = MuseUsageProjection.Descriptors.ToDictionary(d => d.Id);
        Assert.AreEqual(4, descriptors.Count);
        foreach (var row in rows)
        {
            var descriptor = descriptors[row.MetricId];
            Assert.IsTrue(descriptor.DisplayName.Contains("import", StringComparison.OrdinalIgnoreCase));
            using var stream = new MemoryStream();
            await MetricIpcProtocol.WriteSnapshotAsync(stream, row, descriptor);
            Assert.IsFalse(Encoding.UTF8.GetString(stream.ToArray()).Contains("redacted", StringComparison.Ordinal));
            stream.Position = 0;
            var frame = await MetricIpcProtocol.ReadSnapshotAsync(stream);
            Assert.AreEqual(Observed, frame.ObservedAt);
            Assert.AreEqual(MetricState.Stale, frame.State);
            Assert.AreEqual(MetricConfidence.Measured, frame.Confidence);
            Assert.AreEqual("Muse.Usage.Import.v1", frame.Source);
            var isWindow = frame.MetricId.Value.Contains(".window.", StringComparison.Ordinal);
            Assert.AreEqual(isWindow ? TimeSpan.FromMinutes(240) : (TimeSpan?)null, frame.WindowDuration);
            if (frame.MetricId.Value.EndsWith(".used_percent", StringComparison.Ordinal))
            {
                Assert.AreEqual("%", descriptor.Unit);
                Assert.AreEqual(isWindow ? 0m : 102m, frame.Value!.Value.AsDecimal());
            }
            else
                Assert.AreEqual(isWindow ? Observed.AddHours(3) : Observed.AddDays(1),
                    frame.Value!.Value.AsDateTimeOffset());
        }
    }

    [TestMethod]
    public void ResetsAndMissingUsageNeverImplyRefill()
    {
        Assert.AreEqual(0, Read("{}").Count);
        var weekly = Read(Sample, Observed.AddHours(3));
        CollectionAssert.AreEquivalent(new[] { "ai.muse-import.quota.weekly.used_percent",
            "ai.muse-import.quota.weekly.reset" }, weekly.Select(row => row.MetricId.Value).ToArray());
        Assert.AreEqual(0, Read(Sample, Observed.AddDays(1)).Count);
        var current = Read(Sample.Replace("1797246000000", "1797159600000", StringComparison.Ordinal));
        CollectionAssert.AreEquivalent(new[] { "ai.muse-import.quota.window.used_percent",
            "ai.muse-import.quota.window.reset" }, current.Select(row => row.MetricId.Value).ToArray());
    }

    [TestMethod]
    public void HistoryDoesNotJoinEpochsOrChangedWindowLengths()
    {
        var registry = new MetricRegistry();
        foreach (var descriptor in MuseUsageProjection.Descriptors)
            Assert.IsTrue(registry.TryRegister(descriptor));
        var directory = Directory.CreateTempSubdirectory("cerith-muse-");
        try
        {
            using var store = HistoryStore.OpenWriter(Path.Combine(directory.FullName, "test.db"), registry);
            var first = new MetricScope();
            store.Append(Read(Sample, scope: first));
            store.Append(Read(Sample.Replace("240,", "300,", StringComparison.Ordinal), scope: first));
            store.Append(Read(Sample, scope: new MetricScope()));
            var series = store.ReadCatalog();
            Assert.AreEqual(10, series.Count);
            Assert.AreEqual(2, series.Count(item => item.WindowDuration == TimeSpan.FromMinutes(300)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void EnvelopeCannotRestampOrPredateTheHostObservation()
    {
        Assert.Throws<FormatException>(() => Read(Sample, Observed.AddSeconds(1), Observed.AddTicks(1)));
        Assert.Throws<FormatException>(() => Read(Sample, Observed.AddSeconds(-1)));
    }

    [TestMethod]
    [DataRow("\"usage\"", "\"allowance\"")]
    [DataRow("\"usage\":{", "\"usage\":null,\"us\\u0061ge\":{")]
    [DataRow("\"tier\":\"redacted\"", "\"tier\":\"private-canary\"")]
    [DataRow("\"tier\":\"redacted\"", "\"tier\":\"\\uD800\"")]
    [DataRow("\"window\":", "\"owner\":\"private-canary\",\"window\":")]
    [DataRow("\"weekly\":", "\"weekly\":null,\"weekly\":")]
    [DataRow("\"usedPercent\":0", "\"usedPercent\":0,\"used\\u0050ercent\":56")]
    [DataRow("\"usedPercent\":0", "\"usedPercent\":true")]
    [DataRow("\"usedPercent\":0", "\"usedPercent\":-1")]
    [DataRow("\"usedPercent\":102", "\"usedPercent\":2.5")]
    [DataRow("240,", "0,")]
    [DataRow("240,", "9223372036854775807,")]
    [DataRow("1797170400000", "1797170400")]
    [DataRow("1797246000000", "253402300800000")]
    [DataRow("\"usedPercent\":102,", "")]
    [DataRow("\"usedPercent\":102", "\"usedPercent\":102,\"windowDurationMins\":10080")]
    public void RejectsUnqualifiedInputsWithoutEcho(string original, string replacement)
    {
        var invalid = Sample.Replace(original, replacement, StringComparison.Ordinal);
        Assert.AreNotEqual(Sample, invalid);
        var error = Assert.Throws<FormatException>(() => Read(invalid));
        Assert.IsFalse(error.ToString().Contains("private-canary", StringComparison.Ordinal));
    }
}
