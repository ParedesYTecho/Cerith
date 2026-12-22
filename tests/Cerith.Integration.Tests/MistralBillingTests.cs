#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.MistralBilling;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class MistralBillingTests
{
    private const string Grant = "mistral-billing";
    private const string FakeKey = "fixture-only-Mistral-A";
    private const string UnmarkedBudget = """
        {"api_budget":{"initial_budget":"300","usage_percentage":"42.5","reset_at":"2031-02-01T00:00:00Z"},
        "vibe_budget":{"initial_budget":40,"currency":"EUR","usage_percentage":2.5,"reset_at":"2031-02-03T00:00:00+00:00",
        "payg_enabled":false}}
        """;
    private const string ApiMonth = """{"name":"month","counts_for":"customer","amount":300,"usage_percentage":42.5,"resets_at":"2031-02-01T00:00:00Z"}""";
    private const string VibeMonth = """{"name":"month","counts_for":"customer","amount":40,"usage_percentage":2.5,"resets_at":"2031-02-03T00:00:00Z"}""";
    private static string WithApiMonth => UnmarkedBudget.Replace("\"api_budget\":{", "\"api_budget\":{\"windows\":[" + ApiMonth + "],", StringComparison.Ordinal);
    private static string Budget => WithWindows(VibeMonth, addCustomerMonth: false);
    private static readonly MetricId ApiUsed = new("ai.mistral.billing.api.used_percent");
    private static readonly MetricId VibeReset = new("ai.mistral.billing.vibe.reset");
    private static readonly MetricId PersonalWeek = new("ai.mistral.billing.vibe.user.weekly.used_percent");
    private static readonly DateTimeOffset At = new(2031, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [TestMethod]
    [DataRow("plain", true)]
    [DataRow("terminator", true)]
    [DataRow("double terminator", false)]
    [DataRow("leading terminator", false)]
    [DataRow("space", false)]
    [DataRow("newline", false)]
    [DataRow("non ASCII", false)]
    public void CredentialDecoderAcceptsOnlyTheExpectedPasswordText(string fixture, bool valid)
    {
        var text = fixture switch
        {
            "plain" => FakeKey,
            "terminator" => FakeKey + "\0",
            "double terminator" => FakeKey + "\0\0",
            "leading terminator" => "\0" + FakeKey,
            "space" => FakeKey + " ",
            "newline" => FakeKey + "\n",
            "non ASCII" => FakeKey + "é",
            _ => throw new AssertFailedException()
        };
        Assert.AreEqual(valid ? FakeKey : "", MistralBillingCredential.DecodePassword(Encoding.Unicode.GetBytes(text)));
        Assert.AreEqual("", MistralBillingCredential.DecodePassword(Encoding.UTF8.GetBytes(FakeKey)));
        Assert.AreEqual("", MistralBillingCredential.DecodePassword(new byte[2562]));
        Assert.AreEqual("", MistralBillingCredential.DecodePassword([65, 0, 66]));
    }

    [TestMethod]
    public void BudgetNumbersAndExplicitResetsAreIndependent()
    {
        var (api, vibe, _, _, _, _, _) = MistralBillingParser.Read(Encoding.UTF8.GetBytes(Budget));
        Assert.AreEqual(42.5m, api!.Value.UsedPercent);
        Assert.AreEqual(2.5m, vibe!.Value.UsedPercent);
        Assert.AreEqual(At.AddMonths(1), api.Value.ResetAt);
        Assert.AreEqual(At.AddMonths(1).AddDays(2), vibe.Value.ResetAt);

        var notAllocated = Budget.Replace("\"300\",", "\"0\",\"currency\":null,", StringComparison.Ordinal);
        (api, vibe, _, _, _, _, _) = MistralBillingParser.Read(Encoding.UTF8.GetBytes(notAllocated));
        Assert.IsNull(api);
        Assert.AreEqual(2.5m, vibe!.Value.UsedPercent);
    }

    [TestMethod]
    [DataRow("4.25e1", "42.5")]
    [DataRow("1E+2", "100")]
    [DataRow("\"1.23000E1\"", "12.3")]
    [DataRow("1E-7", "0.0000001")]
    [DataRow("100000000000000000000000000000E-29", "1")]
    [DataRow("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    [DataRow("79.228162514264337593543950335", "79.228162514264337593543950335")]
    public void EquivalentExactBudgetNumbersDoNotDropTheOtherPool(string token, string expected)
    {
        var fixture = Budget.Replace("\"42.5\"", token, StringComparison.Ordinal);
        var reading = MistralBillingParser.Read(Encoding.UTF8.GetBytes(fixture));
        Assert.AreEqual(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), reading.Api!.Value.UsedPercent);
        Assert.AreEqual(2.5m, reading.Vibe!.Value.UsedPercent);
    }

    [TestMethod]
    [DataRow("1e-29")]
    [DataRow("79.228162514264337593543950336")]
    [DataRow("100.00000000000000000000000000001")]
    [DataRow("1e9999")]
    [DataRow("0e129")]
    public void UnrepresentableNumbersAreNeverRoundedIntoAnAllowedPercentage(string token)
    {
        var fixture = Budget.Replace("\"42.5\"", token, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => MistralBillingParser.Read(Encoding.UTF8.GetBytes(fixture)));
    }

    [TestMethod]
    [DataRow("2031-02-01T01:00:00.123456700+01:00")]
    [DataRow("2031-02-01t00:00:00.1234567z")]
    public void EquivalentExplicitInstantsPreserveEveryReportedTick(string instant)
    {
        var fixture = Budget.Replace("2031-02-01T00:00:00Z", instant, StringComparison.Ordinal);
        var reading = MistralBillingParser.Read(Encoding.UTF8.GetBytes(fixture));
        Assert.AreEqual(At.AddMonths(1).AddTicks(1234567), reading.Api!.Value.ResetAt);
        Assert.AreEqual(2.5m, reading.Vibe!.Value.UsedPercent);
    }

    [TestMethod]
    [DataRow("2031-02-01T00:00:00.123456701Z")]
    [DataRow("2031-02-01T00:00:00.1234567")]
    public void ResetNeverRoundsOrAssumesAnOffset(string instant)
    {
        var fixture = Budget.Replace("2031-02-01T00:00:00Z", instant, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => MistralBillingParser.Read(Encoding.UTF8.GetBytes(fixture)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MonthlyPermissionRequiresAffirmativeScopeForEachPool(bool apiOrganization)
    {
        using var bus = new MetricBus(1);
        var rows = new List<MetricSnapshot>();
        using var tap = bus.Tap(rows.Add);
        var body = apiOrganization ? WithApiMonth : UnmarkedBudget;
        using var endpoint = new Endpoint(_ => Success(body));
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, new Clock());
        await provider.StepAsync(CancellationToken.None);
        Assert.IsNull(rows.Single(s => s.MetricId == VibeReset).Value);
        Assert.AreEqual(apiOrganization, rows.Single(s => s.MetricId == ApiUsed).Value.HasValue);
        Assert.IsTrue(rows.Where(s => !s.Value.HasValue).All(s => s.State == MetricState.Unavailable &&
            s.ErrorCode == "mistral_month_scope_unverified"));
        Assert.AreEqual(1, endpoint.Calls);
    }

    [TestMethod]
    public void BudgetPercentagesDoNotDependOnAListOfLocalCurrencies()
    {
        var fixture = Budget.Replace("\"EUR\"", "\"GBP\"", StringComparison.Ordinal);
        var reading = MistralBillingParser.Read(Encoding.UTF8.GetBytes(fixture));
        Assert.AreEqual(42.5m, reading.Api!.Value.UsedPercent);
        Assert.AreEqual(2.5m, reading.Vibe!.Value.UsedPercent);
        Assert.AreEqual(At.AddMonths(1).AddDays(2), reading.Vibe.Value.ResetAt);
    }

    [TestMethod]
    [DataRow("\"EUR\"", "\"GB2\"")]
    [DataRow("\"EUR\"", "\"gbp\"")]
    [DataRow("\"300\",", "\"300\",\"currency\":null,")]
    [DataRow("\"300\",", "\"300\",\"currency\":\"EUR\",\"currency\":\"USD\",")]
    [DataRow("\"42.5\"", "100.0000000000000000000000001")]
    [DataRow("\"42.5\"", "\"100.000000000000000000000000000001\"")]
    [DataRow("\"42.5\"", "\"+42.5\"")]
    [DataRow("\"42.5\"", "-2")]
    [DataRow("2031-02-01T00:00:00Z", "2031-02-01T24:00:00Z")]
    [DataRow("2031-02-01T00:00:00Z", "2031-02-01T00:00Z")]
    [DataRow("2031-02-01T00:00:00Z", "2031-02-01T00:00:00")]
    [DataRow("2031-02-01T00:00:00Z", "2031-02-01T00:00:00-14:30")]
    [DataRow("\"vibe_budget\"", "\"other_budget\"")]
    [DataRow("\"payg_enabled\":false", "\"payg_enabled\":0")]
    public void ContradictoryOrMalformedReadingsFailTogether(string before, string after)
    {
        var malformed = Budget.Replace(before, after, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => MistralBillingParser.Read(Encoding.UTF8.GetBytes(malformed)));
    }

    [TestMethod]
    [DataRow(null, "mistral_key_required")]
    [DataRow("", "mistral_key_invalid")]
    [DataRow("bad\r\nHost: something", "mistral_key_invalid")]
    public async Task KeyMustBePresentAndValidBeforeAnyRequest(string? key, string reason)
    {
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var endpoint = new Endpoint(_ => throw new AssertFailedException("No key is eligible."));
        using var provider = new MistralBillingProvider(new(), bus, () => key, endpoint, new Clock());
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(0, endpoint.Calls);
        Assert.AreEqual(4, samples.Count);
        Assert.IsTrue(samples.All(s => s.Value is null && s.Scope is null && s.ErrorCode == reason));
    }

    [TestMethod]
    public async Task LateReadersReuseTheOriginalObservationAndExpiryNeverRefillsTheMeter()
    {
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var clock = new Clock();
        var body = Budget.Replace("2031-02-01T00:00:00Z", "2031-01-01T00:00:07Z", StringComparison.Ordinal);
        var endpoint = new Endpoint(_ => Success(body));
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        var first = samples.Single(s => s.MetricId == ApiUsed);
        Assert.AreEqual(42.5m, first.Value!.Value.AsDecimal());
        Assert.IsNotNull(first.Scope);
        samples.Clear();

        clock.Advance(TimeSpan.FromSeconds(3));
        await provider.StepAsync(CancellationToken.None);
        var replay = samples.Single(s => s.MetricId == ApiUsed);
        Assert.AreEqual(first.ObservedAt, replay.ObservedAt);
        Assert.AreSame(first.Scope, replay.Scope);
        Assert.AreEqual(first.Value, replay.Value);
        samples.Clear();

        clock.Advance(TimeSpan.FromSeconds(4));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(MetricState.Unavailable, samples.Single(s => s.MetricId == ApiUsed).State);
        Assert.IsNull(samples.Single(s => s.MetricId.Value == "ai.mistral.billing.api.reset").Value);
        Assert.AreEqual(MetricState.Fresh, samples.Single(s => s.MetricId == VibeReset).State);
        samples.Clear();

        clock.AdjustWallClock(TimeSpan.FromSeconds(-1));
        await provider.StepAsync(CancellationToken.None);
        Assert.IsNull(samples.Single(s => s.MetricId == ApiUsed).Value);
        Assert.AreEqual(MetricState.Fresh, samples.Single(s => s.MetricId == VibeReset).State);
        Assert.AreEqual(1, endpoint.Calls);
    }

    private static string WithWindows(string windows, bool addCustomerMonth = true)
    {
        return WithApiMonth.Replace("\"payg_enabled\":false", "\"payg_enabled\":false,\"windows\":[" +
            (addCustomerMonth ? VibeMonth + "," : "") + windows + "]", StringComparison.Ordinal);
    }

    [TestMethod]
    public void AnUnrepresentablePersonalMeterDoesNotWithdrawOtherWindows()
    {
        const string windows = """
            {"name":"5h","counts_for":"user","amount":100,"usage_percentage":1e-29,"resets_at":null},
            {"name":"week","counts_for":"user","amount":100,"usage_percentage":2.5e1,"resets_at":null}
            """;
        var reading = MistralBillingParser.Read(Encoding.UTF8.GetBytes(WithWindows(windows)), personalWindows: true);
        Assert.IsTrue(reading.FiveHour.Invalid);
        Assert.IsNull(reading.FiveHour.Budget);
        Assert.AreEqual(25m, reading.Weekly.Budget!.Value.UsedPercent);
        Assert.AreEqual(2.5m, reading.Vibe!.Value.UsedPercent);
    }

    [TestMethod]
    public async Task UserWindowsKeepExactUsedValuesOffsetsAndIndependentExpiry()
    {
        const string windows = """
            {"name":"week","counts_for":"user","amount":100,"used":0,"usage_percentage":0,"resets_at":null},
            {"name":"5h","counts_for":"user","amount":100,"used":12.34567890123,
             "usage_percentage":12.34567890123,"resets_at":"2031-01-01T01:00:07+01:00"},
            {"name":"week","counts_for":"customer","amount":100,"used":98,"usage_percentage":98,"resets_at":null}
            """;
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var clock = new Clock();
        var body = WithWindows(windows);
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, new Endpoint(_ => Success(body)), clock, personalWindows: true);
        await provider.StepAsync(CancellationToken.None);
        MetricSnapshot Row(string id) => samples.Single(s => s.MetricId.Value == "ai.mistral.billing.vibe.user." + id);
        Assert.AreEqual(12.34567890123m, Row("5h.used_percent").Value!.Value.AsDecimal());
        Assert.AreEqual(At.AddSeconds(7), Row("5h.reset").Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(TimeSpan.FromHours(5), Row("5h.used_percent").WindowDuration);
        Assert.AreEqual(0m, Row("weekly.used_percent").Value!.Value.AsDecimal());
        Assert.IsNull(Row("weekly.reset").Value);
        Assert.AreEqual(TimeSpan.FromDays(7), Row("weekly.used_percent").WindowDuration);
        samples.Clear();
        clock.Advance(TimeSpan.FromSeconds(7));
        await provider.StepAsync(CancellationToken.None);
        Assert.IsNull(Row("5h.used_percent").Value);
        Assert.IsNull(Row("5h.reset").Value);
        Assert.AreEqual(0m, Row("weekly.used_percent").Value!.Value.AsDecimal());
        Assert.AreEqual(2.5m, samples.Single(s => s.MetricId.Value == "ai.mistral.billing.vibe.used_percent").Value!.Value.AsDecimal());
    }

    [TestMethod]
    public async Task SeatAndDuplicatePersonalWindowsAreNeverPublishedAsOneUsersBalance()
    {
        const string windows = """
            {"name":"5h","counts_for":"seat","usage_percentage":23,"amount":50,"used":11.5,"resets_at":null},
            {"name":"week","counts_for":"user","usage_percentage":99,"amount":50,"used":49.5,"resets_at":null},
            {"name":"week","counts_for":"user","usage_percentage":0,"amount":50,"used":0,"resets_at":null}
            """;
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey,
            new Endpoint(_ => Success(WithWindows(windows))), new Clock(), personalWindows: true);
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(MetricState.Unavailable, samples.Single(s => s.MetricId.Value == "ai.mistral.billing.vibe.user.5h.used_percent").State);
        var bad = samples.Single(s => s.MetricId.Value == "ai.mistral.billing.vibe.user.weekly.used_percent");
        Assert.IsNull(bad.Value);
        Assert.AreEqual(MetricState.Error, bad.State);
        Assert.IsNotNull(samples.Single(s => s.MetricId == VibeReset).Value);
    }

    [TestMethod]
    public async Task MonthlyConsentDoesNotRegisterOrPublishPersonalWindowsFromTheSameResponse()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var rows = new List<MetricSnapshot>();
        using var tap = bus.Tap(rows.Add);
        using var endpoint = new Endpoint(_ => Success(WithWindows("""{"name":"week","counts_for":"user","amount":300,"usage_percentage":2.125,"resets_at":null}""")));
        using var provider = new MistralBillingProvider(registry, bus, () => FakeKey, endpoint, new Clock());
        await provider.StepAsync(CancellationToken.None);
        Assert.IsFalse(registry.TryGet(PersonalWeek, out _));
        Assert.AreEqual(4, rows.Count);
        Assert.IsTrue(rows.All(s => !s.MetricId.Value.Contains(".vibe.user.", StringComparison.Ordinal)));
        Assert.AreEqual(1, endpoint.Calls);
    }

    [TestMethod]
    [DataRow("seat")]
    [DataRow("user")]
    [DataRow("unrecognized")]
    public async Task WithdrawPersonalOrUnknownMonthlyScopeWithoutAKeyChange(string kind)
    {
        const string month = """{"name":"month","counts_for":"customer","amount":300,"usage_percentage":2.5,"resets_at":"2031-02-02T18:00:00-06:00"}""";
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var clock = new Clock();
        var body = WithWindows(month, addCustomerMonth: false);
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, new Endpoint(_ => Success(body)), clock);
        await provider.StepAsync(CancellationToken.None);
        var original = samples.Single(s => s.MetricId == VibeReset);
        Assert.IsNotNull(original.Scope);
        samples.Clear();
        body = WithWindows(month.Replace("customer", kind, StringComparison.Ordinal), addCustomerMonth: false);
        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None);
        var seat = samples.Single(s => s.MetricId == VibeReset);
        Assert.IsNull(seat.Value);
        Assert.AreEqual(MetricState.Unavailable, seat.State);
        Assert.IsNotNull(samples.Single(s => s.MetricId == ApiUsed).Value);
        samples.Clear();
        body = WithWindows(month, addCustomerMonth: false);
        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None);
        var returned = samples.Single(s => s.MetricId == VibeReset);
        Assert.AreEqual(original.Value, returned.Value);
        Assert.AreNotSame(original.Scope, returned.Scope);
    }

    [TestMethod]
    public async Task OwnerChangedInFlightSuppressesTheReplyAndSeparatesHistoryEpoch()
    {
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var clock = new Clock();
        string? key = FakeKey;
        var endpoint = new Endpoint(request =>
        {
            if (request.Headers.GetValues("x-api-key").Single() == FakeKey && clock.GetUtcNow() != At)
                key = "fixture-only-Mistral-B";
            return Success(Budget);
        });
        using var provider = new MistralBillingProvider(new(), bus, () => key, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        var first = samples.Single(s => s.MetricId == ApiUsed);
        Assert.IsNotNull(first.Value);
        samples.Clear();

        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(2, endpoint.Calls);
        Assert.IsTrue(samples.All(s => s.Value is null));
        samples.Clear();

        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None);
        var current = samples.Single(s => s.MetricId == ApiUsed);
        Assert.AreEqual(42.5m, current.Value!.Value.AsDecimal());
        Assert.IsNotNull(current.Scope);
        Assert.AreNotSame(first.Scope, current.Scope);
        Assert.AreEqual(3, endpoint.Calls);
        samples.Clear();

        key = null;
        await provider.StepAsync(CancellationToken.None);
        Assert.IsTrue(samples.All(s => s.Value is null && s.Scope is null && s.ErrorCode == "mistral_key_required"));
        Assert.AreEqual(3, endpoint.Calls);
    }

    [TestMethod]
    public async Task ReplacingAKeyCancelsTheOutstandingRequestWithoutBlockingPublication()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var key = FakeKey;
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var pending = new WaitingEndpoint();
        using var provider = new MistralBillingProvider(new(), bus, () => key, pending, clock);

        await provider.StepAsync(stop.Token);
        Assert.IsTrue(pending.Started.Task.IsCompletedSuccessfully);
        samples.Clear();
        key = "fixture-only-Mistral-B";
        clock.Advance(TimeSpan.FromSeconds(3));
        await provider.StepAsync(stop.Token);
        await pending.Cancelled.Task.WaitAsync(stop.Token);
        Assert.AreEqual(1, pending.Calls);
        Assert.AreEqual(4, samples.Count);
        Assert.IsTrue(samples.All(s => s.Value is null));
    }

    [TestMethod]
    public async Task ClockChangeInvalidatesTheCachedReceiptInsteadOfMakingItFreshAgain()
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var endpoint = new Endpoint(_ => Success(Budget));
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(4, samples.Count);
        Assert.IsTrue(samples.All(s => s.State == MetricState.Fresh));
        samples.Clear();

        clock.AdjustWallClock(TimeSpan.FromDays(-1));
        await provider.StepAsync(CancellationToken.None);
        clock.AdjustWallClock(TimeSpan.FromDays(1));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(1, endpoint.Calls);
        Assert.IsTrue(samples.All(s => s.Value is null && s.ErrorCode == "mistral_receipt_expired"));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized, "mistral_key_denied")]
    [DataRow(HttpStatusCode.Forbidden, "mistral_budget_forbidden")]
    public async Task DeniedCredentialDoesNotPromptOrRetryAfterThirtyMinutes(HttpStatusCode status, string reason)
    {
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var clock = new Clock();
        var endpoint = new Endpoint(_ => new(status) { Content = new StringContent("private fixture") });
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(30));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(1, endpoint.Calls);
        Assert.IsTrue(samples.All(s => s.Value is null && s.ErrorCode == reason));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task AForbiddenSeatRechecksOnlyOncePerSixHoursUntilActive(int forbiddenReplies)
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var rows = new List<MetricSnapshot>();
        using var tap = bus.Tap(rows.Add);
        var calls = 0;
        using var endpoint = new Endpoint(_ => ++calls == 1 || calls > forbiddenReplies + 1
            ? Success(Budget) : new(HttpStatusCode.Forbidden));
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        Assert.IsTrue(rows.Single(s => s.MetricId == ApiUsed).Value.HasValue);
        rows.Clear();
        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None); // First 403 withdraws the previous successful receipt.
        for (var denial = 1; denial <= forbiddenReplies; denial++)
        {
            Assert.IsTrue(rows.All(s => s.Value is null && s.ErrorCode == "mistral_budget_forbidden"));
            Assert.AreEqual(denial + 1, endpoint.Calls);
            rows.Clear();
            clock.AdjustWallClock(TimeSpan.FromSeconds(5)); // Must not shorten the monotonic cooldown.
            clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
            await provider.StepAsync(CancellationToken.None);
            Assert.AreEqual(denial + 1, endpoint.Calls);
            Assert.IsTrue(rows.All(s => s.Value is null));
            rows.Clear();
            clock.Advance(TimeSpan.FromSeconds(1));
            await provider.StepAsync(CancellationToken.None);
        }
        Assert.AreEqual(forbiddenReplies + 2, endpoint.Calls);
        Assert.IsTrue(rows.Single(s => s.MetricId == ApiUsed).Value.HasValue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OriginRetryAfterUsesMonotonicAdmissionAndIgnoresLocalClockAndOwnerChange(bool rotate)
    {
        using var bus = new MetricBus(1);
        var clock = new Clock();
        var first = true;
        var key = FakeKey;
        var endpoint = new Endpoint(_ =>
        {
            if (!first) return Success(Budget);
            first = false;
            if (rotate) key = "fixture-only-Mistral-B";
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(At.AddMinutes(7));
            response.Headers.Date = At;
            return response;
        });
        using var provider = new MistralBillingProvider(new(), bus, () => key, endpoint, clock);
        await provider.StepAsync(CancellationToken.None);
        clock.AdjustWallClock(TimeSpan.FromDays(1));
        clock.Advance(TimeSpan.FromMinutes(6));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(1, endpoint.Calls);
        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(2, endpoint.Calls);
    }

    [TestMethod]
    public async Task OverLimitStreamingBodyNeverBecomesReading()
    {
        using var bus = new MetricBus(1);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);
        var endpoint = new Endpoint(_ => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(Budget + new string(' ', 33000))))
        });
        using var provider = new MistralBillingProvider(new(), bus, () => FakeKey, endpoint, new Clock());
        await provider.StepAsync(CancellationToken.None);
        Assert.AreEqual(1, endpoint.Calls);
        Assert.IsTrue(samples.All(s => s.Value is null && s.ErrorCode == "mistral_billing_response_invalid"));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task SavedGrantControlsARealPipeViewAndScopedLocalHistory(bool enabled, bool separateFixtureConsent)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var clock = new Clock();
        var keyReads = 0;
        using var endpoint = new Endpoint(request =>
        {
            Assert.AreEqual(FakeKey, request.Headers.GetValues("x-api-key").Single());
            return Success(WithWindows("""{"name":"week","counts_for":"user","amount":300,"usage_percentage":2.125,"resets_at":null}"""));
        });
        var directory = Directory.CreateTempSubdirectory("cerith-mistral-");
        try
        {
            var database = Path.Combine(directory.FullName, "fixture.db");
            var policy = SourcePermissions.Load(directory.FullName).Save(enabled ? [Grant, "history"] : ["history"]);
            var pipe = "cerith-mistral-" + Guid.NewGuid().ToString("N");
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
            await using var usedClient = new NamedPipeMetricClient(pipe);
            await using var resetClient = new NamedPipeMetricClient(pipe);
            await using var personalClient = new NamedPipeMetricClient(pipe);
            try
            {
                await usedClient.ConnectAsync(ApiUsed, stop.Token);
                await resetClient.ConnectAsync(VibeReset, stop.Token);
                await personalClient.ConnectAsync(PersonalWeek, stop.Token);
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
                if (enabled)
                {
                    await using var used = usedClient.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
                    await using var reset = resetClient.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
                    Assert.IsTrue(await used.MoveNextAsync());
                    Assert.IsTrue(await reset.MoveNextAsync());
                    Assert.AreEqual(separateFixtureConsent, registry.TryGet(PersonalWeek, out _));
                    if (separateFixtureConsent)
                    {
                        await using var personal = personalClient.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
                        Assert.IsTrue(await personal.MoveNextAsync());
                        Assert.AreEqual(2.125m, personal.Current.Value!.Value.AsDecimal());
                        Assert.AreEqual(TimeSpan.FromDays(7), personal.Current.WindowDuration);
                        Assert.AreEqual("2.125 %", MetricPresentation.Create(new(PersonalWeek, "0.000"),
                            personalClient.Descriptor, personal.Current).ValueText);
                    }
                    Assert.AreEqual("42.50 %", MetricPresentation.Create(new(ApiUsed, "0.00"),
                        usedClient.Descriptor, used.Current).ValueText);
                    Assert.AreEqual(At.AddMonths(1).AddDays(2), reset.Current.Value!.Value.AsDateTimeOffset());
                    Assert.AreEqual("timestamp", resetClient.Descriptor!.SemanticType);
                    var preview = QuotaPreset.Added([], [Grant]).Single();
                    var rows = preview.Composition.Rows;
                    Assert.AreEqual(4, rows.Length);
                    Assert.AreEqual(ApiUsed.Value, rows[0].Id);
                    Assert.AreEqual(VibeReset.Value, rows[3].Id);
                    Assert.IsTrue(preview.CanDisplay(0, usedClient.Descriptor));
                    Assert.IsTrue(preview.CanDisplay(3, resetClient.Descriptor));
                    Assert.IsFalse((preview with { Grant = "codex" }).CanDisplay(3, resetClient.Descriptor));
                    Assert.IsNull(used.Current.Scope);
                    Assert.IsNull(reset.Current.WindowDuration);
                    Assert.AreEqual(1, endpoint.Calls);
                }
                else
                {
                    Assert.AreEqual(0, endpoint.Calls);
                    Assert.AreEqual(0, keyReads);
                    Assert.IsFalse(registry.TryGet(ApiUsed, out _));
                }
            }
            finally
            {
                await stop.CancelAsync();
                await service.WaitAsync(TimeSpan.FromSeconds(6));
            }

            using var store = HistoryStore.OpenReader(database);
            var series = store.ReadCatalog(numericOnly: true).Where(m => m.MetricId.Value.StartsWith("ai.mistral.", StringComparison.Ordinal)).ToArray();
            Assert.AreEqual(!enabled ? 0 : separateFixtureConsent ? 3 : 2, series.Length);
            if (enabled)
            {
                if (separateFixtureConsent)
                {
                    Assert.AreEqual(2.125m, store.ReadRaw(PersonalWeek, At.AddSeconds(-1), At.AddSeconds(1)).Single().Value!.Value.AsDecimal());
                    Assert.AreEqual(TimeSpan.FromDays(7), series.Single(m => m.MetricId == PersonalWeek).WindowDuration);
                }
                else Assert.IsFalse(series.Any(m => m.MetricId == PersonalWeek));
                Assert.AreEqual("%", series.Single(m => m.MetricId == ApiUsed).Unit);
                Assert.IsNull(series.Single(m => m.MetricId == ApiUsed).WindowDuration);
                var raw = store.ReadRaw(ApiUsed, At.AddSeconds(-1), At.AddSeconds(1)).Single();
                Assert.AreEqual(42.5m, raw.Value!.Value.AsDecimal());
                Assert.IsFalse(Encoding.Latin1.GetString(File.ReadAllBytes(database)).Contains(FakeKey, StringComparison.Ordinal));
            }
            Assert.IsFalse(Directory.Exists(Path.Combine(directory.FullName, "Cerith", "imports")));

            async Task RunFixture()
            {
                using var provider = new MistralBillingProvider(registry, bus,
                    () => { Interlocked.Increment(ref keyReads); return FakeKey; }, endpoint, clock,
                    personalWindows: separateFixtureConsent);
                await provider.RunAsync(stop.Token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static HttpResponseMessage Success(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _at = At;
        private long _stamp;
        public override DateTimeOffset GetUtcNow() => _at;
        public override long GetTimestamp() => _stamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        internal void Advance(TimeSpan amount)
        {
            _at += amount;
            _stamp += amount.Ticks;
        }

        internal void AdjustWallClock(TimeSpan amount) => _at += amount;
    }

    private sealed class WaitingEndpoint : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { Cancelled.TrySetResult(); }
            throw new AssertFailedException("Expected cancellation.");
        }
    }

    private sealed class Endpoint(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.AreEqual(HttpMethod.Get, request.Method);
            Assert.AreEqual(MistralBillingProvider.BudgetEndpoint, request.RequestUri);
            Assert.IsNull(request.Content);
            Assert.IsNull(request.Headers.Authorization);
            Assert.IsFalse(request.Headers.Contains("Cookie"));
            Assert.IsTrue(request.Headers.Contains("x-api-key"));
            Calls++;
            return Task.FromResult(respond(request));
        }
    }
}
