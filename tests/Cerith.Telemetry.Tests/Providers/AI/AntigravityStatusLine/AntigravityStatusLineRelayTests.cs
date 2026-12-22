#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Relay = Cerith.TelemetryService.Providers.AI.AntigravityStatusLine.AntigravityStatusLineRelay;

namespace Cerith.Telemetry.Tests.Providers.AI.AntigravityStatusLine;

[TestClass]
public sealed class AntigravityStatusLineRelayTests
{
    private static readonly DateTimeOffset Received = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Frame = """
        {"product":"antigravity","version":"1.5.30","agent_state":"working",
         "conversation_title":"private-canary","email":"private-canary","cwd":"private-canary",
         "model":{"id":"private-canary"},"cost":{"total_usd":99},"quota":{
          "3p-weekly":{"disabled":true,"remaining_amount":300},
          "3p-5h":{"remaining_amount":9007199254740993,"extra":"private-canary"},
          "gemini-weekly":{"remaining_fraction":0.2500,"reset_in_seconds":999,"reset_time":"2026-12-17T01:00:00+01:00"},
          "gemini-5h":{"remaining_amount":0}}}
        """;

    private static byte[] Filter(string text)
    {
        using var doc = JsonDocument.Parse(text);
        return Relay.Filter(doc.RootElement);
    }

    [TestMethod]
    public void ChangesToPrivateFieldsStateOrderAndCountdownNeverRenewTheCapture()
    {
        var filtered = Filter(Frame);
        Assert.IsTrue(filtered.Length <= 2048);
        Assert.AreEqual("""
            {"gemini-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0.25,"reset_time":"2026-12-17T00:00:00Z"},"3p-5h":{"remaining_amount":9007199254740993}}
            """, Encoding.UTF8.GetString(filtered));
        CollectionAssert.AreEqual(filtered, Filter("""
            {"agent_state":"idle","version":"1.5.29","product":"antigravity","quota":{
             "gemini-weekly":{"reset_time":"2026-12-17T00:00:00Z","remaining_fraction":25e-2,"reset_in_seconds":11},
             "gemini-5h":{"remaining_amount":0,"disabled":false},
             "3p-5h":{"remaining_amount":9007199254740993}}}
            """));
    }

