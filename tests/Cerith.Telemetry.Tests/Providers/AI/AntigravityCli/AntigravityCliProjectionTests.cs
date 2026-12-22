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
using Cerith.TelemetryService.Providers.AI.AntigravityCli;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.AntigravityCli;

[TestClass]
public sealed class AntigravityCliProjectionTests
{
    private static readonly DateTimeOffset Observed = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Prefix = "ai.antigravity-cli.quota.";
    private const string Payload = """
        {"version":"1.5.22","status":"SUCCESS","command":{"name":"usage","data":{"groups":[
          {"buckets":[{"id":"3p-weekly","window":"weekly","remaining_fraction":0}]},
          {"buckets":[
            {"id":"gemini-5h","window":"5h","remaining_fraction":0.3125,"reset_time":"2026-12-13T13:00:00+01:00"},
            {"id":"gemini-weekly","window":"weekly","remaining_fraction":1,"reset_time":"2026-12-17T00:00:00Z"}
          ]},
          {"buckets":[{"id":"gemini-argon-wtu-weekly","window":"weekly","remaining_fraction":0.6}]}
        ]}}}
        """;

    [TestMethod]
    public async Task ProjectsOnlyReportedGroupsToTypedStaleSamplesAndIpc()
    {
        var points = Read(Payload);
        Assert.AreEqual(10, points.Count);
        var descriptors = AntigravityCliProjection.Descriptors.ToDictionary(d => d.Id);
        Assert.AreEqual(15, descriptors.Count);
        Assert.IsTrue(points.All(p => p.State == MetricState.Stale && p.ObservedAt == Observed &&
            p.Source == "Antigravity.CliUsage.Import.v1" && p.Confidence == MetricConfidence.Measured));
        MetricSnapshot Get(string id) => points.Single(p => p.MetricId.Value == Prefix + id);
        Assert.AreEqual(31.25, Get("gemini-5h.remaining").Value!.Value.AsDouble());
        Assert.AreEqual(68.75, Get("gemini-5h.used").Value!.Value.AsDouble());
        Assert.AreEqual(Observed.AddHours(1), Get("gemini-5h.reset").Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(0d, Get("3p-weekly.remaining").Value!.Value.AsDouble());
        Assert.AreEqual(100d, Get("3p-weekly.used").Value!.Value.AsDouble());
        Assert.AreEqual(0d, Get("gemini-weekly.used").Value!.Value.AsDouble());
        Assert.AreEqual(40d, Get("gemini-argon-wtu-weekly.used").Value!.Value.AsDouble());
        foreach (var point in points)
        {
            var descriptor = descriptors[point.MetricId];
            using var stream = new MemoryStream();
            await MetricIpcProtocol.WriteSnapshotAsync(stream, point, descriptor);
            stream.Position = 0;
            var (read, catalog) = await MetricIpcProtocol.ReadSnapshotFrameAsync(stream);
            Assert.AreEqual(point.MetricId, read.MetricId);
            Assert.AreEqual(point.Value, read.Value);
            Assert.AreEqual(MetricState.Stale, read.State);
            Assert.AreEqual(point.MetricId.Value.Contains("-5h.", StringComparison.Ordinal)
                ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7), read.WindowDuration);
            Assert.AreEqual(point.Value!.Value.Kind == MetricValueKind.Double ? "%" : null, catalog!.Unit);
        }
    }

