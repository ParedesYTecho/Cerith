#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.GitHubCopilot;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ClientRefreshTests
{
    private static string Agy(string buckets, string status = "SUCCESS") => $$"""
        {
          "status": "{{status}}", "response": "private text", "conversation_id": "private",
          "command": { "name": "usage", "data": { "description": "private", "groups": [
            { "name": "Gemini Models", "buckets": [ {{buckets}} ] }, { "name": "No meter" } ] } }
        }
        """;

    private static string Claude(string limits) =>
        """{"type":"system","subtype":"init","cwd":"C:/private"}""" + "\n" +
        """{"type":"assistant","message":{"content":[]},"usage_report":{"session":{},"rate_limits":""" + limits + "}}\n" +
        """{"type":"result","is_error":false}""";

    private static string At(TimeSpan left) => DateTimeOffset.UtcNow.Add(left).ToString("yyyy-MM-ddTHH:mm:ssZ");

    private static Task<int> Run(ClientRefresh client, string version, string output, List<string>? sent = null, List<string>? asked = null) =>
        client.RunAsync(arguments =>
        {
            asked?.Add(string.Join(' ', arguments));
            return Task.FromResult(Encoding.UTF8.GetBytes(arguments[0] == "--version" ? version : output));
        }, frame => { sent?.Add(Encoding.UTF8.GetString(frame)); return Task.FromResult(0); });

    [TestMethod]
    public async Task OnlyTheReportedLimitsLeaveTheClientReport()
    {
        var sent = new List<string>();
        var week = At(TimeSpan.FromDays(3));
        Assert.AreEqual(0, await Run(ClientRefresh.Antigravity, "1.6.2\r\n", Agy($$$"""
            {"id":"gemini-weekly","name":"x","window":"weekly","remaining_fraction":0.25,"reset_time":"{{{week}}}"},
            {"id":"gemini-5h","window":"5h","remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z"},
            {"id":"new-pool","window":"5h","remaining_fraction":0.5}
            """), sent));
        Assert.AreEqual($$$"""{"gemini-5h":{"remaining_fraction":1},"gemini-weekly":{"remaining_fraction":0.25,"reset_time":"{{{week}}}"}}""", sent.Single());

        sent.Clear();
        var five = At(TimeSpan.FromHours(2));
        Assert.AreEqual(0, await Run(ClientRefresh.Claude, "2.1.354 (Claude Code)", Claude($$$"""
            {"limits":[
              {"kind":"session","percent":40,"resets_at":"{{{five}}}"},
              {"kind":"weekly_all"},
              {"kind":"weekly_scoped","percent":99,"scope":{"model":{"display_name":"Fable"}},"resets_at":"{{{week}}}"},
              {"kind":"weekly_all","percent":12.5,"resets_at":"{{{week}}}"}],"extra_usage":{"used_credits":320}}
            """), sent));
        using var frame = JsonDocument.Parse(sent.Single());
        var limits = frame.RootElement.GetProperty("rate_limits");
        CollectionAssert.AreEqual(new[] { "five_hour", "seven_day" }, limits.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.AreEqual(12.5m, limits.GetProperty("seven_day").GetProperty("used_percentage").GetDecimal());
        Assert.AreEqual(DateTimeOffset.Parse(five).ToUnixTimeSeconds(), limits.GetProperty("five_hour").GetProperty("resets_at").GetInt64());
    }

    [TestMethod]
    public async Task AReadWithoutLimitsForwardsNothing()
    {
        var sent = new List<string>();
        foreach (var output in new[] { Claude("null"), Claude("""{"limits":null}"""), Claude("""{"limits":[]}"""), "not json", "",
            Claude("""{"limits":[{"kind":"session","percent":140,"resets_at":"2026-01-01T00:00:00Z"}]}""") })
            Assert.AreEqual(ClientRefresh.NoLimits, await Run(ClientRefresh.Claude, "2.1.354", output, sent), output);
        foreach (var output in new[] { Agy(""), Agy("""{"id":"gemini-5h","remaining_fraction":0.5}""", "ERROR"), "[]", "{}" })
            Assert.AreEqual(ClientRefresh.NoLimits, await Run(ClientRefresh.Antigravity, "1.6.2", output, sent), output);
        Assert.AreEqual(ClientRefresh.NoLimits, await ClientRefresh.Claude.RunAsync(
            a => a is ["--version"] ? Task.FromResult("2.1.354"u8.ToArray()) : throw new CopilotQuotaAcquisitionException("request_timeout"),
            _ => throw new InvalidOperationException()));
        Assert.IsEmpty(sent);
    }

    [TestMethod]
    public async Task ClientsRunOnlyTheirReadOnlyUsageCommand()
    {
        var asked = new List<string>();
        await Run(ClientRefresh.Claude, "2.1.354", "", asked: asked);
        await Run(ClientRefresh.Antigravity, "1.6.2", "", asked: asked);
        CollectionAssert.AreEqual(new[]
        {
            "--version", "-p /usage --output-format stream-json --verbose --no-session-persistence --safe-mode --strict-mcp-config",
            "--version", "usage --json"
        }, asked);
    }

    [TestMethod]
    [DataRow("2.1.185 (Claude Code)")]
    [DataRow("unknown")]
    [DataRow("2.1.354.1")]
    public async Task AnOldOrUnknownClientIsNeverAskedForItsUsage(string version)
    {
        var asked = new List<string>();
        Assert.AreEqual(ClientRefresh.TooOld, await Run(ClientRefresh.Claude, version, Claude("null"), asked: asked));
        CollectionAssert.AreEqual(new[] { "--version" }, asked, "An old client could send the command to a model.");
    }

    [TestMethod]
    public async Task AnAntigravityThatCanResumeAnotherConversationIsNotAsked() =>
        Assert.AreEqual(ClientRefresh.TooOld, await Run(ClientRefresh.Antigravity, "1.5.32", "{}"));

    [TestMethod]
    public async Task RefreshNeedsAPermittedSourceAndAnAbsolutePath()
    {
        var folder = Directory.CreateTempSubdirectory("cerith-refresh-");
        try
        {
            Assert.AreEqual(ClientRefresh.NotReady, await ClientRefresh.CommandAsync(["--refresh", "claude-callback"], folder.FullName, folder.FullName));
            Assert.AreEqual(ClientRefresh.NotReady, await ClientRefresh.CommandAsync(["--refresh", "codex"], folder.FullName, folder.FullName));
            var client = Path.Combine(folder.FullName, "agy.exe");
            File.WriteAllText(client, "");
            Assert.AreEqual(client, ClientRefresh.Find(["agy.exe"], $".;relative;\"{folder.FullName}\"").Single());
            var nearby = Path.Combine(Environment.CurrentDirectory, Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllText(nearby, "");
            try { Assert.IsEmpty(ClientRefresh.Find([Path.GetFileName(nearby)], ".;")); }
            finally { File.Delete(nearby); }
            Assert.IsEmpty(ClientRefresh.Find(["agy.exe"], null));
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public void ARequestedReadingReplacesAnEqualExpiredOneAndLastsAnHour()
    {
        var start = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var clock = new Clock();
        var state = new StatusLineRelay.Receipts(StatusLineRelay.Antigravity, clock);
        var redraw = """{"gemini-weekly":{"remaining_fraction":0.5}}"""u8.ToArray();
        byte[] requested = [(byte)'R', .. redraw];
        double? Weekly(int minute)
        {
            clock.Elapsed = TimeSpan.FromMinutes(minute);
            return state.Read(start.AddMinutes(minute)).Single(r => r.MetricId.Value.EndsWith("gemini-weekly.remaining", StringComparison.Ordinal)).Value?.AsDouble();
        }

        state.Receive(redraw, start);
        Assert.IsNull(Weekly(15));
        state.Receive(redraw, start.AddMinutes(15));
        Assert.IsNull(Weekly(16), "A redraw of the same value is not a new observation.");
        state.Receive(requested, start.AddMinutes(16));
        Assert.AreEqual(50d, Weekly(17));
        state.Receive(redraw, start.AddMinutes(17));
        Assert.AreEqual(50d, Weekly(75));
        Assert.IsNull(Weekly(76));
    }

    [TestMethod]
    public void AStatusLineCannotReplaceARequestedReadingWithAnOlderOne()
    {
        var start = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var state = new StatusLineRelay.Receipts(StatusLineRelay.Antigravity, new Clock());
        byte[] Frame(int percent) => Encoding.UTF8.GetBytes("{\"gemini-weekly\":{\"remaining_fraction\":0." + percent + "}}");
        double? Weekly() => state.Read(start).Single(r => r.MetricId.Value.EndsWith("gemini-weekly.remaining", StringComparison.Ordinal)).Value?.AsDouble();

        state.Receive(Frame(50), start);
        state.Receive((byte[])[(byte)'R', .. Frame(40)], start);
        state.Receive(Frame(50), start);
        Assert.AreEqual(40d, Weekly(), "An idle session redraws what it knew before the request.");
        state.Receive("{}"u8.ToArray(), start);
        Assert.AreEqual(40d, Weekly(), "A session without limits yet has nothing to withdraw.");
        state.Receive(Frame(39), start);
        Assert.AreEqual(39d, Weekly(), "A different value is a newer report.");
        state.Receive("{}"u8.ToArray(), start);
        Assert.IsNull(Weekly(), "Readings from the status line keep following it.");
    }

    [TestMethod]
    public async Task AnOldOrBrokenCopyDoesNotHideAWorkingClient()
    {
        async Task<int> First(params int[] results)
        {
            var next = 0;
            return await ClientRefresh.FirstAsync(results.Select(r => r.ToString()), _ => Task.FromResult(results[next++]));
        }
        Assert.AreEqual(0, await First(ClientRefresh.NotFound, ClientRefresh.TooOld, 0));
        Assert.AreEqual(ClientRefresh.NoLimits, await First(ClientRefresh.NoLimits, 0), "Never ask a second client after an answer.");
        Assert.AreEqual(ClientRefresh.TooOld, await First(ClientRefresh.TooOld, ClientRefresh.NotFound));
        Assert.AreEqual(ClientRefresh.NotFound, await First());
        Assert.AreEqual(ClientRefresh.NotFound, await ClientRefresh.Claude.RunAsync(
            _ => throw new CopilotQuotaAcquisitionException("request_failed"), _ => throw new InvalidOperationException()));
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task ARequestedReadingArrivesThroughTheCallbackPipe()
    {
        var route = StatusLineRelay.Antigravity;
        var folder = Directory.CreateTempSubdirectory("cerith-refresh-");
        var endpoint = "cerith-refresh-" + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var bus = new MetricBus(2);
        SourcePermissions.Load(folder.FullName).Save([route.Grant]);
        var run = route.RunAsync(new(), bus, folder.FullName, stop.Token, endpoint);
        try
        {
            await using var readings = bus.Subscribe(new("ai.antigravity-callback.quota.gemini-5h.remaining"), stop.Token).GetAsyncEnumerator();
            Assert.AreEqual(0, await route.ForwardCheckedAsync("""{"gemini-5h":{"remaining_fraction":0.08}}"""u8.ToArray(), endpoint));
            do Assert.IsTrue(await readings.MoveNextAsync()); while (readings.Current.Value is null);
            Assert.AreEqual(8d, readings.Current.Value!.Value.AsDouble());
            Assert.AreEqual(MetricState.Stale, readings.Current.State);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
            folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void ACardLeftOnScreenAsksRarelyAndLessOftenWhenRefused()
    {
        var start = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
        // The minutes of a whole day in which the card asks its client by itself.
        int[] Day(Func<int, bool> answers, bool expired = false)
        {
            var asks = new List<int>();
            DateTimeOffset asked = default;
            DateTimeOffset? newest = null;
            for (int minute = 0, failures = 0; minute < 24 * 60; minute++)
            {
                var now = start.AddMinutes(minute);
                if (!ClientReading.IsDue(now, asked, newest, failures, expired)) continue;
                asks.Add(minute);
                asked = now;
                if (answers(asks.Count)) (failures, newest) = (0, now);
                else failures++;
            }
            return asks.ToArray();
        }

        CollectionAssert.AreEqual(Enumerable.Range(0, 48).Select(i => i * 30).ToArray(), Day(_ => true));
        // A limit that ended is asked for sooner, but a client that keeps reporting it must not be asked without pause.
        CollectionAssert.AreEqual(Enumerable.Range(0, 96).Select(i => i * 15).ToArray(), Day(_ => true, expired: true));
        // A PC that wakes up has no network for a moment; a refusal lasts about an hour.
        CollectionAssert.AreEqual(new[] { 0, 2, 32 }, Day(ask => ask > 1).Take(3).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 2, 62, 122 }, Day(_ => false, expired: true).Take(4).ToArray());
    }

    [TestMethod]
    public void AReadingFromTheStatusLineOrAClockThatMovedBackDecidesWhenToAsk()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        Assert.IsFalse(ClientReading.IsDue(now, now.AddHours(-3), now.AddMinutes(-5), 0, expired: false), "The status line already brought one.");
        Assert.IsTrue(ClientReading.IsDue(now, now.AddYears(1), null, 0, expired: false), "A clock corrected by a year must not silence it.");
    }

    [TestMethod]
    public void EveryFailureTellsThePersonWhatToDo()
    {
        Assert.IsNull(ClientReading.Explain(0, "Claude Code"));
        StringAssert.Contains(ClientReading.Explain(ClientRefresh.NotFound, "Claude Code"), "not found");
        StringAssert.Contains(ClientReading.Explain(ClientRefresh.TooOld, "Claude Code"), "Update Claude Code");
        StringAssert.Contains(ClientReading.Explain(ClientRefresh.NoLimits, "Claude Code"), "signed in");
        StringAssert.Contains(ClientReading.Explain(ClientRefresh.NotReady, "Claude Code"), "not ready");
    }

    private sealed class Clock : TimeProvider
    {
        internal TimeSpan Elapsed;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }
}
