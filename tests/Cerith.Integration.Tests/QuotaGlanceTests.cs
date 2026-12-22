#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class QuotaGlanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<string, (MetricDescriptor Descriptor, MetricSnapshot Snapshot)> _readings = [];

    private static QuotaPreset Page(string grant) => QuotaPreset.Added([], [grant]).Single();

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
        Assert.AreEqual(AntigravityPreview.Waiting, Card("antigravity-callback").Status);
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
        foreach (var page in QuotaPreset.Added([], SourcePermissions.Supported))
        {
            var names = page.VisibleRows(_ => true).Where(i => !page.IsResetRow(i))
                .Select(i => MetricLabels.Meter(new(page.Composition.Rows[i].Id), "?", null)).ToArray();
            CollectionAssert.AllItemsAreUnique(names, page.Label);
            CollectionAssert.DoesNotContain(names, "?", page.Label);
        }
    }
}
