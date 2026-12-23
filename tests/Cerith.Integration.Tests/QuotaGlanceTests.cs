#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class QuotaGlanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<string, (MetricDescriptor Descriptor, MetricSnapshot Snapshot)> _readings = [];

    public TestContext TestContext { get; set; } = null!;

    private static QuotaPreset Page(string grant) => QuotaPreset.For([grant]).Single();

    private void Percent(string id, double? value, MetricState state = MetricState.Fresh, int minutesOld = 0,
        TimeSpan? window = null, string source = "synthetic", string? code = null) =>
        _readings[id] = (new(new(id), "Provider meter", "quota_remaining", MetricValueKind.Double, unit: "%"),
            new(new(id), value is { } v ? MetricValue.From(v) : null, Now.AddMinutes(-minutesOld), state,
                value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, source, code) { WindowDuration = window });

    private void Reset(string id, TimeSpan left, MetricState state = MetricState.Fresh) =>
        _readings[id] = (new(new(id), "Provider reset", "timestamp", MetricValueKind.DateTimeOffset),
            new(new(id), MetricValue.From(Now + left), Now, state, MetricConfidence.Measured, "synthetic"));

    private GlanceCard Card(string grant)
    {
        var page = Page(grant);
        string Id(int i) => page.Composition.Rows[i].Id;
        return GlanceCard.Create(page, i => _readings.TryGetValue(Id(i), out var r) ? r.Descriptor : null,
            i => _readings.TryGetValue(Id(i), out var r) ? r.Snapshot : null, Now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture);
    }

    [TestMethod]
    public void EachAllowanceShowsOnlyTheResetReportedForItself()
    {
        Percent("ai.codex.quota.primary.remaining", 77, window: TimeSpan.FromHours(5));
        Percent("ai.codex.quota.secondary.remaining", 42, window: TimeSpan.FromDays(7));
        Reset("ai.codex.quota.primary.reset", new TimeSpan(2, 14, 59));

        var card = Card("codex");

        Assert.AreEqual("Codex", card.Title);
        Assert.AreEqual("Fresh", card.Status);
        CollectionAssert.AreEqual(new[] { "5\u00a0h", "Weekly" }, card.Meters.Select(m => m.Label).ToArray());
        CollectionAssert.AreEqual(new[] { "77", "42" }, card.Meters.Select(m => m.Value).ToArray());
        CollectionAssert.AreEqual(new[] { "resets in 2\u00a0h 14\u00a0min", null }, card.Meters.Select(m => m.Reset).ToArray());
        StringAssert.Contains(card.Meters[0].AccessibleName, "22 December 2026 14:14:59 UTC+00:00");
    }

    [TestMethod]
    public void AnElapsedResetIsNotACountdownAndAWithdrawnOneDisappears()
    {
        Percent("ai.codex.quota.primary.remaining", 5);
        Reset("ai.codex.quota.primary.reset", TimeSpan.Zero);
        Assert.AreEqual("reset time passed", Card("codex").Meters[0].Reset);

        var id = new MetricId("ai.codex.quota.primary.reset");
        _readings[id.Value] = (_readings[id.Value].Descriptor,
            new(id, null, Now, MetricState.Unavailable, MetricConfidence.Unknown, "synthetic", "reset_elapsed"));
        Assert.IsNull(Card("codex").Meters[0].Reset);
    }

    [TestMethod]
    public void UsedIsNeverTurnedIntoLeft()
    {
        Percent("ai.commandcode.quota.5h.used_percent", 30);
        var meter = Card("command-code").Meters.Single();
        Assert.AreEqual(("30", " % used", 30d), (meter.Value, meter.Unit, meter.Percent));
        Percent("ai.codex.quota.primary.remaining", 99.6);
        Assert.AreEqual("99.6", Card("codex").Meters[0].Value, "Rounding must not claim a full allowance.");
    }

    [TestMethod]
    public void DifferentStatesStayOnTheirOwnMeters()
    {
        Percent("ai.codex.quota.primary.remaining", 77, MetricState.Stale, minutesOld: 4);
        Percent("ai.codex.quota.secondary.remaining", null, MetricState.Unavailable);
        var card = Card("codex");
        Assert.IsNull(card.Status);
        CollectionAssert.AreEqual(new[] { "Stale · 4\u00a0min ago", "Unavailable" }, card.Meters.Select(m => m.Status).ToArray());
        CollectionAssert.AreEqual(new[] { "77", "—" }, card.Meters.Select(m => m.Value).ToArray());
        Assert.IsNull(card.Meters[1].Percent, "A missing value has no bar.");
        Assert.AreEqual("", card.Meters[1].Unit);
    }

    [TestMethod]
    public void ASourceWithoutReadingsSaysWhyOnce()
    {
        Assert.IsTrue(Card("codex").Shows(GlanceCard.Waiting("Codex")));

        Percent("ai.codex.quota.primary.remaining", null, MetricState.Error, code: "rate_limited");
        Percent("ai.codex.quota.secondary.remaining", null, MetricState.Error, code: "rate_limited");
        var card = Card("codex");
        Assert.AreEqual((MetricState.Error, "Error · Rate limit reached", 0), (card.State, card.Status, card.Meters.Length));
        Assert.AreEqual("No reading yet", Card("antigravity-callback").Status);
    }

    [TestMethod]
    public void AnExpiredGroupDoesNotRelabelTheReadingsThatRemain()
    {
        const string agy = "Antigravity.StatusLine.Callback.v1", quota = "ai.antigravity-callback.quota.";
        Percent(quota + "gemini-weekly.remaining", 93, MetricState.Stale, minutesOld: 4, source: agy);
        Percent(quota + "gemini-5h.remaining", null, MetricState.Unavailable, source: agy, code: "callback_expired");
        var card = Card("antigravity-callback");
        Assert.AreEqual("93", card.Meters.Single().Value);
        Assert.AreEqual("Received 4\u00a0min ago", card.Status);
        Assert.IsTrue(card.Expired, "One allowance ended, so the client is asked again sooner.");
        Percent(quota + "gemini-5h.remaining", null, MetricState.Unavailable, source: agy, code: "callback_waiting");
        Assert.IsFalse(Card("antigravity-callback").Expired, "An allowance the account does not have is not a lost one.");
    }

    [TestMethod]
    [DataRow("codex", "ai.codex.quota.primary.remaining", 10d, true)]
    [DataRow("codex", "ai.codex.quota.primary.remaining", 10.1, false)]
    [DataRow("command-code", "ai.commandcode.quota.5h.used_percent", 90d, true)]
    [DataRow("command-code", "ai.commandcode.quota.5h.used_percent", 8d, false)]
    public void AnAllowanceIsLowFromTenPercentLeft(string grant, string id, double value, bool low)
    {
        Percent(id, value);
        var meter = Card(grant).Meters.Single();
        Assert.AreEqual(low, meter.Low);
        Assert.AreEqual(low, meter.AccessibleName.Contains(", low,", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AnAllowanceAtItsLimitIsLowHoweverTheSourceCountsIt()
    {
        void Report(string id, MetricValue value, string unit, string semantic) => _readings[id] =
            (new(new(id), "Provider meter", semantic, value.Kind, unit: unit),
                new(new(id), value, Now, MetricState.Fresh, MetricConfidence.Measured, "synthetic"));
        (string, double?, double?, bool) Seen(string grant) =>
            Card(grant) is { Meters: [var meter] } card ? (meter.Value, meter.Percent, card.Left, meter.Low) : default;

        Report("ai.mistral.billing.vibe.used_percent", MetricValue.From(97m), "%", "quota_used");
        Assert.AreEqual(("97", 97d, 3d, true), Seen("mistral-billing"));
        // Past its own limit the bar is full, the number says by how much, and nothing is left.
        Percent("ai.commandcode.quota.5h.used_percent", 104);
        Assert.AreEqual(("104", 100d, 0d, true), Seen("command-code"));
        // A count has no known total: only zero says how much is left.
        const string requests = "ai.openrouter.quota.free_utc_day.requests.remaining";
        Report(requests, MetricValue.From(0L), "requests", "quota_remaining_count");
        Assert.AreEqual(("0", null, 0d, true), Seen("openrouter-daily"));
        Report(requests, MetricValue.From(1L), "requests", "quota_remaining_count");
        Assert.AreEqual(("1", null, null, false), Seen("openrouter-daily"));
    }

    [TestMethod]
    public void TheTightestAllowanceOrdersItsCardUntilItsResetPasses()
    {
        Assert.IsNull(Card("codex").Left);
        Percent("ai.commandcode.quota.5h.used_percent", 95);
        Assert.AreEqual(5d, Card("command-code").Left);
        Percent("ai.codex.quota.primary.remaining", 77);
        Percent("ai.codex.quota.secondary.remaining", 8, MetricState.Stale, minutesOld: 30);
        Reset("ai.codex.quota.secondary.reset", TimeSpan.FromMinutes(10));
        Assert.AreEqual((8d, true), (Card("codex").Left, Card("codex").Meters[1].Low));

        // The allowance is full again, or used by something else: 8% from before says neither.
        Reset("ai.codex.quota.secondary.reset", TimeSpan.FromMinutes(-10));
        var card = Card("codex");
        Assert.AreEqual((77d, false, "8"), (card.Left, card.Meters[1].Low, card.Meters[1].Value));

        // A reading from after that date does count, even if the source still reports the old date.
        Percent("ai.codex.quota.secondary.remaining", 9);
        Assert.AreEqual((9d, true), (Card("codex").Left, Card("codex").Meters[1].Low));
    }

    [TestMethod]
    public void AStaleResetBesideAFreshAmountSaysSo()
    {
        Percent("ai.codex.quota.primary.remaining", 77);
        Reset("ai.codex.quota.primary.reset", TimeSpan.FromHours(2), MetricState.Stale);
        Assert.AreEqual("resets in 2\u00a0h · stale", Card("codex").Meters[0].Reset);
    }

    [TestMethod]
    [Timeout(20_000, CooperativeCancellation = true)]
    public async Task SeveralSourcesShareOneWatchThatEndsWhenPermissionIsWithdrawn()
    {
        var pipe = $"Cerith-Glance-{Guid.NewGuid():N}";
        using var life = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        using var bus = new MetricBus(4);
        var server = new NamedPipeMetricServer(pipe, bus, new MetricRegistry()).RunAsync(life.Token);
        var pages = QuotaPreset.For(["codex", "claude-callback"]);
        var borrowed = new MetricSubscription(new(pages[0].Composition.Rows[0].Id), new MetricConnectionAttempt(), pipe);
        var borrowedRun = borrowed.RunAsync(life.Token);
        MetricSubscription[] seen = [];
        int renders = 0;
        bool allowed = true;

        var ended = await QuotaPreset.WatchAsync(pages, pipe, () => allowed, readings =>
        {
            seen = readings;
            renders++;
            allowed = false;
        }, life.Token, [borrowed]);

        Assert.IsFalse(ended, "A withdrawn permission ends the watch.");
        Assert.AreEqual(1, renders, "Nothing is painted after permission is withdrawn.");
        CollectionAssert.AreEquivalent(pages.SelectMany(p => p.Composition.Rows).Select(r => r.Id).ToArray(),
            seen.Select(r => r.MetricId.Value).ToArray());
        Assert.IsTrue(seen.Contains(borrowed) && borrowed.IsReading(borrowed.MetricId, pipe), "The layout's reader keeps running.");
        Assert.IsFalse(seen.Any(r => r != borrowed && r.IsReading(r.MetricId, pipe)), "Every reader opened for the cards is closed.");
        await life.CancelAsync();
        await Task.WhenAll(borrowedRun, server);
    }

    [TestMethod]
    [DataRow(0, 0, 0, 59, "under 1\u00a0min")]
    [DataRow(0, 0, 14, 59, "14\u00a0min")]
    [DataRow(0, 2, 0, 30, "2\u00a0h")]
    [DataRow(0, 23, 59, 59, "23\u00a0h 59\u00a0min")]
    [DataRow(3, 4, 59, 0, "3\u00a0d 4\u00a0h")]
    public void ACountdownRoundsDown(int days, int hours, int minutes, int seconds, string expected) =>
        Assert.AreEqual(expected, GlanceCard.Duration(new(days, hours, minutes, seconds)));

    [TestMethod]
    public void EveryMeterOfASourceHasItsOwnShortName()
    {
        foreach (var page in QuotaPreset.For(SourcePermissions.Supported))
        {
            var names = page.VisibleRows(_ => true).Where(i => !page.IsResetRow(i))
                .Select(i => MetricLabels.Meter(new(page.Composition.Rows[i].Id), "?", null)).ToArray();
            CollectionAssert.AllItemsAreUnique(names, page.Label);
            CollectionAssert.DoesNotContain(names, "?", page.Label);
        }
    }
}
