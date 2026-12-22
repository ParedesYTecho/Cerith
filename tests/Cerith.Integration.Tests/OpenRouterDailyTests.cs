#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.OpenRouter;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class OpenRouterDailyTests
{
    private const string Grant = "openrouter-daily";
    private const string Key = "fixture-only-router-A";
    private const string OtherKey = "fixture-only-router-B";
    private const string Body = """
        {"data":{"label":"private-label","creator_user_id":"private-account","is_management_key":false,
          "is_provisioning_key":false,"limit_remaining":74.5,"usage_daily":22,"limit_reset":"monthly",
          "effective_budget":{"reset_interval":"weekly","resets_at":"2031-02-03T00:00:00Z","remaining_usd":17.50},
          "free_model_daily_requests":{"limit":50,"used":12,"remaining":38}}}
        """;
    private static readonly MetricId Id = new("ai.openrouter.quota.free_utc_day.requests.remaining");
    private static readonly DateTimeOffset At = new(2031, 1, 1, 23, 59, 53, TimeSpan.Zero);

    [TestMethod]
    [DataRow(null, "openrouter_key_required")]
    [DataRow("", "openrouter_key_invalid")]
    [DataRow("bad\r\nHost: invalid", "openrouter_key_invalid")]
    [DataRow("bad credential", "openrouter_key_invalid")]
    public async Task MissingOrInvalidCredentialsCannotStartARequest(string? key, string reason)
    {
        using var sample = new Fixture { Credential = key };
        var snapshot = await sample.Step();
        Assert.AreEqual(0, sample.Endpoint.Calls);
        Assert.IsNull(snapshot.Scope);
        Assert.IsNull(snapshot.Value);
        Assert.AreEqual(reason, snapshot.ErrorCode);
        var text = MetricPresentation.Create(new(Id, "0.00"), null, snapshot).StateText;
        StringAssert.Contains(text, "Windows");
        Assert.IsFalse(text.Contains("Host", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(9007199254740993L)]
    public async Task DisplayRemainsAnExactCountInANumericLayout(long remaining)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => Success(Body.Replace("\"limit\":50,\"used\":12,\"remaining\":38",
            $"\"limit\":{remaining},\"used\":0,\"remaining\":{remaining}", StringComparison.Ordinal));
        var snapshot = await sample.Step();
        Assert.AreEqual(remaining, snapshot.Value!.Value.AsInt64());
        var descriptor = new MetricDescriptor(Id, "Free tier", "quota_remaining_count", MetricValueKind.Int64, unit: "requests");
        Assert.AreEqual($"{remaining} requests", MetricPresentation.Create(new(Id, "0.00"), descriptor, snapshot).ValueText);
        var page = QuotaPreset.Added([], [Grant]).Single();
        Assert.IsFalse((page with { Grant = "mistral-billing" }).CanDisplay(0, descriptor));
        Assert.IsFalse(page.CanDisplay(0, new(Id, "Bad", "quota_remaining", MetricValueKind.Double, unit: "%")));
    }

    [TestMethod]
    [DataRow("\"free_model_daily_requests\":", "\"ignored\":", MetricState.Unavailable)]
    [DataRow("\"remaining\":38", "\"other\":38", MetricState.Unavailable)]
    [DataRow("\"remaining\":38", "\"remaining\":null", MetricState.Unavailable)]
    [DataRow("\"remaining\":38", "\"remaining\":\"38\"", MetricState.Error)]
    [DataRow("\"remaining\":38", "\"remaining\":38,\"rem\\u0061ining\":1", MetricState.Error)]
    [DataRow("\"remaining\":38", "\"remaining\":-1", MetricState.Error)]
    [DataRow("\"remaining\":38", "\"remaining\":0.01", MetricState.Error)]
    [DataRow("\"remaining\":38", "\"remaining\":51", MetricState.Error)]
    [DataRow("\"remaining\":38", "\"remaining\":9223372036854775808", MetricState.Error)]
    [DataRow("\"used\":12", "\"used\":false", MetricState.Error)]
    [DataRow("\"used\":12", "\"used\":55", MetricState.Error)]
    [DataRow("\"limit\":50", "\"limit\":-1", MetricState.Error)]
    [DataRow("\"limit\":50", "\"ignored\":50", MetricState.Error)]
    [DataRow("\"data\":", "\"data\":{},\"data\":", MetricState.Error)]
    [DataRow("\"data\":", "\"error\":{},\"data\":", MetricState.Error)]
    public async Task NeverInferFromCreditsBudgetsOrAnAmbiguousCounter(string before, string after, MetricState state)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => Success(Body.Replace(before, after, StringComparison.Ordinal));
        var snapshot = await sample.Step();
        Assert.AreEqual(state, snapshot.State);
        Assert.IsNull(snapshot.Value);
        Assert.AreEqual(MetricConfidence.Unknown, snapshot.Confidence);
        Assert.IsFalse(snapshot.ErrorCode?.Contains("private-", StringComparison.Ordinal) == true);
    }

    [TestMethod]
    [DataRow("\"is_management_key\":false", "\"unrelated\":false")]
    [DataRow("\"is_management_key\":false", "\"is_management_key\":null")]
    [DataRow("\"is_provisioning_key\":false", "\"is_provisioning_key\":1")]
    public async Task KeySchemaFailureDoesNotPermanentlyBlockTheSelectedCredential(string before, string after)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => Success(Body.Replace(before, after, StringComparison.Ordinal));
        var rejected = await sample.Step();
        Assert.AreEqual("openrouter_response_invalid", rejected.ErrorCode);
        Assert.IsNull(rejected.Value);
        sample.Endpoint.Respond = _ => Success(Body);
        Assert.AreEqual(38L, (await sample.Step(120)).Value!.Value.AsInt64());
    }

    [TestMethod]
    public async Task ExplicitZeroWithOverageIsMeasuredAndDoesNotRefillAtMidnight()
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => Success(Body.Replace("\"used\":12,\"remaining\":38",
            "\"used\":54,\"remaining\":0", StringComparison.Ordinal));
        var first = await sample.Step();
        Assert.AreEqual(0L, first.Value!.Value.AsInt64());
        Assert.AreEqual(MetricState.Fresh, first.State);
        Assert.AreEqual(MetricConfidence.Measured, first.Confidence);
        Assert.IsNotNull(first.Scope);
        var replay = await sample.Step(3);
        Assert.AreEqual(At, replay.ObservedAt);
        Assert.AreSame(first.Scope, replay.Scope);

        var midnight = await sample.Step(4);
        Assert.IsNull(midnight.Value);
        Assert.AreEqual(MetricState.Unavailable, midnight.State);
        sample.Clock.AdjustWallClock(-1);
        Assert.IsNull((await sample.Step()).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        sample.Clock.AdjustWallClock(1);
        sample.Endpoint.Respond = _ => Success(Body);
        Assert.AreEqual(38L, (await sample.Step(53)).Value!.Value.AsInt64());
        Assert.AreEqual(2, sample.Endpoint.Calls);
    }

    [TestMethod]
    [DataRow(2, 0, false)]
    [DataRow(0, 0, true)]
    [DataRow(0, -30, false)]
    [DataRow(4, 1, false)]
    public async Task CrossingUtcDayOrClockDisagreementDuringAcquisitionCannotSupplyAReading(
        int elapsed, int adjustment, bool previousServerDay)
    {
        using var sample = new Fixture();
        if (elapsed < 4) sample.Clock.Advance(6);
        sample.Endpoint.Respond = _ =>
        {
            sample.Clock.Advance(elapsed);
            sample.Clock.AdjustWallClock(adjustment);
            var reply = Success(Body);
            if (previousServerDay) reply.Headers.Date = At.AddDays(-1);
            return reply;
        };
        Assert.IsNull((await sample.Step()).Value);
        Assert.IsNull((await sample.Step(3)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
    }

    [TestMethod]
    public async Task LateResponseCannotCrossAKeyRotationOrReattachToThePreviousEpoch()
    {
        using var sample = new Fixture();
        var first = await sample.Step();
        Assert.IsNotNull(first.Scope);
        sample.Endpoint.Respond = _ =>
        {
            sample.Credential = OtherKey;
            return Success(Body);
        };
        var raced = await sample.Step(60);
        Assert.IsNull(raced.Value);
        Assert.AreNotSame(first.Scope, raced.Scope);
        sample.Credential = Key;
        Assert.IsNull((await sample.Step(3)).Value);
        sample.Endpoint.Respond = _ => Success(Body);
        var current = await sample.Step(57);
        Assert.AreNotSame(first.Scope, current.Scope);
        Assert.AreEqual(38L, current.Value!.Value.AsInt64());
        sample.Credential = null;
        var removed = await sample.Step(1);
        Assert.IsNull(removed.Value);
        Assert.IsNull(removed.Scope);
        Assert.AreEqual(3, sample.Endpoint.Calls);
    }

    [TestMethod]
    public async Task CredentialChangesDoNotJoinReopenedSeriesEvenWhenTheFirstKeyReturns()
    {
        var directory = Directory.CreateTempSubdirectory("cerith-openrouter-history-");
        try
        {
            var path = Path.Combine(directory.FullName, "fixture.db");
            using var sample = new Fixture();
            using (var writer = HistoryStore.OpenWriter(path, sample.Registry))
            {
                writer.Append([await sample.Step()]);
                sample.Credential = OtherKey;
                sample.Endpoint.Respond = _ => Success(Body.Replace("\"used\":12,\"remaining\":38",
                    "\"used\":43,\"remaining\":7", StringComparison.Ordinal));
                writer.Append([await sample.Step(60)]);
                sample.Credential = Key;
                sample.Endpoint.Respond = _ => Success(Body.Replace("\"used\":12,\"remaining\":38",
                    "\"used\":13,\"remaining\":37", StringComparison.Ordinal));
                writer.Append([await sample.Step(60)]);
            }

            using var reader = HistoryStore.OpenReader(path);
            var series = reader.ReadCatalog(numericOnly: true).OrderBy(row => row.SeriesId).ToArray();
            Assert.AreEqual(3, series.Length);
            Assert.IsTrue(series.All(row => row.MetricId == Id && row.WindowDuration == TimeSpan.FromDays(1)));
            var values = series.Select(row => reader.ReadRaw(Id, At.AddSeconds(-1), At.AddMinutes(3),
                seriesId: row.SeriesId).Single().Value!.Value.AsInt64()).ToArray();
            CollectionAssert.AreEqual(new long[] { 38, 7, 37 }, values);
            Assert.ThrowsExactly<InvalidOperationException>(() => reader.ReadRaw(Id, At.AddSeconds(-1), At.AddMinutes(3)));
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            Assert.IsFalse(text.Contains(Key, StringComparison.Ordinal) || text.Contains(OtherKey, StringComparison.Ordinal));
            Assert.IsFalse(text.Contains("private-", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task IsolatedProviderFailureRetractsThePreviousFreshReading()
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var readings = new List<MetricSnapshot>();
        using var tap = bus.Tap(readings.Add);
        using var provider = new OpenRouterDailyProvider(new(), bus, () => Key, new Endpoint(), clock);
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(MetricState.Fresh, readings.Single().State);
        clock.FailMonotonic = true;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RunAsync(guard.Token));
        Assert.AreEqual(MetricState.Stopped, readings[^1].State);
        Assert.IsNull(readings[^1].Value);
        Assert.AreSame(readings[0].Scope, readings[^1].Scope);
    }

    [TestMethod]
    [DataRow(0, 2, 5)]          // Midnight arrives before the age limit.
    [DataRow(-3600, 11, 109)]   // The receipt has already spent eleven seconds in transit.
    public async Task EvenWhenAnotherSubscriberBlocksStopTheWidgetExpiresAndRecoversOnTheSamePipe(
        int offsetSeconds, int delaySeconds, int remainingSeconds)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var sourceClock = new Clock();
        sourceClock.AdjustWallClock(offsetSeconds);
        var clock = new MetricSubscriptionTests.FrameClock(allowUtc: true);
        clock.Advance(sourceClock.GetUtcNow().AddSeconds(delaySeconds) - DateTimeOffset.UnixEpoch);
        var endpoint = new Endpoint();
        using var provider = new OpenRouterDailyProvider(registry, bus, () => Key, endpoint, sourceClock);
        var attempted = new List<MetricSnapshot>();
        using var tap = bus.Tap(attempted.Add);

        // Consume one row, then leave the first channel full with the subsequent Fresh.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        await using var slow = bus.Subscribe(Id, stall.Token).GetAsyncEnumerator();
        var primed = slow.MoveNextAsync().AsTask();
        await bus.PublishAsync(new(Id, null, sourceClock.GetUtcNow(), MetricState.Unavailable,
            MetricConfidence.Unknown, OpenRouterDaily.Source), stop.Token);
        Assert.IsTrue(await primed.WaitAsync(stop.Token));

        var pipe = "cerith-openrouter-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        var subscription = new MetricSubscription(Id, new(), pipe, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await provider.StepAsync(stop.Token);
            var fresh = await updates.Reader.ReadAsync(stop.Token);
            Assert.AreEqual(38L, fresh!.Value!.Value.AsInt64());
            var expiry = await clock.Next(stop.Token);
            var expiresAfter = TimeSpan.FromSeconds(remainingSeconds);

            sourceClock.FailMonotonic = true;
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RunAsync(stop.Token));
            Assert.AreEqual(MetricState.Stopped, attempted[^1].State);
            Assert.AreSame(fresh, subscription.Snapshot); // The earlier subscriber prevented STOP delivery.
            await stall.CancelAsync();
            // The UI can recheck UTC before expiry without changing the displayed receipt.
            // Wake each scheduled timer in order; an early withdrawal or a timer beyond the
            // original budget must fail, even if a later reading would recover.
            var elapsed = TimeSpan.Zero;
            while (true)
            {
                Assert.IsTrue(expiry.Due > TimeSpan.Zero && elapsed + expiry.Due <= expiresAfter);
                Assert.AreSame(fresh, subscription.Snapshot);
                Assert.AreEqual(MetricConnectionState.Connected, subscription.ConnectionState);
                Assert.IsFalse(updates.Reader.TryPeek(out _));
                elapsed += expiry.Due;
                clock.Advance(expiry.Due);
                expiry.Fire();
                if (elapsed == expiresAfter) break;
                expiry = await clock.Next(stop.Token);
            }
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.AreEqual(MetricConnectionState.Waiting, subscription.ConnectionState);
            Assert.AreEqual(Id, subscription.Descriptor?.Id);

            await bus.PublishAsync(fresh, stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);
            await bus.PublishAsync(new(Id, MetricValue.From(6L), clock.GetUtcNow(), MetricState.Fresh,
                MetricConfidence.Measured, OpenRouterDaily.Source) { WindowDuration = TimeSpan.FromDays(1) }, stop.Token);
            Assert.AreEqual(6L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            Assert.AreEqual(1, endpoint.Calls);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(server, run).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task RemovingCredentialCancelsPendingReadAndPublishesNoPrivateValue()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var bus = new MetricBus(1);
        var readings = new List<MetricSnapshot>();
        using var tap = bus.Tap(readings.Add);
        string? key = Key;
        var pending = new WaitingEndpoint();
        using var provider = new OpenRouterDailyProvider(new(), bus, () => key, pending, new Clock());
        await provider.StepAsync(stop.Token);
        Assert.IsTrue(pending.Started.Task.IsCompletedSuccessfully);
        key = null;
        await provider.StepAsync(stop.Token);
        await pending.Cancelled.Task.WaitAsync(stop.Token);
        Assert.AreEqual(2, readings.Count);
        Assert.IsTrue(readings.All(s => s.Value is null));
        Assert.IsNull(readings[^1].Scope);
        Assert.AreEqual("openrouter_key_required", readings[^1].ErrorCode);
    }

    [TestMethod]
    [DataRow("is_management_key")]
    [DataRow("is_provisioning_key")]
    public async Task IneligibleKeyIsNotRetriedUntilChanged(string denied)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => Success(Body.Replace($"\"{denied}\":false",
            $"\"{denied}\":true", StringComparison.Ordinal));
        Assert.AreEqual("openrouter_key_denied", (await sample.Step()).ErrorCode);
        Assert.IsNull((await sample.Step(7200)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        sample.Credential = OtherKey;
        sample.Endpoint.Respond = _ => Success(Body);
        Assert.AreEqual(38L, (await sample.Step()).Value!.Value.AsInt64());
        Assert.AreEqual(2, sample.Endpoint.Calls);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task WithdrawsTheBalanceAndRecoversFromHttpDenialWithoutRestart(HttpStatusCode denied)
    {
        using var sample = new Fixture();
        var original = await sample.Step();
        Assert.AreEqual(38L, original.Value!.Value.AsInt64());
        sample.Endpoint.Respond = _ => new(denied);
        var rejected = await sample.Step(60);
        Assert.IsNull(rejected.Value);
        Assert.AreEqual("openrouter_key_denied", rejected.ErrorCode);

        sample.Endpoint.Respond = _ => Success(Body.Replace("\"used\":12,\"remaining\":38",
            "\"used\":50,\"remaining\":0", StringComparison.Ordinal));
        sample.Clock.AdjustWallClock(86400);
        Assert.IsNull((await sample.Step(3599)).Value);
        Assert.AreEqual(2, sample.Endpoint.Calls);
        var recovered = await sample.Step(1);
        Assert.AreEqual(3, sample.Endpoint.Calls);
        Assert.AreEqual(MetricState.Fresh, recovered.State);
        Assert.AreEqual(0L, recovered.Value!.Value.AsInt64());
        Assert.AreSame(original.Scope, recovered.Scope);
    }

    [TestMethod]
    public async Task RepeatedHttpDenialRearmsCooldownAndRotationKeepsMinimumPollInterval()
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ => new(HttpStatusCode.Forbidden);
        var original = await sample.Step();
        Assert.AreEqual("openrouter_key_denied", original.ErrorCode);
        Assert.IsNull((await sample.Step(3599)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        Assert.AreEqual("openrouter_key_denied", (await sample.Step(1)).ErrorCode);
        Assert.AreEqual(2, sample.Endpoint.Calls);
        Assert.IsNull((await sample.Step(30)).Value);
        Assert.AreEqual(2, sample.Endpoint.Calls);

        sample.Credential = OtherKey;
        sample.Endpoint.Respond = _ => Success(Body);
        var waiting = await sample.Step(29);
        Assert.AreEqual(2, sample.Endpoint.Calls);
        Assert.IsNull(waiting.Value);
        Assert.AreNotSame(original.Scope, waiting.Scope);
        var recovered = await sample.Step(1);
        Assert.AreEqual(3, sample.Endpoint.Calls);
        Assert.AreEqual(38L, recovered.Value!.Value.AsInt64());
        Assert.AreSame(waiting.Scope, recovered.Scope);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RetryAfterSurvivesRolloverWallClockAndCredentialChanges(bool rotate)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ =>
        {
            if (rotate) sample.Credential = OtherKey;
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.Date = At;
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(At.AddMinutes(7));
            return reply;
        };
        Assert.IsNull((await sample.Step()).Value);
        sample.Endpoint.Respond = _ => Success(Body);
        sample.Clock.AdjustWallClock(86400);
        Assert.IsNull((await sample.Step(419)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        Assert.AreEqual(38L, (await sample.Step(1)).Value!.Value.AsInt64());
        Assert.AreEqual(2, sample.Endpoint.Calls);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task AFullDayRetryAfterPreventsPrematurePolling(HttpStatusCode status)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ =>
        {
            var reply = new HttpResponseMessage(status);
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromDays(1));
            return reply;
        };
        var first = await sample.Step();
        Assert.IsNull(first.Value);
        Assert.AreEqual(status == HttpStatusCode.TooManyRequests ? "rate_limited" : "openrouter_request_failed",
            first.ErrorCode);
        sample.Endpoint.Respond = _ => Success(Body);
        sample.Credential = OtherKey;
        sample.Clock.AdjustWallClock(86400);
        Assert.IsNull((await sample.Step(86399)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        Assert.AreEqual(38L, (await sample.Step(1)).Value!.Value.AsInt64());
        Assert.AreEqual(2, sample.Endpoint.Calls);
    }

    [TestMethod]
    [DataRow("999999999999999999999999999999999999")]
    [DataRow("not-a-delay")]
    [DataRow("Fri, 31 Dec 9999 23:59:59 GMT")]
    [DataRow("2147483647")]
    [DataRow("172800")]
    public async Task AnUnusableOrLongerRetryAfterDefersForOneDay(string retry)
    {
        using var sample = new Fixture();
        sample.Endpoint.Respond = _ =>
        {
            var reply = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            Assert.IsTrue(reply.Headers.TryAddWithoutValidation("Retry-After", retry));
            return reply;
        };
        Assert.IsNull((await sample.Step()).Value);
        sample.Endpoint.Respond = _ => Success(Body);
        Assert.IsNull((await sample.Step(86399)).Value);
        Assert.AreEqual(1, sample.Endpoint.Calls);
        Assert.AreEqual(38L, (await sample.Step(1)).Value!.Value.AsInt64());
    }

    [TestMethod]
    [DataRow("redirect")]
    [DataRow("oversized")]
    [DataRow("stream")]
    [DataRow("network")]
    public async Task UntrustedRepliesCannotLeakOrReplaceAValue(string scenario)
    {
        using var sample = new Fixture();
        Assert.IsNotNull((await sample.Step()).Value);
        sample.Endpoint.Respond = _ => scenario switch
        {
            "redirect" => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://invalid.example/") } },
            "oversized" => Success(Body + new string(' ', 65537)),
            "stream" => new(HttpStatusCode.OK)
            {
                Content = new StreamContent(new NonSeekable(Encoding.UTF8.GetBytes(Body + new string(' ', 65537))))
            },
            _ => throw new HttpRequestException("private-label")
        };
        var bad = await sample.Step(60);
        Assert.AreEqual(MetricState.Error, bad.State);
        Assert.IsNull(bad.Value);
        Assert.IsFalse(bad.ErrorCode!.Contains("private-", StringComparison.Ordinal));
        Assert.AreEqual(2, sample.Endpoint.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyAnExplicitGrantFeedsTheNativePreviewPipeAndReopenedHistory(bool enabled)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var keyReads = 0;
        using var endpoint = new Endpoint();
        var directory = Directory.CreateTempSubdirectory("cerith-openrouter-");
        try
        {
            var database = Path.Combine(directory.FullName, "fixture.db");
            var policy = SourcePermissions.Load(directory.FullName).Save(enabled ? [Grant, "history"] : ["history"]);
            var pipe = "cerith-openrouter-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
            var configured = Cerith.TelemetryService.Program.CreateSources(registry, bus, null, stop, directory.FullName);
            Assert.IsTrue(configured.Ai.ContainsKey(Grant));
            var sources = configured with
            {
                Ai = configured.Ai.ToDictionary(p => p.Key, p => p.Key == Grant ? RunFixture :
                    (Func<Task>)(() => throw new AssertFailedException("Unexpected source."))),
                History = () => HistoryStore.OpenWriter(database, registry),
                Server = () => server,
                Hardware = () => throw new AssertFailedException("No real hardware."),
                Gaming = () => throw new AssertFailedException("No real game.")
            };
            await using var client = new NamedPipeMetricClient(pipe);
            try
            {
                await client.ConnectAsync(Id, stop.Token);
            }
            catch
            {
                await stop.CancelAsync();
                await server.WaitAsync(TimeSpan.FromSeconds(3));
                throw;
            }

            var service = Cerith.TelemetryService.Program.RunSourcesAsync(sources, policy, registry, bus, stop);
            try
            {
                var pages = WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, policy.State, policy.Enabled, true);
                Assert.AreEqual(enabled ? 1 : 0, pages.Length);
                if (enabled)
                {
                    await using var reader = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
                    Assert.IsTrue(await reader.MoveNextAsync());
                    var row = pages.Single().Composition.Rows.Single();
                    Assert.AreEqual(Id.Value, row.Id);
                    Assert.IsTrue(pages.Single().CanDisplay(0, client.Descriptor));
                    Assert.AreEqual("quota_remaining_count", client.Descriptor!.SemanticType);
                    Assert.AreEqual("requests", client.Descriptor.Unit);
                    Assert.AreEqual(TimeSpan.FromDays(1), reader.Current.WindowDuration);
                    Assert.IsNull(reader.Current.Scope);
                    Assert.AreEqual("38 requests", MetricPresentation.Create(new(Id, row.Format),
                        client.Descriptor, reader.Current).ValueText);
                    Assert.AreEqual(1, endpoint.Calls);
                }
                else
                {
                    Assert.AreEqual(0, endpoint.Calls);
                    Assert.AreEqual(0, keyReads);
                    Assert.IsFalse(registry.TryGet(Id, out _));
                }
            }
            finally
            {
                await stop.CancelAsync();
                await service.WaitAsync(TimeSpan.FromSeconds(6));
            }

            using var history = HistoryStore.OpenReader(database);
            var catalog = history.ReadCatalog(numericOnly: true);
            Assert.AreEqual(enabled ? 1 : 0, catalog.Count);
            if (enabled)
            {
                var series = catalog.Single();
                Assert.AreEqual(Id, series.MetricId);
                Assert.AreEqual(TimeSpan.FromDays(1), series.WindowDuration);
                // v5 deliberately keeps unlisted source/unit labels opaque; the public id carries both.
                Assert.IsNull(series.Source);
                Assert.IsNull(series.Unit);
                var raw = history.ReadRaw(Id, At.AddSeconds(-1), At.AddSeconds(1)).Single();
                Assert.AreEqual(38L, raw.Value!.Value.AsInt64());
                var text = Encoding.Latin1.GetString(File.ReadAllBytes(database));
                Assert.IsFalse(text.Contains(Key, StringComparison.Ordinal));
                Assert.IsFalse(text.Contains("private-", StringComparison.Ordinal));
            }

            async Task RunFixture()
            {
                using var provider = new OpenRouterDailyProvider(registry, bus,
                    () => { Interlocked.Increment(ref keyReads); return Key; }, endpoint, new Clock());
                await provider.RunAsync(stop.Token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static HttpResponseMessage Success(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _at = At;
        private long _stamp;
        public override DateTimeOffset GetUtcNow() => _at;
        internal bool FailMonotonic { get; set; }
        public override long GetTimestamp() => FailMonotonic ? throw new InvalidOperationException("fixture") : _stamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        internal void Advance(int seconds)
        {
            _at = _at.AddSeconds(seconds);
            _stamp += TimeSpan.FromSeconds(seconds).Ticks;
        }
        internal void AdjustWallClock(int seconds) => _at = _at.AddSeconds(seconds);
    }

    private sealed class NonSeekable(byte[] body) : MemoryStream(body)
    {
        public override bool CanSeek => false;
    }

    private sealed class WaitingEndpoint : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { Cancelled.TrySetResult(); }
            throw new AssertFailedException("Expected cancellation.");
        }
    }

    private sealed class Endpoint : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        internal Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => Success(Body);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual("https://openrouter.ai/api/v1/key", request.RequestUri!.AbsoluteUri);
            Assert.IsNull(request.Content);
            Assert.AreEqual("Bearer", request.Headers.Authorization?.Scheme);
            Assert.IsTrue(request.Headers.Authorization?.Parameter is Key or OtherKey);
            Assert.IsFalse(request.Headers.Contains("Cookie"));
            Assert.IsFalse(request.Headers.Contains("x-api-key"));
            Calls++;
            return Task.FromResult(Respond(request));
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly MetricBus _bus = new(1);
        private readonly List<MetricSnapshot> _snapshots = [];
        private readonly IDisposable _tap;
        private readonly OpenRouterDailyProvider _provider;
        internal string? Credential { get; set; } = Key;
        internal Clock Clock { get; } = new();
        internal Endpoint Endpoint { get; } = new();
        internal MetricRegistry Registry { get; } = new();

        internal Fixture()
        {
            _tap = _bus.Tap(_snapshots.Add);
            _provider = new(Registry, _bus, () => Credential, Endpoint, Clock);
        }

        internal async Task<MetricSnapshot> Step(int seconds = 0)
        {
            Clock.Advance(seconds);
            _snapshots.Clear();
            await _provider.StepAsync(CancellationToken.None);
            return _snapshots.Single();
        }

        public void Dispose()
        {
            _provider.Dispose();
            _tap.Dispose();
            _bus.Dispose();
        }
    }
}
