#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.ClaudeStatusline;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests.Providers.AI.ClaudeStatusline;

[TestClass]
public sealed class ClaudeStatuslineProjectionTests
{
    private static readonly DateTimeOffset ObservedAt = DateTimeOffset.FromUnixTimeSeconds(1797159600);
    private static readonly DateTimeOffset Now = ObservedAt.AddMinutes(1);

    [TestMethod]
    public void SharedWindowsAreImportedNotLiveAndRetainOriginalObservation()
    {
        var samples = Project("""
            {"rate_limits":{
              "seven_day":{"resets_at":1797230000,"used_percentage":100},
              "five_hour":{"used_percentage":23.5,"resets_at":1797168600}
            }}
            """);

        CollectionAssert.AreEqual(new[]
        {
            "ai.claude-statusline.quota.five_hour.remaining",
            "ai.claude-statusline.quota.five_hour.reset",
            "ai.claude-statusline.quota.seven_day.remaining",
            "ai.claude-statusline.quota.seven_day.reset"
        }, samples.Select(item => item.MetricId.Value).ToArray());
        var descriptors = ClaudeStatuslineProjection.Descriptors;
        Assert.AreEqual(4, descriptors.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            Assert.AreEqual(descriptors[i].Id, sample.MetricId);
            StringAssert.Contains(descriptors[i].DisplayName, "import");
            Assert.AreEqual(descriptors[i].ValueKind, sample.Value!.Value.Kind);
            Assert.AreEqual(i % 2 == 0 ? "%" : null, descriptors[i].Unit);
            Assert.AreEqual("Claude.Statusline.Import.v1", sample.Source);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(MetricConfidence.Measured, sample.Confidence);
            Assert.AreEqual(ObservedAt, sample.ObservedAt);
            Assert.AreEqual(i < 2 ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7), sample.WindowDuration);
        }
        Assert.AreEqual(76.5d, samples[0].Value!.Value.AsDouble());
        Assert.AreEqual(1797168600L, samples[1].Value!.Value.AsDateTimeOffset().ToUnixTimeSeconds());
        Assert.AreEqual(0d, samples[2].Value!.Value.AsDouble());
        Assert.AreEqual(1797230000L, samples[3].Value!.Value.AsDateTimeOffset().ToUnixTimeSeconds());
    }

    [TestMethod]
    public void ExpiredWindowAndAbsentWindowAreNotAssumedRefilled()
    {
        var samples = Project("""
            {"rate_limits":{
              "five_hour":{"used_percentage":99,"resets_at":1797159660},
              "seven_day":{"used_percentage":0,"resets_at":1797230000}
            }}
            """);
        Assert.AreEqual(2, samples.Count);
        Assert.AreEqual("ai.claude-statusline.quota.seven_day.remaining", samples[0].MetricId.Value);
        Assert.AreEqual(100d, samples[0].Value!.Value.AsDouble());
        Assert.AreEqual(0, Project("""{"rate_limits":{}}""").Count);
        Assert.AreEqual(0, Project("""{"rate_limits":{"seven_day":{"used_percentage":15,"resets_at":1797159599}}}""").Count);
        Assert.AreEqual(2, Project("""{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1797168600}}}""").Count);
    }

    [TestMethod]
    [DataRow("""[]""")]
    [DataRow("""{}""")]
    [DataRow("""{"rate_limits":null}""")]
    [DataRow("""{"rate_limits":{},"rate_limits":{}}""")]
    [DataRow("""{"rate_limits":{},"session_id":"private-canary"}""")]
    [DataRow("""{"rate_limits":{"model_scoped":[]}}""")]
    [DataRow("""{"rate_limits":{"spend_limit":{"used_percentage":10}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":null}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{},"five_hour":{"used_percentage":5,"resets_at":1797168600}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":15,"resets_at":1797168600},"seven_day":null}}""")]
    public void OnlyTheSanitizedShapeIsAccepted(string json)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => Project(json));
        Assert.IsFalse(error.Message.Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("""{"used_percentage":9}""")]
    [DataRow("""{"resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":-1,"resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":100.1,"resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":1e309,"resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":"5","resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":true,"resets_at":1797168600}""")]
    [DataRow("""{"used_percentage":5,"resets_at":1797168600000}""")]
    [DataRow("""{"used_percentage":5,"resets_at":1797230000}""")]
    [DataRow("""{"used_percentage":5,"resets_at":-1}""")]
    [DataRow("""{"used_percentage":5,"resets_at":1797168600.5}""")]
    [DataRow("""{"used_percentage":5,"resets_at":"1797168600"}""")]
    [DataRow("""{"used_percentage":5,"resets_at":1797168600,"id":"private-canary"}""")]
    [DataRow("""{"used_percentage":5,"used_percentage":6,"resets_at":1797168600}""")]
    public void InvalidWindowDoesNotProducePartialData(string window) =>
        OnlyTheSanitizedShapeIsAccepted("{\"rate_limits\":{\"five_hour\":" + window + "}}");

    [TestMethod]
    [DataRow("-1e-30")]
    [DataRow("100.00000000000000000000000000001")]
    [DataRow("99.99999999999999999999999999999")]
    [DataRow("1e-31")]
    [DataRow("1e-18")]
    [DataRow("0.0000000000001")]
    public void DoesNotRoundOverspecifiedPercentagesToFullOrEmpty(string percent) =>
        Assert.ThrowsExactly<JsonException>(() => Project(StatusPercent(percent)));

    [TestMethod]
    [DataRow("0.00000000000e-12", 100d)]
    [DataRow("99.999999999999", 1e-12d)]
    [DataRow("1e-12", 99.999999999999d)]
    public void RetainsScaledZeroAndAcceptedBoundaryValues(string percent, double expected) =>
        Assert.AreEqual(expected, Project(StatusPercent(percent))[0].Value!.Value.AsDouble());

    private static string StatusPercent(string percent) =>
        """{"rate_limits":{"five_hour":{"used_percentage":""" + percent + ""","resets_at":1797168600}}}""";

    private static IReadOnlyList<MetricSnapshot> Project(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ClaudeStatuslineProjection.Project(document.RootElement, ObservedAt, Now, new MetricScope());
    }
}