    [TestMethod]
    public void AdditionalClientBucketsCannotEraseOrAlterSupportedReadings()
    {
        const string extra = """
            "future-canary":{"remaining_fraction":0.8,"extra":{"private-canary":"private-canary"}},
            "Gemini-5h":{"remaining_fraction":1},
            """;
        var expanded = Frame.Replace("\"quota\":{", "\"quota\":{" + extra, StringComparison.Ordinal);
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(expanded));
        var actual = StatusLineRelay.Antigravity.ReadFrame(stdin, Received);
        CollectionAssert.AreEqual(Filter(Frame), actual);
    }

    [TestMethod]
    public void UnsupportedClientBucketsAloneWithdrawRatherThanInventValues()
    {
        using var input = new MemoryStream("""
            {"product":"antigravity","version":"1.5.30","agent_state":"idle",
             "quota":{"future-canary":{"remaining_amount":0}}}
            """u8.ToArray());
        var frame = StatusLineRelay.Antigravity.ReadFrame(input, Received);
        CollectionAssert.AreEqual("{}"u8.ToArray(), frame);
        using var reduced = JsonDocument.Parse(frame);
        Assert.AreEqual(0, Relay.Project(reduced.RootElement, Received, Received, new()).Count);
    }

    [TestMethod]
    public void DuplicateUnknownBucketKeysAreStillInvalidRawFrames()
    {
        using var input = new MemoryStream("""
            {"product":"antigravity","version":"1.5.30","agent_state":"idle",
             "quota":{"future":{},"\u0066uture":{},"gemini-5h":{"remaining_amount":0}}}
            """u8.ToArray());
        Assert.Throws<JsonException>(() => StatusLineRelay.Antigravity.ReadFrame(input, Received));
    }

    [TestMethod]
    public void CallbackWithdrawsOnlyThePoolWithASubtickReset()
    {
        const string input = """
            {"product":"antigravity","version":"1.5.30","agent_state":"idle","quota":{
              "3p-5h":{"remaining_fraction":0.5,"reset_time":"2030-01-02T00:00:00.123456789Z"},
              "3p-weekly":{"remaining_amount":0,"reset_time":"2030-01-02T01:00:00.123456700+01:00"}}}
            """;
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(input));
        var wire = StatusLineRelay.Antigravity.ReadFrame(stdin, Received);
        Assert.AreEqual("""{"3p-weekly":{"remaining_amount":0,"reset_time":"2030-01-02T00:00:00.1234567Z"}}""",
            Encoding.UTF8.GetString(wire));
        using var doc = JsonDocument.Parse(wire);
        var rows = Relay.Project(doc.RootElement, Received, Received, new());
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(0L, rows.Single(r => r.MetricId.Value.EndsWith(".remaining_count", StringComparison.Ordinal))
            .Value!.Value.AsInt64());
    }

    [TestMethod]
    public void FullPoolWithTheUnstartedMarkerHasNoResetAndDoesNotMaskOtherGroups()
    {
        var wire = Filter("""
            {"product":"antigravity","version":"1.5.30","agent_state":"idle","quota":{
             "3p-5h":{"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z","reset_in_seconds":0},
             "3p-weekly":{"remaining_fraction":1.00,"reset_time":"1970-01-01T00:00:00Z"},
             "gemini-weekly":{"remaining_fraction":1,"reset_time":"2026-12-17T00:00:00Z"}}}
            """);
        Assert.AreEqual("""
            {"gemini-weekly":{"remaining_fraction":1,"reset_time":"2026-12-17T00:00:00Z"},"3p-5h":{"remaining_fraction":1},"3p-weekly":{"remaining_fraction":1}}
            """, Encoding.UTF8.GetString(wire));
        using var doc = JsonDocument.Parse(wire);
        var rows = Relay.Project(doc.RootElement, Received, Received, new());
        Assert.AreEqual(7, rows.Count);
        Assert.IsTrue(rows.All(r => r.State == MetricState.Stale && r.Confidence == MetricConfidence.Unknown));
        Assert.AreEqual(3, rows.Count(r => r.MetricId.Value.EndsWith(".remaining", StringComparison.Ordinal) &&
            r.Value!.Value.AsDouble() == 100));
        Assert.AreEqual(3, rows.Count(r => r.MetricId.Value.EndsWith(".used", StringComparison.Ordinal) &&
            r.Value!.Value.AsDouble() == 0));
    }

    [TestMethod]
    [DataRow("""{"remaining_fraction":0,"reset_time":"1970-01-01T00:00:00Z"}""")]
    [DataRow("""{"remaining_fraction":0.99,"reset_time":"1970-01-01T00:00:00Z"}""")]
    [DataRow("""{"remaining_amount":1,"reset_time":"1970-01-01T00:00:00Z"}""")]
    [DataRow("""{"disabled":true,"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"}""")]
    [DataRow("""{"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z","reset_in_seconds":60}""")]
    [DataRow("""{"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z","reset_in_seconds":"0"}""")]
    [DataRow("""{"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00.000000001Z"}""")]
    [DataRow("""{"remaining_fraction":1,"reset_time":"2026-12-13T11:00:00Z"}""")]
    public void NoGeneralExceptionForExpiredOrConflictingBuckets(string bucket)
    {
        using var doc = JsonDocument.Parse(Filter($$$"""
            {"product":"antigravity","version":"1.5.30","agent_state":"idle","quota":{"3p-5h":{{{bucket}}} }}
            """));
        Assert.AreEqual(0, Relay.Project(doc.RootElement, Received, Received, new()).Count);
    }

    [TestMethod]
    [DataRow("123456789012345678901234e-28", true)]
    [DataRow("0.99999999999999999", false)]
    [DataRow("1e-15", true)]
    [DataRow("0.999999999999999", true)]
    public void RelayPreservesRepresentableFractionsAndFlagsOnlyUnsupportedPercentages(string value, bool exact)
    {
        using var doc = JsonDocument.Parse(Filter(Frame.Replace("0.2500", value, StringComparison.Ordinal)));
        var rows = Relay.Project(doc.RootElement, Received, Received, new());
        var left = rows.Single(s => s.MetricId.Value.EndsWith("weekly.remaining", StringComparison.Ordinal));
        if (exact) Assert.IsTrue(left.Value!.Value.AsDouble() is > 0 and < 100);
        else
        {
            Assert.AreEqual(MetricState.Unavailable, left.State);
            Assert.AreEqual("precision_unrepresentable", left.ErrorCode);
            Assert.IsNull(left.Value);
        }
    }

    [TestMethod]
    public void CaptureHasItsOwnSourceClockAndMetrics()
    {
        using var doc = JsonDocument.Parse(Filter(Frame));
        var scope = new MetricScope();
        var rows = Relay.Project(doc.RootElement, Received, Received.AddSeconds(5), scope);
        Assert.AreEqual(16, Relay.Descriptors.Count);
        Assert.AreEqual(5, rows.Count);
        Assert.IsFalse(Relay.Descriptors.Select(d => d.Id).Intersect(
            AntigravityStatusLineProjection.Descriptors.Select(d => d.Id)).Any());
        foreach (var row in rows)
        {
            Assert.AreEqual("Antigravity.StatusLine.Callback.v1", row.Source);
            Assert.AreEqual(Received, row.ObservedAt);
            Assert.AreEqual(MetricState.Stale, row.State);
            Assert.AreEqual(MetricConfidence.Unknown, row.Confidence);
            Assert.AreEqual(row.MetricId.Value.Contains("-5h.", StringComparison.Ordinal)
                ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7), row.WindowDuration);
        }
        MetricValue Value(string id) => rows.Single(row => row.MetricId.Value ==
            "ai.antigravity-callback.quota." + id).Value!.Value;
        Assert.AreEqual(0L, Value("gemini-5h.remaining_count").AsInt64());
        Assert.AreEqual(9007199254740993L, Value("3p-5h.remaining_count").AsInt64());
        Assert.AreEqual(25d, Value("gemini-weekly.remaining").AsDouble());
        Assert.AreEqual(75d, Value("gemini-weekly.used").AsDouble());
        var reset = Value("gemini-weekly.reset").AsDateTimeOffset();
        Assert.AreEqual(2, Relay.Project(doc.RootElement, Received, reset, scope).Count);
        Assert.ThrowsExactly<JsonException>(() => Relay.Project(doc.RootElement, Received, Received.AddTicks(-1), scope));
    }

    [TestMethod]
    [DataRow("authenticating")]
    [DataRow("initializing")]
    [DataRow("error")]
    public void InactiveFramesCannotRepublishOldMeters(string state) =>
        Assert.AreEqual("{}", Encoding.UTF8.GetString(Filter(Frame.Replace("working", state, StringComparison.Ordinal))));

    [TestMethod]
    [DataRow("working", "private-canary")]
    [DataRow("1.5.30", "1.5.28")]
    [DataRow("antigravity", "other")]
    [DataRow("3p-5h", "3p-weekly")]
    [DataRow("\"quota\":", "\"qu\\u006fta\":{},\"quota\":")]
    [DataRow("0.2500", "0.5,\"window\":\"5h\"")]
    [DataRow("0.2500", "0.5,\"id\":\"gemini-5h\"")]
    [DataRow("0.2500", "0.5,\"remaining_amount\":1")]
    [DataRow("0.2500", "0.5,\"remaining_fraction\":0.6")]
    [DataRow("0.2500", "1e-29")]
    [DataRow("9007199254740993", "-1")]
    [DataRow("9007199254740993", "9223372036854775808")]
    [DataRow("9007199254740993", "\"private-canary\"")]
    [DataRow("01:00:00+01:00", "01:00:00")]
    public void InvalidFramesNeverEchoPrivateValues(string before, string after)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => Filter(Frame.Replace(before, after, StringComparison.Ordinal)));
        Assert.IsFalse(error.ToString().Contains("private-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("""{"gemini-5h":{"remaining_amount":1,"email":"private-canary"}}""")]
    [DataRow("""{"gemini-5h":{"remaining_amount":1},"gemini-5h":{}}""")]
    [DataRow("""{"gemini-5h":{"remaining_amount":1,"reset_in_seconds":30}}""")]
    [DataRow("""{"gemini-5h":{"remaining_amount":1,"disabled":false}}""")]
    [DataRow("""{"gemini-weekly":{"remaining_fraction":0.5,"remaining_amount":1}}""")]
    [DataRow("""{"3p-5h":{"remaining_amount":1.5}}""")]
    [DataRow("""{"private-canary":{"remaining_fraction":0}}""")]
    public void TransportRevalidatesReducedInput(string text)
    {
        using var doc = JsonDocument.Parse(text);
        Assert.ThrowsExactly<JsonException>(() => Relay.Project(doc.RootElement, Received, Received, new()));
    }
}
