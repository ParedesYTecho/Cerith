#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class CodexQuotaEndToEndTests
{
    private const string Account = "fixture-account";
    private const string User = "fixture-user";
    private const string Access = "fixture-access";

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task QuotaPageShowsWhatTheBackendReportedViaTheRealLocalPipe(bool bothWindows)
    {
        var home = Directory.CreateTempSubdirectory("cerith-codex-qa-");
        var authFile = Path.Combine(home.FullName, "auth.json");
        var route = new CodexQuotaAuthReader(home.FullName, static () => new byte[32], static () => []);
        try
        {
            WriteFixtureAuth(authFile);
            var auth = route.Read();
            if (auth.Status == CodexAuthStatus.Unsupported)
                Assert.Inconclusive("An existing machine routing guard blocks the fixture backend. No transport invoked.");
            Assert.AreEqual(CodexAuthStatus.Ready, auth.Status);

            var clock = new MetricSubscriptionTests.FrameClock(allowUtc: true);
            clock.AdjustUtc(TimeSpan.FromDays(20_000));
            var now = clock.GetUtcNow();
            var primaryReset = now.AddHours(4);
            var secondaryReset = now.AddDays(6);
            object? primary = bothWindows
                ? new { used_percent = 37.25, limit_window_seconds = 18000, reset_at = primaryReset.ToUnixTimeSeconds() }
                : null;
            object secondary = bothWindows
                ? new { used_percent = 12.5, limit_window_seconds = 604800, reset_at = secondaryReset.ToUnixTimeSeconds() }
                : new { used_percent = 100, limit_window_seconds = 604800 };
            var fixture = JsonSerializer.Serialize(new
            {
                account_id = Account,
                user_id = User,
                rate_limit = new { allowed = bothWindows, primary_window = primary, secondary_window = secondary },
                additional_rate_limits = new[] { new { primary_window = new { used_percent = 10, limit_window_seconds = 18000 } } }
            });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var bus = new MetricBus(2);
            using var handler = new FixtureHandler(fixture);
            using var http = new HttpClient(handler);
            var registry = new MetricRegistry();
            using var provider = new CodexQuotaProvider(registry, bus, route, http, clock);
            var page = QuotaPreset.Added([], ["codex"]).Single();
            var pipe = "Cerith.Codex.E2E." + Guid.NewGuid().ToString("N");
            var connection = new MetricConnectionAttempt();
            var meters = page.Composition.Rows.Select(r => new MetricSubscription(new(r.Id), connection, pipe, clock)).ToArray();
            var waiting = meters.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            var results = meters.Select(_ => new TaskCompletionSource<MetricSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            for (var i = 0; i < meters.Length; i++)
            {
                var index = i;
                meters[i].Updated += row =>
                {
                    if (row.ConnectionState == MetricConnectionState.Waiting && row.Descriptor is not null)
                        waiting[index].TrySetResult();
                    if (row.Snapshot is { } sample) results[index].TrySetResult(sample);
                };
            }
            var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(timeout.Token);
            var subscribers = meters.Select(m => m.RunAsync(timeout.Token)).ToArray();

            try
            {
                await Task.WhenAll(waiting.Select(signal => signal.Task)).WaitAsync(timeout.Token);
                await provider.PollOnceAsync(timeout.Token);
                await provider.PublishCurrentAsync(timeout.Token);
                var readings = await Task.WhenAll(results.Select(r => r.Task)).WaitAsync(timeout.Token);
                var views = readings.Select((reading, index) =>
                    MetricPresentation.Create(new(reading.MetricId, page.Composition.Rows[index].Format),
                        meters[index].Descriptor, reading)).ToArray();

                Assert.AreEqual(1, handler.Calls);
                Assert.IsTrue(readings.All(row => row.Source == CodexReceiptLifetime.Source && row.Scope is null));
                Assert.IsTrue(meters.Select((m, i) => page.CanDisplay(i, m.Descriptor)).All(valid => valid));
                Assert.AreEqual("ai.codex.quota.primary.remaining", readings[0].MetricId.Value);
                Assert.AreEqual("ai.codex.quota.secondary.remaining", readings[1].MetricId.Value);
                Assert.AreEqual(MetricState.Fresh, readings[1].State, $"Synthetic secondary frame: {readings[1].ErrorCode ?? "no error code"}.");
                Assert.AreEqual(bothWindows ? "87.50 %" : "0.00 %", views[1].ValueText);
                Assert.AreEqual(TimeSpan.FromDays(7), readings[1].WindowDuration);
                if (bothWindows)
                {
                    Assert.AreEqual("62.75 %", views[0].ValueText);
                    Assert.AreEqual(TimeSpan.FromHours(5), readings[0].WindowDuration);
                    Assert.AreEqual(primaryReset, readings[2].Value!.Value.AsDateTimeOffset());
                    Assert.AreEqual(secondaryReset, readings[3].Value!.Value.AsDateTimeOffset());
                    Assert.AreEqual(primaryReset.ToLocalTime().ToString("d MMM yyyy HH:mm:ss zzz", CultureInfo.CurrentCulture),
                        views[2].ValueText);
                    Assert.AreEqual(secondaryReset.ToLocalTime().ToString("d MMM yyyy HH:mm:ss zzz", CultureInfo.CurrentCulture),
                        views[3].ValueText);
                    CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, page.VisibleRows(i => readings[i].Value is not null).ToArray());
                }
                else
                {
                    foreach (var missing in new[] { 0, 2, 3 })
                    {
                        Assert.AreEqual(MetricState.Unavailable, readings[missing].State);
                        Assert.IsNull(readings[missing].Value);
                        Assert.AreEqual("—", views[missing].ValueText);
                    }
                    CollectionAssert.AreEqual(new[] { 0, 1 }, page.VisibleRows(i => readings[i].Value is not null).ToArray());
                }
            }
            finally
            {
                timeout.Cancel();
                await Task.WhenAll(subscribers.Append(server)).WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            File.Delete(authFile);
            home.Delete();
        }
    }

    private static void WriteFixtureAuth(string path)
    {
        var claims = JsonSerializer.SerializeToUtf8Bytes(new System.Collections.Generic.Dictionary<string, object>
        {
            ["sub"] = "fixture-subject",
            ["https://api.openai.com/auth"] = new { chatgpt_user_id = User, chatgpt_account_id = Account }
        });
        var payload = Convert.ToBase64String(claims).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            auth_mode = "chatgpt",
            tokens = new { access_token = Access, account_id = Account, id_token = $"fixture.{payload}.signature" }
        }));
    }

    private sealed class FixtureHandler(string fixture) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ++Calls;
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(new Uri("https://chatgpt.com/backend-api/wham/usage"), request.RequestUri);
            Assert.AreEqual(Access, request.Headers.Authorization?.Parameter);
            Assert.AreEqual(Account, request.Headers.GetValues("ChatGPT-Account-Id").Single());
            Assert.IsNull(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(fixture, Encoding.UTF8, "application/json")
            });
        }
    }
}
