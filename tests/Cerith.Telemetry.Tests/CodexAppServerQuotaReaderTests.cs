#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cerith.TelemetryService.CodexAppServerQuotaReader;

namespace Cerith.Telemetry.Tests;

// Hand-built from the pinned v2 schema. No client, account, profile or provider endpoint.
[TestClass]
public sealed class CodexAppServerQuotaReaderTests
{
    private static readonly DateTimeOffset When = DateTimeOffset.FromUnixTimeSeconds(1800000000);
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Utc = When;
        public override DateTimeOffset GetUtcNow() => Utc;
    }

    private const string Owner = "synthetic-account-canary";
    private const string Version = "0.177.4";
    private const string Bucket = """
        {"limitId":"codex","limitName":null,"normalModelSlug":null,
         "primary":{"usedPercent":35,"resetsAt":1800000030,"windowDurationMins":300},
         "secondary":{"usedPercent":100,"resetsAt":1800003600,"windowDurationMins":10080},
         "credits":{"unlimited":true,"balance":"ignored-canary"},
         "individualLimit":{"remainingPercent":99},"spendControlReached":true}
        """;

    private static string Good(string id) => $$$$"""
        {"id":"{{{{id}}}}","result":{"accountId":"{{{{Owner}}}}","ordinaryUsageAllowed":false,
          "rateLimits":{{{{Bucket}}}},"rateLimitsByLimitId":{
            "other":{"limitId":"other","primary":{"usedPercent":1}},"codex":{{{{Bucket}}}}},
          "rateLimitResetCredits":{"availableCount":2,"credits":null}}}
        """;

    private static string Id(ReadOnlyMemory<byte> request)
    {
        using var doc = JsonDocument.Parse(request);
        return doc.RootElement.GetProperty("id").GetString()!;
    }

    private static Lease Channel(Func<string, string> reply, string version = Version,
        CancellationToken revoked = default) =>
        new(version, Owner, revoked, (message, _) =>
            Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(reply(Id(message)))));

    private static async Task<CodexQuotaPoint[]> Points(Func<string, string> reply)
    {
        var channel = Channel(reply);
        return (await ReadAsync(() => channel, new Clock())).Reading.Points;
    }

    private static void Empty(Observation result, string code)
    {
        Assert.IsNull(result.Scope);
        Assert.AreEqual(8, result.Reading.Points.Length);
        Assert.IsTrue(result.Reading.Points.All(p => p.Value is null && p.ErrorCode == code));
    }

    [TestMethod]
    public async Task ExactlyOneCorrelatedLimitReadPreservesReportedUnitsAndIndependentSignals()
    {
        var clock = new Clock();
        int calls = 0;
        string? sent = null;
        var lease = new Lease(Version, Owner, default, (message, _) =>
        {
            calls++;
            sent = Encoding.UTF8.GetString(message.Span);
            clock.Utc = When.AddSeconds(1);
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(Good(Id(message))));
        });
        var result = await ReadAsync(() => lease, clock);
        Assert.AreEqual(1, calls);
        Assert.IsNotNull(sent);
        using var request = JsonDocument.Parse(sent);
        var root = request.RootElement;
        Assert.AreEqual(3, root.GetPropertyCount());
        Assert.IsTrue(Guid.TryParseExact(root.GetProperty("id").GetString(), "N", out _));
        Assert.AreEqual("account/rateLimits/read", root.GetProperty("method").GetString());
        var parameters = root.GetProperty("params");
        Assert.AreEqual(1, parameters.GetPropertyCount());
        Assert.IsTrue(parameters.GetProperty("excludeResetCreditDetails").GetBoolean());
        Assert.AreEqual(clock.Utc, result.ObservedAt);
        Assert.AreSame(lease.Scope, result.Scope);
        var p = result.Reading.Points;
        Assert.AreEqual(8, p.Length);
        Assert.IsTrue(p.All(x => x.State == MetricState.Fresh));
        Assert.AreEqual(65d, p[0].Value!.Value.AsDouble());
        Assert.AreEqual(0d, p[1].Value!.Value.AsDouble());
        Assert.AreEqual(When.AddSeconds(30), p[2].Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(When.AddHours(1), p[3].Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(TimeSpan.FromHours(5), p[4].Value!.Value.AsTimeSpan());
        Assert.AreEqual(TimeSpan.FromDays(7), p[5].Value!.Value.AsTimeSpan());
        Assert.IsFalse(p[6].Value!.Value.AsBoolean());
        Assert.AreEqual(2L, p[7].Value!.Value.AsInt64());
        Assert.IsFalse((sent + lease + result + JsonSerializer.Serialize(lease)).Contains("canary", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NoGrantWrongVersionOrRevokedNeverDispatch()
    {
        int calls = 0;
        string Reply(string id) { calls++; return Good(id); }
        var wrong = Channel(Reply, "0.177.3");
        var gone = Channel(Reply, revoked: new CancellationToken(true));
        var clock = new Clock();
        Empty(await ReadAsync(() => null, clock), "channel_unavailable");
        Empty(await ReadAsync(() => wrong, clock), "unsupported_version");
        Empty(await ReadAsync(() => gone, clock), "channel_unavailable");
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            ReadAsync(() => wrong, clock, new CancellationToken(true)));
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task SameWorkspaceDifferentLeaseDiscardsInFlightResponse()
    {
        Lease? current = null;
        current = Channel(id => { current = Channel(Good); return Good(id); });
        Empty(await ReadAsync(() => current, new Clock()), "owner_changed");
        using var revoke = new CancellationTokenSource();
        var revoked = Channel(id => { revoke.Cancel(); return Good(id); }, revoked: revoke.Token);
        Empty(await ReadAsync(() => revoked, new Clock()), "owner_changed");
    }

    [TestMethod]
    public async Task NullOwnerGateMismatchSparseEventsAndErrorsCannotPublishOrEcho()
    {
        foreach (var reply in new Func<string, string>[]
        {
            id => Good(id).Replace(Owner, "other-account"),
            id => Good(id).Replace("false", "null"),
            id => Good(id).Replace("false", "0"),
            id => Good(id).Replace(Owner, @"\uD800"),
            id => Good(id).Replace(@"""accountId"":", @"""accountId"":null,""accountId"":"),
            id => Good(id).Replace(@"""codex"":{", @"""other-bucket"":{"),
            id => Good(id).Replace(@"""limitId"":""codex""", @"""limitId"":""other"""),
            id => Good(id).Replace(@"""normalModelSlug"":null", @"""normalModelSlug"":""other"""),
            id => Good(id).Replace(@"""rateLimits"":", @"""rateLimits"":{""limitId"":""codex""},""notMain"":"),
            id => Good("not-the-request"),
            id => $$$"""{"id":"{{{id}}}","error":{"code":-1,"message":"private-canary"}}""",
            id => """{"method":"account/rateLimits/updated","params":{"rateLimits":{"limitId":"codex"}}}""",
            id => """{"method":"account/updated","params":{}}""",
            id => new string('x', 1024 * 1024 + 1),
            id => throw new IOException("private-canary"),
            id => throw new TimeoutException("private-canary"),
            id => "{"
        })
        {
            var points = await Points(reply);
            Assert.AreEqual(8, points.Length);
            Assert.IsTrue(points.All(p => p.Value is null && p.ErrorCode is not null &&
                !p.ErrorCode.Contains("canary", StringComparison.Ordinal)));
        }
    }

    [TestMethod]
    public async Task NoDurationGuessingNoBankedCountFromCreditDetailsAndNoStaleResurrection()
    {
        int requests = 0;
        var channel = Channel(id => (++requests) switch
        {
            1 => Good(id),
            2 => Good(id).Replace(":1800000030", ":1800000000").Replace(":10080", ":null").Replace(":1800003600", ":null")
                .Replace(@"""availableCount"":2", @"""availableCount"":null"),
            _ => throw new IOException()
        });
        var clock = new Clock();
        var first = await ReadAsync(() => channel, clock);
        Assert.AreEqual(8, first.Reading.Points.Count(p => p.Value.HasValue));
        var p = (await ReadAsync(() => channel, clock)).Reading.Points;
        foreach (var i in new[] { 0, 2, 4 }) Assert.AreEqual("reset_elapsed", p[i].ErrorCode);
        Assert.AreEqual(0d, p[1].Value!.Value.AsDouble());
        foreach (var i in new[] { 3, 5, 6, 7 }) Assert.AreEqual(MetricState.Unavailable, p[i].State);
        Empty(await ReadAsync(() => channel, clock), "transport_failure");
        Assert.AreEqual(3, requests);
    }

    [TestMethod]
    [DataRow(":35", ":35.5", 0)]
    [DataRow(":35", ":1e-999", 0)]
    [DataRow(":35", ":101", 0)]
    [DataRow(":35", ":-1", 0)]
    [DataRow(":300", ":0", 4)]
    [DataRow(":300", ":9223372036854775807", 4)]
    [DataRow(":1800000030", ":9223372036854775807", 2)]
    [DataRow(":1800000030", ":true", 2)]
    [DataRow("Count\":2", "Count\":-1", 7)]
    public async Task RejectsMalformedFieldWithoutDamagingTheOtherWindow(string old, string malformed, int index)
    {
        var p = await Points(id => Good(id).Replace(old, malformed));
        Assert.AreEqual(MetricState.Error, p[index].State);
        Assert.IsNull(p[index].Value);
        Assert.AreEqual(0d, p[1].Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task PreservesUnusualMinuteLengthsAndRealZeroCount()
    {
        var p = await Points(id => Good(id).Replace(":300", ":17").Replace(@"""availableCount"":2", @"""availableCount"":0"));
        Assert.AreEqual(TimeSpan.FromMinutes(17), p[4].Value!.Value.AsTimeSpan());
        Assert.AreEqual(0L, p[7].Value!.Value.AsInt64());
    }

    [TestMethod]
    public async Task ReplayedResponseCannotBecomeANewObservation()
    {
        string? recorded = null;
        var lease = Channel(id => recorded ??= Good(id));
        var clock = new Clock();
        var original = await ReadAsync(() => lease, clock);
        Assert.IsNotNull(original.Scope);
        clock.Utc = When.AddSeconds(1);
        Empty(await ReadAsync(() => lease, clock), "protocol_invalid");
    }

    [TestMethod]
    public async Task HungTransportIsAbandonedOnRevocationAndLateOwnerErrorsStayPrivate()
    {
        using var revoke = new CancellationTokenSource();
        var pending = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new Lease(Version, Owner, revoke.Token, (_, _) => pending.Task);
        var read = ReadAsync(() => lease, new Clock());
        revoke.Cancel();
        Empty(await read.WaitAsync(TimeSpan.FromSeconds(2)), "owner_changed");
        pending.SetResult(Encoding.UTF8.GetBytes(Good("late")));

        int generations = 0;
        var valid = Channel(Good);
        Empty(await ReadAsync(() => ++generations == 1 ? valid : throw new IOException("private-canary"),
            new Clock()), "owner_changed");
    }

    [TestMethod]
    public async Task ForeignBucketCannotOverrideOrdinaryAndOnlyTheSummaryCountIsAdmissible()
    {
        var ambiguous = Channel(id => Good(id).Replace(@"""limitId"":""other""", @"""limitId"":""codex"""));
        Empty(await ReadAsync(() => ambiguous, new Clock()), "bucket_ambiguous");
        var p = await Points(id => Good(id).Replace(@"""credits"":null", @"""credits"":[{""id"":""private-canary""}]"));
        Assert.AreEqual("invalid_reset_summary", p[7].ErrorCode);
        Assert.AreEqual(65d, p[0].Value!.Value.AsDouble());
    }
}
