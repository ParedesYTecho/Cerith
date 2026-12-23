#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class CompositionTemplatesTests
{
    [TestMethod]
    public void BatteryShortcutAppendsOnlyToTheDraftAndOnlyAppearsInGaming()
    {
        var saved = new MetricComposition((CompositionRow[])[
            new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0"),
            new(CompositionKind.Text, "game.fps.display.p01", "0.00")]);
        var before = saved.Serialize();
        var draft = saved.Rows.ToList();
        var templates = new CompositionTemplates(draft);

        Assert.AreEqual(2, templates.AddBattery());

        CollectionAssert.AreEqual(saved.Rows.ToArray(), draft.Take(2).ToArray());
        Assert.AreEqual(new CompositionRow(CompositionKind.Text, "system.battery.charge", "0"), draft[2]);
        var preview = new MetricComposition(draft);
        Assert.AreEqual(draft[2], WidgetWorkspaceProjection.Create(preview, WidgetWorkspace.Game).Details[^1]);
        CollectionAssert.AreEqual(new[] { draft[0] },
            WidgetWorkspaceProjection.Create(preview, WidgetWorkspace.Ai).Details.ToArray());
        Assert.AreEqual(before, saved.Serialize());
    }

    [TestMethod]
    public void BatteryShortcutAtCapacitySelectsAnExistingCustomRowWithoutChangingOrderOrStyle()
    {
        var draft = Enumerable.Range(0, 15).Select(i =>
            new CompositionRow(CompositionKind.Text, $"fixture.{i}", "0")).ToList();
        var custom = new CompositionRow(CompositionKind.Bar, "system.battery.charge", "0.00", 0, 100);
        draft.Insert(3, custom);
        var original = draft.ToArray();
        var templates = new CompositionTemplates(draft);

        Assert.AreEqual(3, templates.AddBattery());
        CollectionAssert.AreEqual(original, draft.ToArray());
    }

    [TestMethod]
    public void BatteryShortcutAtCapacityWithoutBatteryLeavesTheDraftUnchanged()
    {
        var original = Enumerable.Range(0, MetricComposition.MaximumRows).Select(i =>
            new CompositionRow(CompositionKind.Text, $"fixture.{i}", "0")).ToArray();
        var draft = original.ToList();

        Assert.IsNull(new CompositionTemplates(draft).AddBattery());
        CollectionAssert.AreEqual(original, draft.ToArray());
    }

    [TestMethod]
    public void FocusedLayoutsUseKnownReadingsAndRoundTripThroughTheExistingFormat()
    {
        var pc = CompositionTemplates.Pc;
        var gaming = CompositionTemplates.Gaming;
        CollectionAssert.AreEqual(new[] { "cpu.total.usage", "ram.usage", "system.uptime.seconds" },
            pc.OverviewRows().Select(r => r.Id).ToArray());
        Assert.AreEqual(MetricComposition.UptimeExample, pc.Rows[2]);
        CollectionAssert.AreEqual(new[] { "game.fps.display.interval", "game.frametime.display.interval", "game.fps.display.p01" },
            gaming.OverviewRows().Select(r => r.Id).ToArray());
        var defaultGaming = CompositionTemplates.DefaultGaming;
        CollectionAssert.AreEqual(
            WidgetWorkspaceProjection.Create(MetricComposition.Default, WidgetWorkspace.Game).Details.ToArray(),
            defaultGaming.Rows.ToArray());
        CollectionAssert.AreEqual(new[] { "game.fps.display.interval", "game.frametime.display.interval" },
            WidgetWorkspaceProjection.Create(gaming, WidgetWorkspace.Game).Compact.Select(r => r.Id).ToArray());
        foreach (var layout in new[] { pc, gaming })
        {
            Assert.AreEqual(3, layout.Rows.Length);
            Assert.IsTrue(layout.Rows.All(r => r.Kind == CompositionKind.Text));
            var parsed = MetricComposition.Parse(Encoding.UTF8.GetBytes(layout.Serialize()));
            CollectionAssert.AreEqual(layout.Rows.ToArray(), parsed.Rows.ToArray());
        }
    }

    [TestMethod]
    public void FramePacingPairsRateWithTheLongestIntervalInCompactWithoutReplacingAiOrEnablingGaming()
    {
        var saved = MetricComposition.Default;
        var original = saved.Rows.ToArray();
        var draft = original.ToList();
        var templates = new CompositionTemplates(draft);
        Assert.AreEqual(0, templates.PreviewGaming(CompositionTemplates.FramePacing, 1));

        var parsed = MetricComposition.Parse(Encoding.UTF8.GetBytes(new MetricComposition(draft).Serialize()));
        var game = WidgetWorkspaceProjection.Create(parsed, WidgetWorkspace.Game);
        CollectionAssert.AreEqual(new[] { "game.fps.display.interval", "game.frametime.display.interval.max" },
            game.Compact.Select(row => row.Id).ToArray());
        CollectionAssert.AreEqual(new[] { "game.frametime.display.interval", "game.fps.display.p01" },
            game.Details.Skip(2).Select(row => row.Id).ToArray());
        // Different precision could make a 6.24 ms peak appear lower than a 6.23 ms mean.
        Assert.AreEqual(game.Details[2].Format, game.Compact[1].Format);
        CollectionAssert.AreEqual(AiRows(original), AiRows(parsed.Rows));
        var enabled = new HashSet<string> { "codex" };
        Assert.AreEqual(WorkspaceViewState.ChooseSources, game.State(SourcePolicyState.Valid, enabled, true));
        Assert.AreEqual(1, templates.Restore());
        CollectionAssert.AreEqual(original, draft.ToArray());
    }

    [TestMethod]
    public async Task EditedTrialReloadsWithSharedMetricOrderAndDoesNotMutateTheTemplate()
    {
        var fixture = Directory.CreateTempSubdirectory("CerithLayout-");
        var file = Path.Combine(fixture.FullName, "layout.db");
        try
        {
            var store = new MetricCompositionStore(file);
            var before = await store.LoadAsync(CancellationToken.None);
            var rows = CompositionTemplates.Pc.Rows.ToList();
            var templates = new CompositionTemplates(rows);
            templates.PreviewGaming(CompositionTemplates.Gaming, 1);
            rows.Insert(0, new(CompositionKind.Sparkline, "game.frametime.display.interval", "0.000", 0, 100));
            Assert.AreEqual(0, fixture.GetFiles().Length);

            await store.SaveAsync(new MetricComposition(rows), before, CancellationToken.None);
            var loaded = await new MetricCompositionStore(file).LoadAsync(CancellationToken.None);
            Assert.AreEqual(CompositionLoadState.Valid, loaded.State);
            var saved = loaded.Composition!;
            CollectionAssert.AreEqual(rows.ToArray(), saved.Rows.ToArray());
            CollectionAssert.AreEqual(new[] { "game.frametime.display.interval", "game.fps.display.interval" },
                saved.OverviewRows().Take(2).Select(r => r.Id).ToArray());
            var subscriptions = MetricSubscription.ForDistinctMetrics(saved.Rows.Select(r => new MetricId(r.Id)),
                new MetricConnectionAttempt(), "fixture");
            CollectionAssert.AreEqual(saved.OverviewRows().Select(r => r.Id).ToArray(),
                subscriptions.Select(s => s.MetricId.Value).ToArray());
            Assert.AreEqual("game.fps.display.interval", CompositionTemplates.Gaming.Rows[0].Id);
            Assert.AreEqual(3, CompositionTemplates.Gaming.Rows.Length);
        }
        finally
        {
            File.Delete(file);
            fixture.Delete();
        }
    }

    [TestMethod]
    public void TryingMultipleLayoutsKeepsTheOriginalDraftSelectionAndAllSixteenRows()
    {
        var live = new MetricComposition(Enumerable.Range(0, 16)
            .Select(i => new CompositionRow(CompositionKind.Bar, $"sample.{i}", "0.00", -1, 25)));
        var saved = live.Serialize();
        var draft = live.Rows.ToList();
        draft[14] = draft[0] with { Kind = CompositionKind.Sparkline, Maximum = 50 };
        var before = draft.ToArray();
        var templates = new CompositionTemplates(draft);

        templates.PreviewGaming(CompositionTemplates.Gaming, 14);
        draft.RemoveAt(0);
        templates.PreviewGaming(CompositionTemplates.Pc, 1);
        templates.PreviewGaming(CompositionTemplates.DefaultGaming, 0);
        Assert.AreEqual(CompositionTemplates.DefaultGaming.Serialize(), new MetricComposition(draft).Serialize());
        Assert.AreEqual(saved, live.Serialize());
        Assert.AreEqual(14, templates.Restore());
        CollectionAssert.AreEqual(before, draft.ToArray());
        Assert.IsNull(templates.Restore());
        CollectionAssert.AreEqual(before, draft.ToArray());
    }

    [TestMethod]
    public void RestoringAndTryingAgainUsesTheLatestEditsAndNotAnotherDialogsDraft()
    {
        var first = MetricComposition.Default.Rows.ToList();
        var second = CompositionTemplates.Gaming.Rows.ToList();
        var templates = new CompositionTemplates(first);
        var other = new CompositionTemplates(second);
        templates.PreviewGaming(CompositionTemplates.Pc, 1);
        other.PreviewGaming(CompositionTemplates.Pc, 2);
        Assert.AreEqual(1, templates.Restore());
        first.RemoveAt(0);
        var edited = first.ToArray();
        templates.PreviewGaming(CompositionTemplates.Gaming, 3);
        Assert.AreEqual(3, templates.Restore());
        CollectionAssert.AreEqual(edited, first.ToArray());
        Assert.AreEqual(2, other.Restore());
        CollectionAssert.AreEqual(CompositionTemplates.Gaming.Rows.ToArray(), second.ToArray());
    }

    [TestMethod]
    public void TestingGamingChoicesKeepsAiFieldsOrderAndLatestUnsavedEdits()
    {
        CompositionRow[] ai = [
            new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0"),
            new(CompositionKind.Bar, "ai.codex.quota.primary.remaining", "0.00", 0, 100),
            new(CompositionKind.Text, "ai.cursor.quota.plan.api.used_percent", "0.0")
        ];
        CompositionRow[] original = [ai[0], CompositionTemplates.Pc.Rows[0], ai[1], CompositionTemplates.Pc.Rows[2], ai[2]];
        var rows = original.ToList();
        var templates = new CompositionTemplates(rows);
        Assert.AreEqual(1, templates.PreviewGaming(CompositionTemplates.Gaming, 3));
        CollectionAssert.AreEqual(ai, AiRows(rows));
        CollectionAssert.AreEqual(CompositionTemplates.Gaming.Rows.ToArray(),
            WidgetWorkspaceProjection.Create(new MetricComposition(rows), WidgetWorkspace.Game).Details.ToArray());

        rows[4] = ai[1] with { Format = "0.000" };
        Assert.AreEqual(1, templates.PreviewGaming(CompositionTemplates.DefaultGaming, 4));
        Assert.AreEqual(ai[0], rows[0]);
        Assert.AreEqual(CompositionTemplates.DefaultGaming.Rows[0], rows[1]);
        CollectionAssert.AreEqual(new[] { ai[0], ai[1] with { Format = "0.000" }, ai[2] }, AiRows(rows));
        Assert.AreEqual(3, templates.Restore());
        CollectionAssert.AreEqual(original, rows.ToArray());
    }

    [TestMethod]
    public void ATemplateThatCannotFitLeavesTheCurrentDraftAndRestorePointUntouched()
    {
        const int full = MetricComposition.MaximumRows;
        var before = Enumerable.Range(1, full - 2).Select(i =>
            new CompositionRow(CompositionKind.Text, $"ai.fixture.{i}", "0.0")).ToArray();
        var rows = before.ToList();
        var templates = new CompositionTemplates(rows);
        Assert.IsNull(templates.PreviewGaming(CompositionTemplates.Pc, full - 3));
        Assert.IsNull(templates.Restore());
        CollectionAssert.AreEqual(before, rows.ToArray());

        rows.RemoveAt(full - 3);
        Assert.AreEqual(0, templates.PreviewGaming(CompositionTemplates.Gaming, full - 4));
        Assert.AreEqual(full, rows.Count);
        var trial = rows.ToArray();
        Assert.IsNull(templates.PreviewGaming(CompositionTemplates.FramePacing, 0));
        CollectionAssert.AreEqual(trial, rows.ToArray());
        Assert.IsNull(templates.PreviewGaming(CompositionTemplates.DefaultGaming, 0));
        CollectionAssert.AreEqual(trial, rows.ToArray());
        Assert.AreEqual(full - 4, templates.Restore());
        CollectionAssert.AreEqual(before[..(full - 3)], rows.ToArray());
    }

    private static CompositionRow[] AiRows(IEnumerable<CompositionRow> rows) =>
        rows.Where(row => WidgetWorkspaceProjection.ForMetric(row.Id) == WidgetWorkspace.Ai).ToArray();

    [TestMethod]
    public void AnInvalidDraftIsNotReplacedByATemplate()
    {
        var rows = MetricComposition.Default.Rows.ToList();
        rows[0] = rows[0] with { Id = "" };
        var before = rows.ToArray();
        var templates = new CompositionTemplates(rows);
        Assert.Throws<InvalidDataException>(() => templates.PreviewGaming(CompositionTemplates.Pc, 0));
        Assert.IsNull(templates.Restore());
        CollectionAssert.AreEqual(before, rows.ToArray());
    }
}
