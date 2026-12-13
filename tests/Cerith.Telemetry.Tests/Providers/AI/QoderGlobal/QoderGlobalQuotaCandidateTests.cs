#nullable enable

using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cerith.Telemetry.Tests.Providers.AI.QoderGlobal.QoderGlobalQuotaCandidate;

namespace Cerith.Telemetry.Tests.Providers.AI.QoderGlobal;

[TestClass]
public sealed class QoderGlobalQuotaCandidateTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeMilliseconds(1800000000000);
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At;
    }

    private const string Sample = """
        {"userId":"private-canary","expiresAt":1800000000001,"userType":"private-canary",
         "totalUsagePercentage":87,"isQuotaExceeded":false,"upgradeUrl":"private-canary",
         "userQuota":{"remaining":6.125,"total":10,"unit":"credits"},
         "addOnQuota":{"used":2,"remaining":0,"unit":"credits","detailUrl":"private-canary"},
         "orgResourcePackage":{"available":true,"cap":100,"used":10,"remaining":90,"unit":"credits"},
         "session":{"total_credits":55,"model_usage":{"private-canary":{"credits":55}}},
         "dedicatedResourcePackages":[{"id":"private-canary","unit":"credits","remaining":99}]}
        """;

    private static Grant Active() => new(id => id == "private-canary");
    private static Task<ReadOnlyMemory<byte>> Data(string body) =>
        Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(body));

    private static Task<Result> Read(string body)
    {
        var grant = Active();
        return ReadAsync(() => grant, _ => Data(body), new Clock());
    }

    [TestMethod]
    public async Task DeniedCancelledAndRotatedOwnersCannotReceiveSamples()
    {
        int calls = 0;
        var grant = Active();
        Task<ReadOnlyMemory<byte>> Get(CancellationToken _)
        {
            calls++;
            return Data(Sample);
        }
        Assert.AreEqual(Outcome.NoGrant, (await ReadAsync(() => null, Get, new Clock())).Outcome);
        Assert.AreEqual(Outcome.NoGrant, (await ReadAsync(() => throw new InvalidOperationException(), Get, new Clock())).Outcome);
        await Assert.ThrowsAsync<OperationCanceledException>(() => ReadAsync(() => grant, Get, new Clock(), new(true)));
        Assert.AreEqual(0, calls);
        foreach (var revokeAt in new[] { 2, 3 })
        {
            int check = 0;
            Grant Current() => ++check == revokeAt ? Active() : grant;
            var result = await ReadAsync(Current, Get, new Clock());
            Assert.AreEqual(Outcome.OwnerUnverified, result.Outcome);
            Assert.IsNull(result.Organization);
        }
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task ThreeIndependentPoolsDoNotBorrowFieldsOrTreatExpiryAsReset()
    {
        var result = await Read(Sample);
        Assert.AreEqual(Outcome.Received, result.Outcome);
        Assert.AreEqual(false, result.Exceeded);
        Assert.IsNull(result.Included!.Used);
        Assert.IsNull(result.AddOn!.Limit);
        Check(result.Included.Limit!, "included.total", 10m);
        Check(result.Included.Remaining!, "included.remaining", 6.125m);
        Check(result.AddOn.Remaining!, "add_on.remaining", 0m);
        Check(result.AddOn.Used!, "add_on.used", 2m);
        Check(result.Organization!.Limit!, "organization.cap", 100m);
        Check(result.Organization.Used!, "organization.used", 10m);
        Check(result.Organization.Remaining!, "organization.remaining", 90m);
        Assert.IsFalse(result.ToString().Contains("private-canary", StringComparison.Ordinal));

        static void Check(MetricSnapshot row, string suffix, decimal value)
        {
            Assert.AreEqual("ai.qoder-global-candidate.credits." + suffix, row.MetricId.Value);
            Assert.AreEqual(value, row.Value!.Value.AsDecimal());
            Assert.AreEqual("Qoder.Global.SdkCandidate.v1", row.Source);
            Assert.AreEqual(MetricState.Stale, row.State);
            Assert.AreEqual(MetricConfidence.Unknown, row.Confidence);
            Assert.AreEqual(At, row.ObservedAt);
            Assert.IsNull(row.WindowDuration);
        }
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("""{"session":{"total_credits":99}}""")]
    [DataRow("""{"userId":"private-canary","totalUsagePercentage":20,"session":{"total_credits":99}}""")]
    [DataRow("""{"userId":"private-canary","userQuota":{"remaining":9}}""")]
    [DataRow("""{"userId":"private-canary","userQuota":{"remaining":9,"unit":"tokens"}}""")]
    [DataRow("""{"userId":"private-canary","orgResourcePackage":{"unit":"credits","remaining":23}}""")]
    public async Task NoAccountMeterDoesNotImplyZero(string input) =>
        Assert.AreEqual(new Result(Outcome.Unavailable), await Read(input));

    [TestMethod]
    public async Task UnsupportedOrUnavailablePoolsDoNotContaminateOthers()
    {
        var changed = Sample.Replace("\"available\":true", "\"available\":false", StringComparison.Ordinal)
            .Replace("\"total\":10,\"unit\":\"credits\"", "\"total\":10,\"unit\":\"usd\"", StringComparison.Ordinal);
        var result = await Read(changed);
        Assert.AreEqual(Outcome.Received, result.Outcome);
        Assert.IsNull(result.Organization);
        Assert.IsNull(result.Included);
        Assert.AreEqual(0m, result.AddOn!.Remaining!.Value!.Value.AsDecimal());
    }

    [TestMethod]
    [DataRow("\"userId\":\"private-canary\",", "", Outcome.OwnerUnverified)]
    [DataRow("private-canary", "unrelated", Outcome.OwnerUnverified)]
    [DataRow("1800000000001", "1800000000000", Outcome.Expired)]
    [DataRow("1800000000001", "1800000000", Outcome.Expired)]
    [DataRow("1800000000001", "\"1800000000001\"", Outcome.Invalid)]
    [DataRow("\"userId\":", "\"us\\u0065rId\":\"different\",\"userId\":", Outcome.Invalid)]
    [DataRow("\"userQuota\":", "\"usage_error\":\"private-canary\",\"userQuota\":", Outcome.Invalid)]
    [DataRow("6.125", "6.125,\"remaining\":9", Outcome.Invalid)]
    [DataRow("6.125", "-1", Outcome.Invalid)]
    [DataRow("6.125", "10.1", Outcome.Invalid)]
    [DataRow("\"isQuotaExceeded\":false", "\"isQuotaExceeded\":true", Outcome.Invalid)]
    [DataRow("6.125", "1e-80", Outcome.Invalid)]
    [DataRow("6.125", "9007199254740993", Outcome.Invalid)]
    [DataRow("6.125", "false", Outcome.Invalid)]
    [DataRow("\"cap\":100", "\"total\":100", Outcome.Invalid)]
    [DataRow("\"available\":true", "\"available\":1", Outcome.Invalid)]
    public async Task UnsafeResultsNeverLeakPartialRows(string before, string after, object outcome)
    {
        var result = await Read(Sample.Replace(before, after, StringComparison.Ordinal));
        Assert.AreEqual(new Result((Outcome)outcome), result);
    }

    [TestMethod]
    public async Task EmptyBalancesAndGrantFailureAreNotSessionData()
    {
        const string input = """
            {"userId":"private-canary","isQuotaExceeded":true,"userQuota":{"remaining":0,"unit":"credits"}}
            """;
        var empty = await Read(input);
        Assert.AreEqual(true, empty.Exceeded);
        Assert.AreEqual(0m, empty.Included!.Remaining!.Value!.Value.AsDecimal());
        var grant = new Grant(_ => throw new InvalidOperationException("private-canary"));
        Assert.AreEqual(new Result(Outcome.OwnerUnverified), await ReadAsync(() => grant, _ => Data(input), new Clock()));
    }

    [TestMethod]
    public async Task BoundedErrorsDoNotReplayOrEcho()
    {
        var grant = Active();
        Assert.AreEqual(Outcome.Invalid, (await Read(Sample.PadRight(MaximumBytes + 1))).Outcome);
        Assert.AreEqual(Outcome.Invalid, (await Read("{\"usage\":" + Sample + "}")).Outcome);
        var failed = await ReadAsync(() => grant, _ => throw new InvalidOperationException("private-canary"), new Clock());
        Assert.AreEqual(new Result(Outcome.Unavailable), failed);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ReadAsync(() => grant, _ =>
        {
            stop.Cancel();
            return Data(Sample);
        }, new Clock(), stop.Token));
    }
}
