#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.ClaudeUsageReport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.ClaudeUsageReport;

[TestClass]
public sealed class ClaudeUsageReportProjectionTests
{
    private static readonly DateTimeOffset Seen = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Sample = """
        {"limits":[
          {"kind":"weekly_scoped","model":"Opus","percent":23.5,"resets_at":"2026-12-14T11:00:00Z"},
          {"kind":"weekly_all","percent":100,"resets_at":"2026-12-14T11:00:00Z"},
          {"kind":"weekly_scoped","model":"Sonnet","percent":0,"resets_at":"2026-12-15T11:00:00.1234567Z"}
        ]}
        """;

    [TestMethod]
    public void WeeklyRowsStaySeparateInSourceOrderEvenWhenSharedAllowanceIsExhausted()
    {
        var samples = Project(Sample);
        var descriptors = ClaudeUsageReportProjection.Descriptors.ToDictionary(d => d.Id);
        Assert.AreEqual(6, samples.Count);
        Assert.AreEqual(10, descriptors.Count);
        var windows = new[] { "weekly_opus", "weekly_all", "weekly_sonnet" };
        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            var suffix = i % 2 == 0 ? "remaining" : "reset";
            Assert.AreEqual($"ai.claude-usage-report.quota.{windows[i / 2]}.{suffix}", sample.MetricId.Value);
            var descriptor = descriptors[sample.MetricId];
            Assert.AreEqual(i % 2 == 0 ? "%" : null, descriptor.Unit);
            Assert.AreEqual(descriptor.ValueKind, sample.Value!.Value.Kind);
            StringAssert.Contains(descriptor.DisplayName, "import");
            Assert.AreEqual("Claude.UsageReport.Import.v1", sample.Source);
            Assert.AreEqual(Seen, sample.ObservedAt);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(MetricConfidence.Measured, sample.Confidence);
            Assert.AreEqual(TimeSpan.FromDays(7), sample.WindowDuration);
        }
        Assert.AreEqual(76.5d, samples[0].Value!.Value.AsDouble());
        Assert.AreEqual(Seen.AddDays(1), samples[1].Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(0d, samples[2].Value!.Value.AsDouble());
        Assert.AreEqual(100d, samples[4].Value!.Value.AsDouble());
        Assert.AreEqual(Seen.AddDays(2).AddTicks(1234567), samples[5].Value!.Value.AsDateTimeOffset());
    }