    [TestMethod]
    public void ExpiredDisabledOrUnstartedBucketsDoNotRefillOrAffectOtherGroups()
    {
        var payload = Payload.Replace("\"remaining_fraction\":0}", "\"disabled\":true,\"remaining_fraction\":0}",
            StringComparison.Ordinal).Replace("2026-12-17T00:00:00Z", "1970-01-01T00:00:00Z", StringComparison.Ordinal);
        var points = Read(payload, Observed.AddHours(1));
        Assert.AreEqual(2, points.Count);
        Assert.IsTrue(points.All(p => p.MetricId.Value.StartsWith(Prefix + "gemini-argon-wtu-weekly.",
            StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ImportWithdrawsOnlyThePoolWithASubtickReset()
    {
        var payload = Payload.Replace("2026-12-17T00:00:00Z", "2026-12-17T00:00:00.123456789Z",
                StringComparison.Ordinal)
            .Replace("2026-12-13T13:00:00+01:00", "2026-12-13T13:00:00.123456700+01:00",
                StringComparison.Ordinal);
        var points = Read(payload);
        Assert.IsFalse(points.Any(p => p.MetricId.Value.StartsWith(Prefix + "gemini-weekly.",
            StringComparison.Ordinal)));
        Assert.AreEqual(Observed.AddHours(1).AddTicks(1234567), points.Single(p =>
            p.MetricId.Value == Prefix + "gemini-5h.reset").Value!.Value.AsDateTimeOffset());
    }

    [TestMethod]
    public void MissingFractionCanOnlySupplyTheReportedReset()
    {
        var points = Read(Payload.Replace("\"remaining_fraction\":0.3125,", "", StringComparison.Ordinal));
        var point = points.Single(p => p.MetricId.Value.StartsWith(Prefix + "gemini-5h.", StringComparison.Ordinal));
        Assert.AreEqual(Prefix + "gemini-5h.reset", point.MetricId.Value);
    }

    [TestMethod]
    [DataRow("1.5.22", "1.5.21")]
    [DataRow("1.5.22", "1.5.22-preview")]
    [DataRow("SUCCESS", "FAILURE")]
    [DataRow("usage", "credits")]
    [DataRow("3p-weekly", "gemini-weekly")]
    [DataRow("3p-weekly", "private-canary")]
    [DataRow("gemini-5h", "3p-weekly")]
    [DataRow("gemini-5h", "3p-5h-private")]
    [DataRow("gemini-5h", "gemini-weekly")]
    [DataRow("\"window\":\"5h\"", "\"window\":\"weekly\"")]
    [DataRow("0.3125", "-0.01")]
    [DataRow("0.3125", "1.01")]
    [DataRow("0.3125", "1.00000000000000000000000000000000001")]
    [DataRow("0.3125", "1e-500")]
    [DataRow("0.3125", "12e-29")]
    [DataRow("0.3125", "true")]
    [DataRow("0.3125", "0.5,\"remaining_fraction\":0.9")]
    [DataRow("0.3125", "0.5,\"disabled\":null")]
    [DataRow("0.3125", "0.5,\"user\":\"private-canary\"")]
    [DataRow("0.3125", "0.5,\"remaining_amount\":100")]
    [DataRow("2026-12-17T00:00:00Z", "2026-12-17T00:00:00")]
    [DataRow("2026-12-17T00:00:00Z", "2026-12-17T00:00Z")]
    [DataRow("2026-12-17T00:00:00Z", "2026-12-17T24:00:00Z")]
    [DataRow("2026-12-17T00:00:00Z", "not-a-date")]
    public void RejectsUnknownOrAmbiguousProjectionWithoutEchoingTheInput(string before, string after)
    {
        var error = Assert.Throws<JsonException>(() => Read(Payload.Replace(before, after, StringComparison.Ordinal)));
        Assert.IsFalse(error.Message.Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SeparateImportEpochsCannotBecomeOneHistoricalSeries()
    {
        var registry = new MetricRegistry();
        foreach (var descriptor in AntigravityCliProjection.Descriptors)
            Assert.IsTrue(registry.TryRegister(descriptor));
        var directory = Directory.CreateTempSubdirectory("cerith-agy-import-");
        try
        {
            var id = new MetricId(Prefix + "gemini-5h.remaining");
            var path = Path.Combine(directory.FullName, "history.db");
            using var store = HistoryStore.OpenWriter(path, registry);
            var one = Read(Payload).Single(p => p.MetricId == id);
            var two = Read(Payload).Single(p => p.MetricId == id);
            Assert.AreEqual(2, store.Append([one, two]).Written);
            var catalog = store.ReadCatalog();
            Assert.AreEqual(2, catalog.Count);
            Assert.IsTrue(catalog.All(c => c.WindowDuration == TimeSpan.FromHours(5) && c.Unit == "%"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static IReadOnlyList<MetricSnapshot> Read(string payload, DateTimeOffset? now = null)
    {
        using var document = JsonDocument.Parse(Encoding.UTF8.GetBytes(payload));
        return AntigravityCliProjection.Project(document.RootElement, Observed, now ?? Observed.AddMinutes(1),
            new MetricScope());
    }
}
