#nullable enable

using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cerith.Telemetry.Tests.Providers.AI.GitHubCopilot.CopilotSdkQuotaCandidate;

namespace Cerith.Telemetry.Tests.Providers.AI.GitHubCopilot;

[TestClass]
public sealed class CopilotSdkQuotaCandidateTests
{
    private static readonly DateTimeOffset Receipt = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Receipt;
    }

    private const string Bucket = """
        {"entitlementRequests":100,"usedRequests":2,"isUnlimitedEntitlement":false,
         "overage":0,"overageAllowedWithExhaustedQuota":false,"usageAllowedWithExhaustedQuota":true,
         "remainingPercentage":43.25,"resetDate":"2026-10-28T00:15:43.579Z"}
        """;

    private static string Chat(string row) => "{\"quotaSnapshots\":{\"chat\":" + row + "}}";

    private static Task<Result> Read(string payload)
    {
        var scope = new MetricScope();
        return ObserveAsync(() => scope,
            _ => Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(payload)), new Clock());
    }

    [TestMethod]
    public async Task DeniedGrantDoesNotReadAndRotatedGrantDiscardsResult()
    {
        MetricScope? scope = null;
        int reads = 0;
        Task<ReadOnlyMemory<byte>> Get(CancellationToken _)
        {
            reads++;
            scope = new MetricScope();
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(Chat(Bucket)));
        }
        var denied = await ObserveAsync(() => scope, Get, new Clock());
        Assert.AreEqual(Outcome.NoGrant, denied.Outcome);
        Assert.AreEqual(0, reads);
        scope = new MetricScope();
        var changed = await ObserveAsync(() => scope, Get, new Clock());
        Assert.AreEqual(1, reads);
        Assert.AreEqual(Outcome.OwnerChanged, changed.Outcome);
        Assert.IsNull(changed.Chat.Reading);
    }

    [TestMethod]
    public async Task FailedGrantAndCallerCancellationNeverConsultTransport()
    {
        int calls = 0;
        Task<ReadOnlyMemory<byte>> Get(CancellationToken _)
        {
            calls++;
            return Task.FromResult<ReadOnlyMemory<byte>>(default);
        }
        var result = await ObserveAsync(() => throw new InvalidOperationException("private-canary"), Get, new Clock());
        Assert.AreEqual(Outcome.NoGrant, result.Outcome);
        Assert.IsFalse(result.ToString().Contains("private-canary", StringComparison.Ordinal));
        var stop = new CancellationToken(canceled: true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => ObserveAsync(() => new MetricScope(), Get, new Clock(), stop));
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task DistinctMetersNeverCombineBudgets()
    {
        var scope = new MetricScope();
        var body = Encoding.UTF8.GetBytes("{\"quotaSnapshots\":{\"premium_interactions\":" + Bucket +
            ",\"completions\":" + Bucket.Replace(":43.25", ":8") + "}}");
        var result = await ObserveAsync(() => scope, _ => Task.FromResult<ReadOnlyMemory<byte>>(body), new Clock());
        Assert.AreEqual(Kind.Absent, result.Chat.Kind);
        Assert.AreEqual(Outcome.Received, result.Outcome);
        Assert.AreNotEqual(result.Completions.Reading!.MetricId, result.Premium.Reading!.MetricId);
        Assert.AreEqual(43.25m, result.Premium.Reading.Value!.Value.AsDecimal());
        Assert.AreEqual(8m, result.Completions.Reading.Value!.Value.AsDecimal());
    }

    [TestMethod]
    public async Task FailureAndRevocationNeverRestorePreviousOrForwardAnError()
    {
        var scope = new MetricScope();
        Assert.AreEqual(Kind.Percent, (await Read(Chat(Bucket))).Chat.Kind);
        var failed = await ObserveAsync(() => scope, _ => throw new InvalidOperationException("private-canary"), new Clock());
        Assert.AreEqual(Outcome.Unavailable, failed.Outcome);
        Assert.IsNull(failed.Chat.Reading);
        Assert.IsFalse(failed.ToString().Contains("private-canary", StringComparison.Ordinal));
        var n = 0;
        var revoked = await ObserveAsync(() => ++n <= 2 ? scope : null, _ =>
            Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(Chat(Bucket))), new Clock());
        Assert.AreEqual(Outcome.OwnerChanged, revoked.Outcome);
        Assert.IsNull(revoked.Chat.Reading);
        using var stop = new CancellationTokenSource();
        var task = ObserveAsync(() => scope, _ =>
        {
            stop.Cancel();
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(Chat(Bucket)));
        }, new Clock(), stop.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => task);
    }

    [TestMethod]
    public async Task OmittedUnallocatedAndUnlimitedAreNotMeasuredZeroOrAdmission()
    {
        var empty = await Read("""{"quotaSnapshots":{}}""");
        Assert.AreEqual(Outcome.Received, empty.Outcome);
        Assert.AreEqual(Kind.Absent, empty.Chat.Kind);
        var unlimited = Bucket.Replace(":100", ":-1").Replace("Entitlement\":false", "Entitlement\":true");
        var zero = Bucket.Replace(":43.25", ":0");
        var noAllocation = zero.Replace(":100", ":0");
        var result = await Read("{\"quotaSnapshots\":{\"premium_interactions\":" + unlimited +
            ",\"chat\":" + noAllocation + ",\"completions\":" + zero + "}}");
        Assert.AreEqual(Kind.Unlimited, result.Premium.Kind);
        Assert.IsNull(result.Premium.Reading);
        Assert.AreEqual(Kind.NoAllocation, result.Chat.Kind);
        Assert.IsNull(result.Chat.Reading);
        Assert.AreEqual(Kind.Percent, result.Completions.Kind);
        Assert.AreEqual(0m, result.Completions.Reading!.Value!.Value.AsDecimal());
    }

    [TestMethod]
    [DataRow("\"2026-10-28T00:15:43.579Z\"")]
    [DataRow("\"2027-01-01T00:00:00Z\"")]
    [DataRow("null")]
    [DataRow(null)]
    public async Task CachedPossiblyMislabelledResetDoesNotCreateFreshnessOrAWindow(string? reset)
    {
        var reduced = Bucket[..Bucket.IndexOf(",\"resetDate\"", StringComparison.Ordinal)] +
            (reset is null ? "}" : ",\"resetDate\":" + reset + "}");
        var result = await Read(Chat(reduced));
        var point = result.Chat.Reading!;
        Assert.AreEqual(43.25m, point.Value!.Value.AsDecimal());
        Assert.AreEqual("ai.copilot-sdk-candidate.quota.chat.percent_remaining", point.MetricId.Value);
        Assert.AreEqual(Receipt, point.ObservedAt);
        Assert.AreEqual(MetricState.Stale, point.State);
        Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
        Assert.IsNull(point.WindowDuration);
        Assert.AreEqual(Kind.Absent, result.Premium.Kind);
    }

    [TestMethod]
    [DataRow(":100", ":-1")]
    [DataRow(":100", ":-2")]
    [DataRow("Entitlement\":false", "Entitlement\":true")]
    [DataRow(":43.25", ":null")]
    [DataRow(":43.25", ":100.000001")]
    [DataRow(":43.25", ":1e-100")]
    [DataRow(":43.25", ":-0.1")]
    [DataRow(":43.25", ":\"43\"")]
    [DataRow("remainingPercentage", "unused")]
    [DataRow(",\"resetDate\"", ",\"remainingPercentage\":3,\"resetDate\"")]
    [DataRow("2026-10-28T00:15:43.579Z", "2026-10-28")]
    [DataRow("\"overage\":0", "\"overage\":1e500")]
    [DataRow("\"overage\":0", "\"overage\":-1e-500")]
    [DataRow("\"overage\":0", "\"overage\":0,\"name\":\"private-canary\"")]
    public async Task RejectsLossyAndAmbiguousValuesWithoutPartialReadings(string original, string replacement)
    {
        var result = await Read("{\"quotaSnapshots\":{\"chat\":" + Bucket +
            ",\"completions\":" + Bucket.Replace(original, replacement) + "}}");
        Assert.AreEqual(Outcome.Invalid, result.Outcome);
        Assert.IsNull(result.Chat.Reading);
        Assert.IsFalse(result.ToString().Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RejectsWrongRouteExtraKeysDuplicatesAndOversize()
    {
        foreach (var payload in new[] { "{}", """{"quota_snapshots":{}}""", """{"quotaSnapshots":null}""",
            """{"quotaSnapshots":{},"quotaSnapshots":{}}""", """{"quotaSnapshots":{},"accountId":"private-canary"}""",
            Chat("null"), Chat("true"), Chat(Bucket).Replace("chat", "another"), Chat(Bucket).PadRight(MaximumBytes + 1) })
        {
            var result = await Read(payload);
            Assert.AreEqual(Outcome.Invalid, result.Outcome);
            Assert.IsFalse(result.ToString().Contains("private-canary", StringComparison.Ordinal));
        }
    }
}