    [TestMethod]
    public void OwnerTransitionSuppliesANewOpaqueHistoryScopeButNotANewPublicId()
    {
        // The local history scope has no public getter and must not cross IPC.
        var property = typeof(MetricSnapshot).GetProperty(nameof(MetricSnapshot.Scope))!;
        var first = new MetricScope();
        var second = new MetricScope();
        var before = Project(Sample, first);
        var after = Project(Sample, second);
        Assert.AreEqual(6, before.Count);
        Assert.AreEqual(before.Count, after.Count);
        for (var i = 0; i < before.Count; i++)
        {
            Assert.AreSame(first, property.GetValue(before[i]));
            Assert.AreSame(second, property.GetValue(after[i]));
            Assert.AreEqual(before[i].MetricId, after[i].MetricId);
            Assert.IsFalse(JsonSerializer.Serialize(after[i]).Contains("Scope", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    public void RequiresOriginalUtcObservationAndOwnerAndDoesNotRenewOnReplay()
    {
        using var document = JsonDocument.Parse(Sample);
        var scope = new MetricScope();
        IReadOnlyList<MetricSnapshot> Read(DateTimeOffset observed, DateTimeOffset now, MetricScope owner) =>
            ClaudeUsageReportProjection.Project(document.RootElement, observed, now, owner);

        Assert.ThrowsExactly<JsonException>(() => Read(Seen.AddSeconds(1), Seen, scope));
        Assert.ThrowsExactly<JsonException>(() => Read(Seen.ToOffset(TimeSpan.FromHours(1)), Seen, scope));
        Assert.ThrowsExactly<JsonException>(() => Read(Seen, Seen, null!));
        Assert.AreEqual(Seen, Read(Seen, Seen.AddMinutes(14), scope)[0].ObservedAt);
        Assert.AreEqual(0, Read(Seen, Seen.AddMinutes(15), scope).Count);
    }

    [TestMethod]
    public void PassedResetsDoNotRefillOrExpireSiblingMeters()
    {
        var samples = Project("""
            {"limits":[
              {"kind":"weekly_scoped","model":"Fable","percent":100,"resets_at":"2026-12-13T11:01:00Z"},
              {"kind":"weekly_scoped","model":"Haiku","percent":75,"resets_at":"2026-12-20T11:00:00Z"}
            ]}
            """);
        Assert.AreEqual(2, samples.Count);
        Assert.AreEqual("ai.claude-usage-report.quota.weekly_haiku.remaining", samples[0].MetricId.Value);
        Assert.AreEqual(25d, samples[0].Value!.Value.AsDouble());
        Assert.AreEqual(0, Project("""{"limits":[]}""").Count);
        Assert.AreEqual(0, Project("""{"limits":null}""").Count);
    }

    [TestMethod]
    [DataRow("""{"limits":[],"limits":[]}""")]
    [DataRow("""{"limits":[],"extra_usage":{"currency":"USD"}}""")]
    [DataRow("""{"limits":false}""")]
    [DataRow("""{"limits":[null]}""")]
    [DataRow("""{"limits":[{"kind":"weekly_all","percent":9,"resets_at":"2026-12-13T10:59:00Z"},{"kind":"weekly_all","percent":30,"resets_at":"2026-12-15T11:00:00Z"}]}""")]
    [DataRow("""{"limits":[{"kind":"weekly_scoped","model":"Opus","percent":9,"resets_at":"2026-12-13T10:59:00Z"},{"kind":"weekly_scoped","model":"Opus","percent":30,"resets_at":"2026-12-15T11:00:00Z"}]}""")]
    public void RejectsDuplicateMetersEvenWhenOneHasAlreadyExpired(string json) =>
        Assert.ThrowsExactly<JsonException>(() => Project(json));

    [TestMethod]
    [DataRow("""{"kind":"weekly_all","percent":101,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":-1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1e309,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":"1","resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"percent":2,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":null}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":1797230000}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":"2026-12-15T24:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":"2026-12-15T11:00:00"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":"2026-12-15T11:00:00.12345678Z"}""")]
    [DataRow("""{"kind":"weekly_all","percent":1,"resets_at":"2026-12-20T11:00:01Z"}""")]
    [DataRow("""{"kind":"weekly_all","model":"Opus","percent":1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"session","percent":10,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_scoped","surface":"Opus","percent":1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_scoped","model":"private-canary","percent":1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_scoped","model":"opus","percent":1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    [DataRow("""{"kind":"weekly_scoped","model":"Opus","scope":{},"percent":1,"resets_at":"2026-12-15T11:00:00Z"}""")]
    public void InvalidRowsDoNotProducePartialDataOrEchoLabels(string row)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => Project("{\"limits\":[" + row + "]}"));
        Assert.IsFalse(error.Message.Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("-1e-30")]
    [DataRow("-1e-100")]
    [DataRow("100.00000000000000000000000000001")]
    [DataRow("99.99999999999999999999999999999")]
    [DataRow("1e-31")]
    [DataRow("1e-18")]
    [DataRow("0.0000000000001")]
    [DataRow("1.2345678901234")]
    [DataRow("1.000000000000001e-12")]
    public void DoesNotRoundInvalidPercentagesToFullOrEmpty(string percent) =>
        Assert.ThrowsExactly<JsonException>(() => Project(WeeklyPercent(percent)));

    [TestMethod]
    [DataRow("99.999", 0.001d)]
    [DataRow("99.999999999999", 0.000000000001d)]
    [DataRow("1e-12", 99.999999999999d)]
    [DataRow("0.000000000001", 99.999999999999d)]
    public void KeepsRepresentableFractionsOnBothSidesOfTheRange(string percent, double expected)
    {
        var remaining = Project(WeeklyPercent(percent))[0].Value!.Value.AsDouble();
        Assert.AreEqual(expected, remaining);
        Assert.IsTrue(remaining is > 0 and < 100);
    }

    [TestMethod]
    [DataRow("0.00000000000e-12")]
    [DataRow("0.000000000e-12")]
    [DataRow("-0.0000000000e-12")]
    public void ScaledZeroKeepsExactlyOneHundredPercentRemaining(string percent)
    {
        var remaining = Project(WeeklyPercent(percent))[0].Value!.Value.AsDouble();
        Assert.AreEqual(100d, remaining);
    }

    private static string WeeklyPercent(string percent) =>
        """{"limits":[{"kind":"weekly_all","percent":""" + percent + ""","resets_at":"2026-12-14T11:00:00Z"}]}""";

    private static IReadOnlyList<MetricSnapshot> Project(string json, MetricScope? scope = null)
    {
        using var document = JsonDocument.Parse(json);
        return ClaudeUsageReportProjection.Project(document.RootElement, Seen, Seen.AddMinutes(1), scope ?? new());
    }
}
