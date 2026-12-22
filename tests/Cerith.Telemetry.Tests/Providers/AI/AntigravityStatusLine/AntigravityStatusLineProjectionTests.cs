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
using Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.AntigravityStatusLine;

[TestClass]
public sealed class AntigravityStatusLineProjectionTests
{
    private static readonly DateTimeOffset Observed = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Prefix = "ai.antigravity-statusline.quota.";
    private const string Sample = """
        {"product":"antigravity","version":"1.5.30","quota":{
           "gemini-weekly":{"remaining_fraction":0.9378,"reset_time":"2026-12-17T00:00:00Z"},
           "3p-weekly":{"remaining_amount":0},
           "gemini-5h":{"remaining_fraction":0,"reset_time":"2026-12-13T13:00:00+01:00"},
           "3p-5h":{"remaining_amount":18}}}
        """;

    [TestMethod]
    public async Task IpcKeepsImportedCountsDistinctFromPercentagesAndOriginalTimestamp()
    {
        var rows = Read(Sample);
        var descriptors = AntigravityStatusLineProjection.Descriptors.ToDictionary(d => d.Id);
        Assert.AreEqual(16, descriptors.Count);
        Assert.AreEqual(8, rows.Count);
        CollectionAssert.DoesNotContain(AntigravityCliProjection.Descriptors.Select(d => d.Id).ToArray(),
            rows[0].MetricId);
        MetricSnapshot Get(string id) => rows.Single(p => p.MetricId.Value == Prefix + id);
        Assert.AreEqual(93.78, Get("gemini-weekly.remaining").Value!.Value.AsDouble());
        Assert.AreEqual(6.22, Get("gemini-weekly.used").Value!.Value.AsDouble());
        Assert.AreEqual(100d, Get("gemini-5h.used").Value!.Value.AsDouble());
        Assert.AreEqual(Observed.AddHours(1), Get("gemini-5h.reset").Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(0L, Get("3p-weekly.remaining_count").Value!.Value.AsInt64());
        Assert.AreEqual(18L, Get("3p-5h.remaining_count").Value!.Value.AsInt64());
        foreach (var row in rows)
        {
            var descriptor = descriptors[row.MetricId];
            Assert.IsTrue(descriptor.DisplayName.Contains("import", StringComparison.OrdinalIgnoreCase));
            using var stream = new MemoryStream();
            await MetricIpcProtocol.WriteSnapshotAsync(stream, row, descriptor);
            stream.Position = 0;
            var (point, meta) = await MetricIpcProtocol.ReadSnapshotFrameAsync(stream);
            Assert.AreEqual("Antigravity.StatusLine.Import.v1", point.Source);
            Assert.AreEqual(MetricState.Stale, point.State);
            Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
            Assert.AreEqual(row.Value, point.Value);
            Assert.AreEqual(Observed, point.ObservedAt);
            Assert.AreEqual(row.MetricId.Value.Contains("-5h.", StringComparison.Ordinal) ?
                TimeSpan.FromHours(5) : TimeSpan.FromDays(7), point.WindowDuration);
            Assert.AreEqual(row.Value!.Value.Kind == MetricValueKind.Double ? "%" : null, meta!.Unit);
        }
    }

    [TestMethod]
    public void MissingDisabledAndExpiredMetersNeverRepresentCapacity()
    {
        var rows = Read(Sample.Replace("\"remaining_amount\":18", "", StringComparison.Ordinal)
            .Replace("0.9378", "0.9378,\"disabled\":true", StringComparison.Ordinal), Observed.AddHours(1));
        Assert.AreEqual(Prefix + "3p-weekly.remaining_count", rows.Single().MetricId.Value);
        Assert.AreEqual(0, Read("""{"product":"antigravity","version":"1.5.29","quota":{}}""").Count);
        var reset = Read(Sample.Replace("\"remaining_fraction\":0.9378,", "", StringComparison.Ordinal));
        var weekly = reset.Single(row => row.MetricId.Value.StartsWith(Prefix + "gemini-weekly.",
            StringComparison.Ordinal));
        Assert.AreEqual(Prefix + "gemini-weekly.reset", weekly.MetricId.Value);
    }

    [TestMethod]
    [DataRow("1.5.30", "1.5.28")]
    [DataRow("1.5.30", "1.5.30-dev")]
    [DataRow("antigravity", "unknown")]
    [DataRow("gemini-5h", "private-canary")]
    [DataRow("gemini-5h", "gemini-argon-wtu-weekly")]
    [DataRow("gemini-5h", "gemini-weekly")]
    [DataRow("\"quota\":", "\"email\":\"private-canary\",\"quota\":")]
    [DataRow("\"quota\":", "\"quota\":{},\"qu\\u006fta\":")]
    [DataRow("0.9378", "0.9378,\"remaining_amount\":10")]
    [DataRow("0.9378", "0.9378,\"remaining_fraction\":0.2")]
    [DataRow("0.9378", "0.9378,\"disabled\":null")]
    [DataRow("0.9378", "0.9378,\"reset_in_seconds\":20")]
    [DataRow("0.9378", "0.9378,\"user\":\"private-canary\"")]
    [DataRow("0.9378", "1e-500")]
    [DataRow("0.9378", "12e-29")]
    [DataRow("0.9378", "1.01")]
    [DataRow("0.9378", "false")]
    [DataRow(":18", ":true")]
    [DataRow(":18", ":-1")]
    [DataRow(":18", ":0.5")]
    [DataRow(":18", ":9223372036854775808")]
    [DataRow("00:00:00Z", "00:00:00")]
    [DataRow("00:00:00Z", "24:00:00Z")]
    public void RejectsUnknownAmbiguousOrUnredactedPayloadWithoutEcho(string before, string after)
    {
        var changed = Sample.Replace(before, after, StringComparison.Ordinal);
        Assert.AreNotEqual(Sample, changed);
        var error = Assert.Throws<JsonException>(() => Read(changed));
        Assert.IsFalse(error.Message.Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("0", 0d, 100d)]
    [DataRow("0e-23", 0d, 100d)]
    [DataRow("1", 100d, 0d)]
    [DataRow("1.00000000000000000000000", 100d, 0d)]
    [DataRow("1e-15", 1e-13d, 99.9999999999999d)]
    [DataRow("0.999999999999999", 99.9999999999999d, 1e-13d)]
    public void BothImportsPreserveTrueEndpointsAndSafeInteriorValues(string fraction, double left, double used)
    {
        foreach (var cli in new[] { true, false })
        {
            var points = Pair(fraction, cli);
            Assert.AreEqual(left, points[0].Value!.Value.AsDouble());
            Assert.AreEqual(used, points[1].Value!.Value.AsDouble());
        }
    }

    private static IReadOnlyList<MetricSnapshot> Pair(string fraction, bool cli)
    {
        const string command = """
            {"version":"1.5.29","status":"SUCCESS","command":{"name":"usage","data":{
              "groups":[{"buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.25}]}]}}}
            """;
        if (!cli) return Read(Sample.Replace("0.9378", fraction, StringComparison.Ordinal));
        using var doc = JsonDocument.Parse(command.Replace("0.25", fraction, StringComparison.Ordinal));
        return AntigravityCliProjection.Project(doc.RootElement, Observed, Observed, new MetricScope());
    }

    [TestMethod]
    [DataRow("1e-17", "1E-15", null)]
    [DataRow("1e-23", "1E-21", null)]
    [DataRow("1e-28", "1E-26", null)]
    [DataRow("9.9999e-16", "9.9999E-14", "99.9999999999999")]
    [DataRow("0.9999999999999999", "99.99999999999999", "1E-14")]
    [DataRow("0.99999999999999999", null, "1E-15")]
    [DataRow("0.99999999999999999999999", null, "1E-21")]
    [DataRow("0.3", "30", "70")]
    [DataRow("0.123456789", "12.3456789", "87.6543211")]
    [DataRow("0.00012345678901234567", "0.012345678901234567", "99.98765432109876")]
    [DataRow("0.98765432109876544", "98.76543210987654", "1.234567890123456")]
    [DataRow("0.1234567890123456789", "12.345678901234567", "87.65432109876544")]
    [DataRow("0.6666666666666666", "66.66666666666666", "33.33333333333334")]
    public void PercentagesUseTheNearestNumberButNeverAFalseEndpoint(string fraction, string? left, string? used)
    {
        foreach (var cli in new[] { true, false })
        {
            var rows = Pair(fraction, cli);
            Check(rows[0], left);
            Check(rows[1], used);
            if (!cli)
            {
                Assert.AreEqual(DateTimeOffset.Parse("2026-12-17T00:00:00Z",
                    System.Globalization.CultureInfo.InvariantCulture), rows[2].Value!.Value.AsDateTimeOffset());
                Assert.IsTrue(rows.Any(r => r.MetricId.Value.EndsWith("3p-weekly.remaining_count",
                    StringComparison.Ordinal) && r.Value!.Value.AsInt64() == 0));
            }
        }

        static void Check(MetricSnapshot row, string? expected)
        {
            if (expected is null)
            {
                Assert.AreEqual(MetricState.Unavailable, row.State);
                Assert.IsNull(row.Value);
                Assert.AreEqual("precision_unrepresentable", row.ErrorCode);
                return;
            }
            Assert.AreEqual(MetricState.Stale, row.State);
            Assert.AreEqual(expected, row.Value!.Value.AsDouble().ToString("R",
                System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [TestMethod]
    public void HistoryDoesNotJoinScopesOrCommandAndStatusLine()
    {
        var registry = new MetricRegistry();
        foreach (var desc in AntigravityStatusLineProjection.Descriptors.Concat(AntigravityCliProjection.Descriptors))
            Assert.IsTrue(registry.TryRegister(desc));
        var directory = Directory.CreateTempSubdirectory("cerith-agy-sl-");
        try
        {
            using var store = HistoryStore.OpenWriter(Path.Combine(directory.FullName, "test.db"), registry);
            var first = Read(Sample);
            var second = Read(Sample);
            using var command = JsonDocument.Parse("""
                {"version":"1.5.29","status":"SUCCESS","command":{"name":"usage","data":{
                  "groups":[{"buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0}]}]}}}
                """);
            var cli = AntigravityCliProjection.Project(command.RootElement, Observed, Observed, new MetricScope());
            Assert.AreEqual(18, store.Append(first.Concat(second).Concat(cli).ToArray()).Written);
            var series = store.ReadCatalog();
            Assert.AreEqual(18, series.Count);
            Assert.AreEqual(4, series.Count(s => s.Kind == MetricValueKind.Int64 && s.Unit is null &&
                s.MetricId.Value.EndsWith(".remaining_count", StringComparison.Ordinal)));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static IReadOnlyList<MetricSnapshot> Read(string payload, DateTimeOffset? now = null)
    {
        using var document = JsonDocument.Parse(Encoding.UTF8.GetBytes(payload));
        return AntigravityStatusLineProjection.Project(document.RootElement, Observed,
            now ?? Observed.AddMinutes(1), new MetricScope());
    }
}
