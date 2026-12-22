#nullable enable

using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ClaudeStatusLineRelayTests
{
    private static readonly StatusLineRelay Route = StatusLineRelay.Claude;
    private static readonly DateTimeOffset At = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private static readonly MetricId Five = new("ai.claude-callback.quota.five_hour.remaining");
    private static readonly MetricId Week = new("ai.claude-callback.quota.seven_day.remaining");
    private string _local = "";

    [TestInitialize]
    public void Start() => _local = Directory.CreateTempSubdirectory("cerith-callback-").FullName;

    [TestCleanup]
    public void Finish() => Directory.Delete(_local, true);

    private static byte[] Frame(DateTimeOffset at, decimal five = 23.5m, decimal week = 75m) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            rate_limits = new
            {
                five_hour = new { used_percentage = five, resets_at = at.AddMinutes(10).ToUnixTimeSeconds() },
                seven_day = new { used_percentage = week, resets_at = at.AddDays(1).ToUnixTimeSeconds() }
            }
        });

    [TestMethod]
    public async Task ManualAndAbsentGrantsNeverReadStdinOrStartTheListener()
    {
        Assert.IsTrue(ManualQuota.IsCallbackGrant(Route.Grant));
        Assert.IsFalse(ManualQuota.IsCallbackGrant("claude-statusline"));
        Assert.IsFalse(ManualQuota.IsGrant(Route.Grant));
        Assert.IsFalse(QuotaImport.Routes.Any(r => r.Grant == Route.Grant));
        Assert.IsFalse(ManualQuota.IsCallback(Five, "Claude.Statusline.Import.v1"));
        Assert.IsFalse(ManualQuota.IsCallback(new(Five.Value + ".other"), Route.Source));
        var settings = SourcePermissions.Load(_local);
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        foreach (var ids in new[] { Array.Empty<string>(), new[] { "claude-statusline", "claude-usage-report" } })
        {
            settings = settings.Save(ids);
            using var input = new MemoryStream(Frame(At));
            Assert.AreEqual(2, await StatusLineRelay.CommandAsync(["--statusline", Route.Grant], input, _local));
            Assert.AreEqual(2, await StatusLineRelay.CommandAsync(["--statusline", "claude-statusline"], input, _local));
            Assert.AreEqual(0L, input.Position);
            await Route.RunAsync(registry, bus, _local, CancellationToken.None, Guid.NewGuid().ToString("N"))
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(0, registry.GetSnapshot().Count);
        }
    }

    [TestMethod]
    public void OnlyThePublicWindowScalarsLeaveTheCommand()
    {
        using var doc = JsonDocument.Parse("""
            {"session_id":"private-id","transcript_path":"private-path","model":{"id":"private-model"},
             "context_window":{"used_percentage":49},"rate_limits":{"spend_limit":{"used_usd":999},
             "model_scoped":[{"display_name":"Fable","utilization":95,"resets_at":"2026-12-14T11:00:00Z"}],
             "five_hour":{"used_percentage":23.5,"resets_at":1797168600,"tag":"private-extra"}}}
            """);
        var wire = Route.Filter(doc.RootElement, At);
        Assert.AreEqual("""{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1797168600}}}""",
            Encoding.UTF8.GetString(wire));
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(wire, At);
        Assert.AreEqual(2, state.Read(At).Count(r => r.State == MetricState.Stale));
        Assert.IsTrue(state.Read(At).Where(r => r.MetricId.Value.Contains("seven_day", StringComparison.Ordinal))
            .All(r => r.State == MetricState.Unavailable && r.Value is null));
        using var gateway = JsonDocument.Parse("""{"rate_limits":{"spend_limit":{"used_percentage":89}}}""");
        state.Receive(Route.Filter(gateway.RootElement, At), At);
        Assert.IsTrue(state.Read(At).All(r => r.Value is null && r.State == MetricState.Unavailable));
    }

    [TestMethod]
    [DataRow("five_hour", "seven_day", """{"used_percentage":101,"resets_at":1797168600}""")]
    [DataRow("seven_day", "five_hour", """{"used_percentage":75,"resets_at":"private"}""")]
    [DataRow("five_hour", "seven_day", "null")]
    [DataRow("seven_day", "five_hour", """{"used_percentage":75}""")]
    public void OneMalformedInputWindowWithdrawsOnlyItsOwnValues(string badKey, string goodKey, string bad)
    {
        var clock = new MonotonicClock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        var original = Frame(At);
        state.Receive(original, At);
        var before = state.Read(At);
        var raw = JsonNode.Parse(original)!;
        raw["rate_limits"]![badKey] = JsonNode.Parse(bad);
        using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(raw));

        clock.Elapsed = TimeSpan.FromMinutes(1);
        var filtered = Route.ReadFrame(input, At.AddMinutes(1));
        using var projected = JsonDocument.Parse(filtered);
        Assert.AreEqual(1, projected.RootElement.GetProperty("rate_limits").GetPropertyCount());
        state.Receive(filtered, At.AddMinutes(1));
        var after = state.Read(At.AddMinutes(1));
        foreach (var old in before)
        {
            var current = after.Single(row => row.MetricId == old.MetricId);
            if (old.MetricId.Value.Contains(goodKey, StringComparison.Ordinal))
                Assert.AreSame(old, current, "A sibling error must not refresh an unchanged receipt.");
            else
                Assert.IsNull(current.Value, "Neither the old percentage nor its reset may survive.");
        }

        // A redraw of the same original values cannot bring the withdrawn pair back.
        state.Receive(original, At.AddMinutes(1));
        Assert.IsTrue(state.Read(At.AddMinutes(1)).Where(row =>
            row.MetricId.Value.Contains(badKey, StringComparison.Ordinal)).All(row => row.Value is null));
    }

    [TestMethod]
    [DataRow("five_hour", 18000, "seven_day")]
    [DataRow("seven_day", 604800, "five_hour")]
    public void FutureResetIsIsolatedBeforeItReachesTheWire(string badKey, int seconds, string goodKey)
    {
        var clock = new MonotonicClock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        var original = Frame(At);
        state.Receive(original, At);
        var before = state.Read(At);
        var received = At.AddMinutes(1);
        clock.Elapsed = TimeSpan.FromMinutes(1);
        var raw = JsonNode.Parse(original)!;
        var bad = raw["rate_limits"]![badKey]!;
        bad["resets_at"] = received.AddSeconds(seconds).ToUnixTimeSeconds();
        var good = raw["rate_limits"]![goodKey]!;
        var goodBytes = good.ToJsonString();
        using var onBoundary = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(raw));
        CollectionAssert.AreEquivalent(new[] { "five_hour", "seven_day" }, WindowKeys(Route.ReadFrame(onBoundary, received)));

        bad["resets_at"] = received.AddSeconds(seconds + 1).ToUnixTimeSeconds();
        var unfiltered = JsonSerializer.SerializeToUtf8Bytes(raw);
        raw["session_id"] = "do-not-forward";
        using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(raw));
        var wire = Route.ReadFrame(input, received);
        Assert.AreEqual("{\"rate_limits\":{\"" + goodKey + "\":" + goodBytes + "}}", Encoding.UTF8.GetString(wire));
        state.Receive(wire, received);
        var after = state.Read(received);
        foreach (var old in before)
        {
            var current = after.Single(row => row.MetricId == old.MetricId);
            if (old.MetricId.Value.Contains(goodKey, StringComparison.Ordinal))
                Assert.AreSame(old, current, "A sibling error must not refresh the original receipt.");
            else
                Assert.IsTrue(current.Value is null && current.State == MetricState.Unavailable);
        }
        state.Receive(original, received);
        Assert.IsTrue(state.Read(received).Where(row => row.MetricId.Value.Contains(badKey, StringComparison.Ordinal))
            .All(row => row.Value is null), "Replaying an identical withdrawn receipt cannot restore it.");

        // Someone who skips the raw-input filter still cannot introduce an invalid timestamp.
        state.Receive(unfiltered, received);
        Assert.IsTrue(state.Read(received).All(row => row.Value is null && row.ErrorCode == "callback_invalid"));

        static string[] WindowKeys(byte[] frame)
        {
            using var doc = JsonDocument.Parse(frame);
            return doc.RootElement.GetProperty("rate_limits").EnumerateObject().Select(p => p.Name).ToArray();
        }
    }

    [TestMethod]
    public void BothFutureResetsRejectTheWholeRawEvent()
    {
        var raw = JsonNode.Parse(Frame(At))!;
        raw["rate_limits"]!["five_hour"]!["resets_at"] = At.AddHours(5).AddSeconds(1).ToUnixTimeSeconds();
        raw["rate_limits"]!["seven_day"]!["resets_at"] = At.AddDays(7).AddSeconds(1).ToUnixTimeSeconds();
        using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(raw));
        Assert.ThrowsExactly<JsonException>(() => Route.ReadFrame(input, At));
    }

    [TestMethod]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":1,"resets_at":1797168600,"private":"extra"}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":-1,"resets_at":1797168600}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":100.000000000001,"resets_at":1797168600}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":1e-14,"resets_at":1797168600}}}""")]
    [DataRow("""{"rate_limits":{"five_hour":{"used_percentage":10,"resets_at":1797799999}}}""")]
    [DataRow("""{"rate_limits":{},"rate_limits":{}}""")]
    [DataRow("""{"rate_limits":{},"other":"private"}""")]
    [DataRow("{}")]
    [DataRow("")]
    public void BadWireCannotRetainOldDataOrIntroduceArbitraryFields(string input)
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        state.Receive(Encoding.UTF8.GetBytes(input), At);
        Assert.IsTrue(state.Read(At).All(r => r.State == MetricState.Error && r.Value is null && r.ErrorCode == "callback_invalid"));
    }

    private sealed class MonotonicClock : TimeProvider
    {
        internal TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    [TestMethod]
    public void RollbackBeforeTheFirstExpiryCannotPostponeAResetOrTheReceiptLifetime()
    {
        var clock = new MonotonicClock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        state.Receive(Frame(At), At);
        clock.Elapsed = TimeSpan.FromMinutes(9);
        Assert.IsTrue(state.Read(At.AddMinutes(9)).All(row => row.Value is not null));
        clock.Elapsed = TimeSpan.FromMinutes(10);
        state.Receive(Frame(At), At.AddMinutes(2)); // Redraw after the UTC clock moved back.
        Assert.IsNull(state.Read(At.AddMinutes(2)).Single(row => row.MetricId == Five).Value);
        Assert.AreEqual(At, state.Read(At.AddMinutes(2)).Single(row => row.MetricId == Week).ObservedAt);

        clock.Elapsed = TimeSpan.FromMinutes(15);
        state.Receive(Frame(At), At.AddMinutes(7));
        Assert.IsTrue(state.Read(At.AddMinutes(7)).All(row => row.Value is null));

        clock.Elapsed = TimeSpan.FromMinutes(16);
        state.Receive(Frame(At.AddMinutes(8), 49m), At.AddMinutes(8));
        var changed = state.Read(At.AddMinutes(8)).Single(row => row.MetricId == Five);
        Assert.AreEqual(51d, changed.Value!.Value.AsDouble());
        Assert.AreEqual(At.AddMinutes(8), changed.ObservedAt);
        clock.Elapsed = TimeSpan.FromMinutes(26);
        Assert.IsNull(state.Read(At.AddMinutes(9)).Single(row => row.MetricId == Five).Value);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RedrawAtResetCannotResurrectAMeterAfterRollback(bool publish)
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        if (publish) Assert.IsNull(state.Read(At.AddMinutes(10)).Single(row => row.MetricId == Five).Value);
        state.Receive(Frame(At), At.AddMinutes(10));
        state.Receive(Frame(At), At.AddMinutes(9));
        Assert.IsNull(state.Read(At.AddMinutes(9)).Single(row => row.MetricId == Five).Value);
        Assert.IsNotNull(state.Read(At.AddMinutes(9)).Single(row => row.MetricId == Week).Value);
        state.Receive(Frame(At, 49m), At.AddMinutes(9)); // Changed amount, same reset already crossed.
        Assert.AreEqual("callback_expired", state.Read(At.AddMinutes(9)).Single(row => row.MetricId == Five).ErrorCode);
        state.Receive(Frame(At.AddMinutes(9), 49m), At.AddMinutes(9)); // New explicit reset, now usable.
        Assert.AreEqual(51d, state.Read(At.AddMinutes(9)).Single(row => row.MetricId == Five).Value!.Value.AsDouble());
        Assert.IsTrue(state.Read(At.AddMinutes(9)).All(row => row.Value is not null));
    }

    [TestMethod]
    public void FirstCallbackAlreadyAtResetReportsExpiredInsteadOfWaiting()
    {
        var received = At.AddMinutes(10);
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        Assert.IsTrue(state.Read(received).All(row => row.ErrorCode == "callback_waiting"));
        var original = Frame(At);
        using var input = new MemoryStream(original);
        state.Receive(Route.ReadFrame(input, received), received);

        var rows = state.Read(received);
        Assert.IsTrue(rows.Where(row => row.MetricId.Value.Contains("five_hour", StringComparison.Ordinal))
            .All(row => row.Value is null && row.State == MetricState.Unavailable && row.ErrorCode == "callback_expired"));
        Assert.AreEqual(25d, rows.Single(row => row.MetricId == Week).Value!.Value.AsDouble());
    }

    [TestMethod]
    public void FirstCallbackAlreadyAtResetCannotBeReplayedAfterClockCorrection()
    {
        var received = At.AddMinutes(10);
        var earlier = received.AddSeconds(-1);
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        var original = Frame(At);
        using (var input = new MemoryStream(original))
            state.Receive(Route.ReadFrame(input, received), received);
        using (var redraw = new MemoryStream(original))
            state.Receive(Route.ReadFrame(redraw, earlier), earlier);

        Assert.IsNull(state.Read(earlier).Single(row => row.MetricId == Five).Value);
        state.Receive(Frame(earlier, five: 100m), earlier);
        Assert.AreEqual(0d, state.Read(earlier).Single(row => row.MetricId == Five).Value!.Value.AsDouble());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExpiredDeliveryDoesNotReplaceTheLastWithdrawnReading(bool explicitlyWithdraw)
    {
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        var valid = Frame(At, five: 35m);
        var expired = Frame(At.AddMinutes(-10), five: 80m);
        state.Receive(valid, At);
        Assert.AreEqual(65d, state.Read(At).Single(row => row.MetricId == Five).Value!.Value.AsDouble());

        if (explicitlyWithdraw)
            state.Receive("""{"rate_limits":{}}"""u8.ToArray(), At.AddSeconds(1));
        state.Receive(expired, At.AddSeconds(2));
        state.Receive(valid, At.AddSeconds(3));
        Assert.IsNull(state.Read(At.AddSeconds(3)).Single(row => row.MetricId == Five).Value,
            "An expired delivery is not a newer usable window.");

        state.Receive(expired, At.AddSeconds(-1));
        Assert.IsNull(state.Read(At.AddSeconds(-1)).Single(row => row.MetricId == Five).Value,
            "Replaying an expired delivery after a clock correction cannot revive it either.");
        state.Receive(Frame(At.AddSeconds(-1), five: 20m), At.AddSeconds(-1));
        Assert.AreEqual(80d, state.Read(At.AddSeconds(-1)).Single(row => row.MetricId == Five).Value!.Value.AsDouble());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AResetThatWasReachedCannotReviveWithADifferentPercentage(bool expireOnRead)
    {
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        var basis = At.AddMinutes(-10); // five-hour reset exactly at At
        if (expireOnRead)
        {
            state.Receive(Frame(basis, five: 80), At.AddSeconds(-5));
            Assert.IsNotNull(state.Read(At.AddSeconds(-5)).Single(r => r.MetricId == Five).Value);
            Assert.IsNull(state.Read(At).Single(r => r.MetricId == Five).Value);
        }
        else
        {
            state.Receive(Frame(basis, five: 80), At);
            state.Receive(Frame(basis, five: 81), At.AddSeconds(2));
        }

        var corrected = At.AddSeconds(-1);
        // Same official reset, original or changed percentage. The other window is a new, usable report.
        foreach (var used in new[] { 80m, 82m })
        {
            state.Receive(Frame(basis, five: used, week: 64), corrected);
            var rows = state.Read(corrected);
            Assert.AreEqual("callback_expired", rows.Single(r => r.MetricId == Five).ErrorCode);
            Assert.IsNull(rows.Single(r => r.MetricId == Five).Value);
            Assert.AreEqual(36d, rows.Single(r => r.MetricId == Week).Value!.Value.AsDouble());
        }
        state.Receive(Frame(corrected, five: 0), corrected);
        Assert.AreEqual(100d, state.Read(corrected).Single(r => r.MetricId == Five).Value!.Value.AsDouble());
        state.Receive(Frame(basis, five: 81), corrected);
        Assert.IsNull(state.Read(corrected).Single(r => r.MetricId == Five).Value);
    }

    [TestMethod]
    public void AClockCorrectionCanProduceAnEarlierDistinctFutureReset()
    {
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        var jump = At.AddDays(100);
        state.Receive(Frame(jump.AddMinutes(-10), five: 80), jump);
        Assert.IsNull(state.Read(jump).Single(r => r.MetricId == Five).Value);
        state.Receive(Frame(At, five: 40), At);
        Assert.AreEqual(60d, state.Read(At).Single(r => r.MetricId == Five).Value!.Value.AsDouble());
    }

    [TestMethod]
    public void ManyDistinctExpiredResetsDoNotMakeAnEvictedWindowUsable()
    {
        var state = new StatusLineRelay.Receipts(Route, new MonotonicClock());
        for (var n = 0; n < 32; n++)
        {
            var reset = At.AddSeconds(n);
            state.Receive(Frame(reset.AddMinutes(-10)), reset);
        }
        var corrected = At.AddSeconds(-1);
        state.Receive(Frame(At.AddMinutes(-10), five: 41, week: 24), corrected);
        var rows = state.Read(corrected);
        Assert.IsNull(rows.Single(r => r.MetricId == Five).Value);
        Assert.AreEqual("callback_reset_unverified", rows.Single(r => r.MetricId == Five).ErrorCode);
        Assert.AreEqual(76d, rows.Single(r => r.MetricId == Week).Value!.Value.AsDouble());
        state.Receive(Frame(corrected, five: 40), corrected);
        Assert.AreEqual(60d, state.Read(corrected).Single(r => r.MetricId == Five).Value!.Value.AsDouble());
        state.Revoke(corrected);
        state.Receive(Frame(At.AddMinutes(-10), five: 41), corrected);
        Assert.AreEqual(59d, state.Read(corrected).Single(r => r.MetricId == Five).Value!.Value.AsDouble());
    }

    [TestMethod]
    public void MissingOrInvalidFrameIsNotPermissionToRetimestampOldMeters()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        state.Receive("""{"rate_limits":{}}"""u8.ToArray(), At.AddMinutes(1));
        Assert.IsTrue(state.Read(At.AddMinutes(1)).All(row => row.Value is null));
        state.Receive(Frame(At), At.AddMinutes(2));
        Assert.IsTrue(state.Read(At.AddMinutes(2)).All(row => row.Value is null));
        state.Receive(Frame(At, 49m), At.AddMinutes(3));
        Assert.IsNotNull(state.Read(At.AddMinutes(3)).Single(row => row.MetricId == Five).Value);
        Assert.IsNull(state.Read(At.AddMinutes(3)).Single(row => row.MetricId == Week).Value);
        state.Receive("null"u8.ToArray(), At.AddMinutes(4));
        state.Receive(Frame(At, 49m), At.AddMinutes(5));
        Assert.IsTrue(state.Read(At.AddMinutes(5)).All(row => row.Value is null));
    }

    [TestMethod]
    public void RedrawBetweenPublicationsLatchesTtlAtTheBoundary()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        state.Receive(Frame(At), At.AddMinutes(15));
        state.Receive(Frame(At), At.AddMinutes(14));
        Assert.IsNull(state.Read(At.AddMinutes(14)).Single(row => row.MetricId == Week).Value);
        state.Receive(Frame(At, week: 55m), At.AddMinutes(14));
        Assert.AreEqual(45d, state.Read(At.AddMinutes(14)).Single(row => row.MetricId == Week).Value!.Value.AsDouble());
    }

    [TestMethod]
    public void ATemporaryJumpAheadDoesNotBlockANewReadingAfterCorrection()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        state.Receive(Frame(At), At.AddDays(100));
        Assert.IsTrue(state.Read(At.AddDays(100)).All(row => row.Value is null));
        state.Receive(Frame(At), At.AddMinutes(1));
        Assert.IsTrue(state.Read(At.AddMinutes(1)).All(row => row.Value is null));
        state.Receive(Frame(At.AddMinutes(1)), At.AddMinutes(1));
        Assert.IsTrue(state.Read(At.AddMinutes(1)).All(row => row.Value is not null));
    }

    [TestMethod]
    public void WallClockRollbackAndCachedRedrawCannotRestoreAnExpiredWindow()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At), At);
        Assert.IsNull(state.Read(At.AddMinutes(10)).Single(p => p.MetricId == Five).Value);
        state.Receive(Frame(At), At.AddMinutes(9));
        Assert.IsNull(state.Read(At.AddMinutes(9)).Single(p => p.MetricId == Five).Value);
        Assert.IsNotNull(state.Read(At.AddMinutes(9)).Single(p => p.MetricId == Week).Value);
        Assert.IsTrue(state.Read(At.AddMinutes(15)).All(p => p.Value is null));
        state.Receive(Frame(At), At.AddMinutes(14));
        Assert.IsTrue(state.Read(At.AddMinutes(14)).All(p => p.Value is null));
        state.Receive(Frame(At.AddMinutes(14)), At.AddMinutes(14));
        Assert.IsTrue(state.Read(At.AddMinutes(14)).All(p => p.Value is not null));
    }

    [TestMethod]
    public void RawInputHasSizeDepthAndDuplicateBounds()
    {
        using var tooLarge = new MemoryStream(Encoding.UTF8.GetBytes(new string(' ', 256 * 1024) + "{}"));
        Assert.ThrowsExactly<InvalidDataException>(() => Route.ReadFrame(tooLarge));
        foreach (var input in new[] {
            """{"rate_limits":{},"rate_limits":{}}""", new string('[', 17) + new string(']', 17),
            """{"rate_limits":{"five_hour":{"used_percentage":"private","resets_at":1}}}""" })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            Assert.Throws<JsonException>(() => Route.ReadFrame(stream));
        }
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Encoding.UTF8.GetBytes("""{"rate_limits":{}}""".PadRight(2049)), At);
        Assert.IsTrue(state.Read(At).All(r => r.State == MetricState.Error));
    }

    [TestMethod]
    public void RedrawNeverRenewsUnchangedWindowsAndOnlyTheChangedBucketRotatesScope()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive(Frame(At, 0m, 100m), At);
        var first = state.Read(At).Single(r => r.MetricId == Five);
        var weekly = state.Read(At).Single(r => r.MetricId == Week);
        Assert.AreEqual(100d, first.Value!.Value.AsDouble());
        Assert.AreEqual(0d, weekly.Value!.Value.AsDouble());
        Assert.AreEqual(TimeSpan.FromHours(5), first.WindowDuration);
        Assert.AreEqual(TimeSpan.FromDays(7), weekly.WindowDuration);
        state.Receive(Frame(At, 20m, 100m), At.AddMinutes(8));
        var next = state.Read(At.AddMinutes(8));
        Assert.AreNotSame(first.Scope, next.Single(p => p.MetricId == Five).Scope);
        Assert.AreEqual(At.AddMinutes(8), next.Single(p => p.MetricId == Five).ObservedAt);
        Assert.AreSame(weekly, next.Single(p => p.MetricId == Week));
        Assert.IsNull(state.Read(At.AddMinutes(10)).Single(p => p.MetricId == Five).Value);
        state.Receive(Frame(At, 20m, 100m), At.AddMinutes(14));
        Assert.AreSame(weekly, state.Read(At.AddMinutes(14)).Single(p => p.MetricId == Week));
        state.Receive(Frame(At, 20m, 100m), At.AddMinutes(16));
        Assert.IsTrue(state.Read(At.AddMinutes(16)).All(p => p.Value is null));
        Assert.IsTrue(state.Read(At.AddMinutes(-1)).All(p => p.Value is null));
    }

    [TestMethod]
    public async Task SilentPeerCannotHoldTheReceiverOrStartAnotherListener()
    {
        SourcePermissions.Load(_local).Save([Route.Grant]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var endpoint = "cerith-callback-" + Guid.NewGuid().ToString("N");
        using var bus = new MetricBus(1);
        var task = Route.RunAsync(new(), bus, _local, stop.Token, endpoint);
        try
        {
            Assert.ThrowsExactly<System.ComponentModel.Win32Exception>(() =>
                NamedPipeMetricServer.CreatePipe(endpoint, exclusive: true).Dispose());
            using var peer = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await peer.ConnectAsync(1000, stop.Token);
            var ready = new byte[1];
            await peer.ReadExactlyAsync(ready, stop.Token);
            Assert.AreEqual(1, ready[0]);
            Assert.AreEqual(0, await peer.ReadAsync(ready, stop.Token));
            using var next = new MemoryStream(Frame(DateTimeOffset.UtcNow));
            Assert.AreEqual(0, await Route.ForwardAsync(next, endpoint));
        }
        finally
        {
            await stop.CancelAsync();
            try { await task.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [TestMethod]
    public async Task PassiveCommandReachesCurrentUserPipeWidgetAndHistoryAndRevocationClosesTheListener()
    {
        var policy = SourcePermissions.Load(_local).Save([Route.Grant, "history"]);
        var endpoint = "cerith-callback-" + Guid.NewGuid().ToString("N");
        var metrics = "cerith-metrics-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(_local, "synthetic.db");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var server = new NamedPipeMetricServer(metrics, bus, registry).RunAsync(stop.Token);
        var configured = TelemetryService.Program.CreateSources(registry, bus, null, stop, _local);
        Assert.IsTrue(configured.Ai.ContainsKey(Route.Grant));
        var sources = configured with
        {
            Ai = configured.Ai.ToDictionary(p => p.Key, p => p.Key == Route.Grant
                ? new Func<Task>(() => Route.RunAsync(registry, bus, _local, stop.Token, endpoint))
                : () => throw new AssertFailedException()),
            History = () => HistoryStore.OpenWriter(path, registry),
            Server = () => server,
            Hardware = () => throw new AssertFailedException(),
            Gaming = () => throw new AssertFailedException()
        };
        await using var client = new NamedPipeMetricClient(metrics);
        await client.ConnectAsync(Five, stop.Token);
        var service = TelemetryService.Program.RunSourcesAsync(sources, policy, registry, bus, stop);
        var start = DateTimeOffset.UtcNow;
        try
        {
            await using var frames = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            // The independent weekly meter is malformed; five-hour still travels through the actual pipes.
            using var input = new MemoryStream(Frame(start, week: 101m));
            Assert.AreEqual(0, await Route.ForwardAsync(input, endpoint));
            Assert.IsTrue(await frames.MoveNextAsync());
            var sample = frames.Current;
            Assert.IsNull(sample.Scope);
            Assert.AreEqual(Route.Source, sample.Source);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(MetricConfidence.Unknown, sample.Confidence);
            Assert.IsTrue(sample.ObservedAt >= start && sample.ObservedAt <= DateTimeOffset.UtcNow);
            Assert.IsNotNull(client.Descriptor);
            Assert.AreEqual("Claude Plan 5h Remaining", client.Descriptor.DisplayName);
            var view = MetricPresentation.Create(new(Five, "0.0"), client.Descriptor, sample);
            Assert.AreEqual("76.5 %", view.ValueText);
            StringAssert.Contains(view.StateText, "Received");
            Assert.AreEqual("Unverified", view.ConfidenceText);

            using var change = new MemoryStream(Frame(start, 53m));
            Assert.AreEqual(0, await Route.ForwardAsync(change, endpoint));
            Assert.IsTrue(await frames.MoveNextAsync());
            Assert.AreEqual(47d, frames.Current.Value!.Value.AsDouble());
            using var invalid = new MemoryStream("""{"rate_limits":{"five_hour":"private"}}"""u8.ToArray());
            Assert.AreEqual(2, await Route.ForwardAsync(invalid, endpoint));
            Assert.IsTrue(await frames.MoveNextAsync());
            Assert.AreEqual("callback_invalid", frames.Current.ErrorCode);
            Assert.IsNull(frames.Current.Value);
            policy.Save([]);
            Assert.IsTrue(await frames.MoveNextAsync());
            Assert.AreEqual("callback_revoked", frames.Current.ErrorCode);
            Assert.IsNull(frames.Current.Value);
            Assert.IsFalse(service.IsCompleted);
            using var disabled = new MemoryStream(Frame(start));
            Assert.AreEqual(2, await Route.ForwardAsync(disabled, endpoint));
        }
        finally
        {
            await stop.CancelAsync();
            await service.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(_local, "Cerith", "imports")));
        using var db = HistoryStore.OpenReader(path);
        var catalog = db.ReadCatalog(numericOnly: true).Where(m => m.MetricId == Five && m.WindowDuration is not null).ToArray();
        Assert.AreEqual(2, catalog.Length);
        foreach (var metric in catalog)
        {
            Assert.AreEqual(Route.Source, metric.Source);
            var from = start.AddSeconds(-1);
            var to = DateTimeOffset.UtcNow.AddSeconds(1);
            Assert.AreEqual(0, db.ReadSeries(Five, from, to, metric.SeriesId).Points.Count);
            var report = ImportedHistory.Describe(db, metric, from, to);
            StringAssert.Contains(report, "Local receipt times");
            StringAssert.Contains(report, "Unverified");
            StringAssert.Contains(report, "%");
        }
    }
}
