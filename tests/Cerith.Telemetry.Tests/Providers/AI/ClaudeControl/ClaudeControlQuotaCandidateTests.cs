#nullable enable

using System;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.ClaudeUsageReport;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cerith.Telemetry.Tests.Providers.AI.ClaudeControl.ClaudeControlQuotaCandidate;

namespace Cerith.Telemetry.Tests.Providers.AI.ClaudeControl;

[TestClass]
public sealed class ClaudeControlQuotaCandidateTests
{
    private static readonly DateTimeOffset Receipt = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Receipt;
    }

    private const string Sample = """
        {"rate_limits_available":true,"rate_limits":{
          "seven_day_opus":{"utilization":23.5,"utilization_precise":23.4,"resets_at":"2026-12-14T11:00:00Z"},
          "seven_day_sonnet":{"utilization":0,"resets_at":"2026-12-15T11:00:00.1234567Z"},
          "seven_day_oauth_apps":{"utilization":100,"utilization_precise":99.9,"resets_at":"2026-12-20T11:00:00Z"}}}
        """;

    private static Task<ReadOnlyMemory<byte>> Bytes(string data) =>
        Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(data));

    private static Task<Result> Read(string data)
    {
        var scope = new MetricScope();
        return ReadAsync(() => scope, (skip, _) => Bytes(skip ? data : "invalid"), new Clock());
    }

    [TestMethod]
    public async Task ModelsMatchReportNumbersButNeverShareIdsOrBorrowTheOAuthMeter()
    {
        using var report = JsonDocument.Parse("""
            {"limits":[
              {"kind":"weekly_scoped","model":"Opus","percent":23.5,"resets_at":"2026-12-14T11:00:00Z"},
              {"kind":"weekly_scoped","model":"Sonnet","percent":0,"resets_at":"2026-12-15T11:00:00.1234567Z"}
            ]}
            """);
        var expected = ClaudeUsageReportProjection.Project(report.RootElement, Receipt, Receipt, new MetricScope());
        var result = await Read(Sample);
        Assert.AreEqual(Outcome.Observed, result.Outcome);
        Assert.AreEqual(6, result.Samples.Count);
        Assert.AreEqual(4, expected.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.AreEqual(expected[i].Value, result.Samples[i].Value);
            Assert.AreNotEqual(expected[i].MetricId, result.Samples[i].MetricId);
        }

        Assert.AreEqual(0d, result.Samples[4].Value!.Value.AsDouble());
        var names = new[] { "opus", "sonnet", "oauth_apps" };
        for (int i = 0; i < result.Samples.Count; i++)
        {
            var point = result.Samples[i];
            var suffix = i % 2 == 0 ? "remaining" : "reset";
            Assert.AreEqual($"ai.claude-control-candidate.quota.seven_day_{names[i / 2]}.{suffix}", point.MetricId.Value);
            Assert.AreEqual(MetricState.Stale, point.State);
            Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
            Assert.AreEqual(Receipt, point.ObservedAt);
            Assert.AreEqual(TimeSpan.FromDays(7), point.WindowDuration);
        }
    }

    [TestMethod]
    public async Task AbsentUnavailableExpiredAndExplicitFractionalPercentAreDifferent()
    {
        var absent = await Read("""{"rate_limits_available":false,"rate_limits":null}""");
        Assert.AreEqual(Outcome.NotExposed, absent.Outcome);
        var unknown = await Read("""{"rate_limits_available":true,"rate_limits":null}""");
        Assert.AreEqual(Outcome.Unavailable, unknown.Outcome);
        var empty = await Read("""{"rate_limits_available":true,"rate_limits":{}}""");
        Assert.AreEqual(Outcome.NoData, empty.Outcome);
        var response = await Read("""
            {"rate_limits_available":true,"rate_limits":{
              "seven_day_opus":{"utilization":0.5,"resets_at":"2026-12-14T11:00:00Z"},
              "seven_day_sonnet":{"utilization":80,"resets_at":"2026-12-13T11:00:00Z"},
              "seven_day_oauth_apps":{"utilization":null,"utilization_precise":55.5,"resets_at":null}}}
            """);
        Assert.AreEqual(2, response.Samples.Count);
        Assert.AreEqual(99.5d, response.Samples[0].Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task DenialPreventsReadAndRotationOrFailureDiscardsTheAnswer()
    {
        var scope = new MetricScope();
        int calls = 0;
        Task<ReadOnlyMemory<byte>> Fetch(bool skip, CancellationToken _)
        {
            calls++;
            return Bytes(skip ? Sample : "invalid");
        }
        Assert.AreEqual(Outcome.NoGrant, (await ReadAsync(() => null, Fetch, new Clock())).Outcome);
        Assert.AreEqual(Outcome.NoGrant, (await ReadAsync(() => throw new InvalidOperationException(), Fetch, new Clock())).Outcome);
        await Assert.ThrowsAsync<OperationCanceledException>(() => ReadAsync(() => scope, Fetch, new Clock(), new(true)));
        Assert.AreEqual(0, calls);
        foreach (int revokeAt in new[] { 2, 3 })
        {
            int check = 0;
            var changed = await ReadAsync(() => ++check == revokeAt ? new MetricScope() : scope, Fetch, new Clock());
            Assert.AreEqual(Outcome.OwnerChanged, changed.Outcome);
            Assert.AreEqual(0, changed.Samples.Count);
        }
        Assert.AreEqual(2, calls);
        var failed = await ReadAsync(() => scope, (_, _) => throw new InvalidOperationException("private-canary"), new Clock());
        Assert.AreEqual(Outcome.Unavailable, failed.Outcome);
        Assert.IsFalse(failed.ToString().Contains("private-canary", StringComparison.Ordinal));
        using var stop = new CancellationTokenSource();
        var task = ReadAsync(() => scope, (_, _) =>
        {
            stop.Cancel();
            return Bytes(Sample);
        }, new Clock(), stop.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
    }

    [TestMethod]
    [DataRow("23.5", "-0.1")]
    [DataRow("23.5", "1e-13")]
    [DataRow("23.5", "100.000000000001")]
    [DataRow("23.5", "\"23.5\"")]
    [DataRow("23.5", "23.5,\"utilization\":20")]
    [DataRow("23.4", "101")]
    [DataRow("23.4", "23.4,\"private\":\"private-canary\"")]
    [DataRow("2026-12-20T11:00:00Z", "2026-12-20T11:00:00.0000001Z")]
    [DataRow("2026-12-20T11:00:00Z", "2026-12-20T11:00:00")]
    [DataRow("2026-12-20T11:00:00Z", "2026-12-20T11:00:00.12345678Z")]
    [DataRow("true", "false")]
    [DataRow("seven_day_opus", "seven_day_sonnet")]
    [DataRow("seven_day_opus", "model_scoped")]
    [DataRow("seven_day_oauth_apps", "extra_usage")]
    [DataRow("seven_day_sonnet", "session")]
    [DataRow("rate_limits_available", "behaviors")]
    [DataRow("rate_limits_available", "rate_limit_event")]
    public async Task RejectsWrongRouteExtraDataDuplicatesAndMalformedRows(string old, string replacement)
    {
        var bad = await Read(Sample.Replace(old, replacement, StringComparison.Ordinal));
        Assert.AreEqual(Outcome.Invalid, bad.Outcome);
        Assert.AreEqual(0, bad.Samples.Count);
    }

    [TestMethod]
    public async Task RejectsOversizeRatherThanParsingAPrefix()
    {
        var result = await Read(Sample.PadRight(4097));
        Assert.AreEqual(Outcome.Invalid, result.Outcome);
        Assert.AreEqual(0, result.Samples.Count);
    }
}
