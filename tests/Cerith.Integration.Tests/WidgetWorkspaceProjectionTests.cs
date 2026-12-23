#nullable enable
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class WidgetWorkspaceProjectionTests
{
    private static HashSet<string> Grants(params string[] values) => new(values);

    private static CompositionRow Text(string metric) => new(CompositionKind.Text, metric, "0.00");

    [TestMethod]
    public void MixedV1LayoutKeepsSavedOrderVariantsAndASeparateCompactPairPerWorkspace()
    {
        var ram = Text("ram.usage");
        var reset = Text("ai.codex.quota.primary.reset");
        var fps = Text("game.fps.display");
        var fpsGraph = fps with { Kind = CompositionKind.Sparkline, Minimum = 0, Maximum = 240 };
        var used = Text("ai.commandcode.quota.5h.used_percent");
        var graph = used with { Kind = CompositionKind.Bar, Minimum = 0, Maximum = 100 };
        var openCode = Text("ai.opencode.activity.latest.tokens.input");
        var custom = Text("custom.telemetry.temperature");
        var composed = new MetricComposition([ram, reset, fps, used, fpsGraph, openCode, graph, custom]);
        var old = composed.Serialize();

        var game = WidgetWorkspaceProjection.Create(composed, WidgetWorkspace.Game);
        var ai = WidgetWorkspaceProjection.Create(composed, WidgetWorkspace.Ai);
        CollectionAssert.AreEqual(new[] {ram, fps, fpsGraph, custom}, game.Details.ToArray());
        CollectionAssert.AreEqual(new[] {reset, used, openCode, graph}, ai.Details.ToArray());
        CollectionAssert.AreEqual(new[] {ram, fps, custom}, game.Overview.ToArray());
        CollectionAssert.AreEqual(new[] {reset, used, openCode}, ai.Overview.ToArray());
        CollectionAssert.AreEqual(new[] {ram, fps}, game.Compact.ToArray());
        CollectionAssert.AreEqual(new[] {reset, used}, ai.Compact.ToArray());

        Assert.AreEqual(old, composed.Serialize());
        CollectionAssert.AreEqual(game.Details.ToArray(),
            WidgetWorkspaceProjection.Create(composed, WidgetWorkspace.Game).Details.ToArray());
    }

    [TestMethod]
    public void SwitchingToAnEmptyWorkspaceDoesNotBorrowOtherRowsOrChangeGrants()
    {
        var composition = new MetricComposition([Text("ai.codex.quota.primary.remaining")]);
        var game = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Game);
        var ai = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Ai);
        var enabled = Grants("codex", "history");

        Assert.AreEqual(0, game.Details.Length);
        Assert.AreEqual(0, game.Overview.Length);
        Assert.AreEqual(0, game.Compact.Length);
        Assert.AreEqual(1, ai.Compact.Length);
        Assert.AreEqual(WorkspaceViewState.ChooseSources, game.State(SourcePolicyState.Valid, enabled, true));
        Assert.AreEqual(WorkspaceViewState.Configured, ai.State(SourcePolicyState.Valid, enabled, true));
        CollectionAssert.AreEquivalent(new[] {"codex", "history"}, enabled.ToArray());
    }

    [TestMethod]
    public void SourcesAndConfirmationTakePriorityOverAnySavedLayout()
    {
        var projection = WidgetWorkspaceProjection.Create(
            new MetricComposition([Text("game.fps.display"), Text("ai.codex.quota.primary.remaining")]), WidgetWorkspace.Ai);
        Assert.AreEqual(WorkspaceViewState.CheckSources,
            projection.State(SourcePolicyState.Invalid, Grants("codex"), true));
        Assert.AreEqual(WorkspaceViewState.ChooseSources,
            projection.State(SourcePolicyState.Missing, Grants("codex"), true));
        Assert.AreEqual(WorkspaceViewState.ChooseSources,
            projection.State(SourcePolicyState.Valid, Grants("antigravity", "history", "hardware", "future"), true));
        Assert.AreEqual(WorkspaceViewState.ConfirmSources,
            projection.State(SourcePolicyState.Valid, Grants("github-copilot"), false));
        // Even a configured row can still be unavailable. A mode never interprets a value.
        Assert.AreEqual(WorkspaceViewState.Configured,
            projection.State(SourcePolicyState.Valid, Grants("codex"), true));
    }

    [TestMethod]
    public void AConfirmedApplicableSourceWithoutRowsOffersEditingButAnUnrelatedGrantDoesNot()
    {
        var layout = new MetricComposition([Text("cpu.total.usage")]);
        var snapshot = WidgetWorkspaceProjection.Create(layout, WidgetWorkspace.Ai);
        Assert.AreEqual(WorkspaceViewState.ConfirmSources,
            snapshot.State(SourcePolicyState.Valid, Grants("claude-desktop"), false));
        Assert.AreEqual(WorkspaceViewState.ConfigureMetrics,
            snapshot.State(SourcePolicyState.Valid, Grants("claude-desktop"), true));
        Assert.AreEqual(WorkspaceViewState.ChooseSources,
            snapshot.State(SourcePolicyState.Valid, Grants("hardware"), true));
    }

    [TestMethod]
    [DataRow("claude-desktop")]
    [DataRow("antigravity-callback")]
    public void DefaultCodexRowsDoNotStandInForAnotherConfirmedQuotaSource(string grant)
    {
        var layout = MetricComposition.Default;
        var saved = layout.Serialize();
        var ai = WidgetWorkspaceProjection.Create(layout, WidgetWorkspace.Ai);
        var enabled = Grants(grant);

        var state = ai.State(SourcePolicyState.Valid, enabled, true);
        Assert.AreEqual(WorkspaceViewState.ConfigureMetrics, state);
        Assert.IsNull(WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Ai, WorkspaceViewState.ChooseSources, state));
        CollectionAssert.AreEqual(new[] { grant }, WidgetWorkspaceProjection
            .QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Valid, enabled, true).Select(p => p.Grant).ToArray());
        Assert.AreEqual(saved, layout.Serialize());
        CollectionAssert.AreEqual(new[] { grant }, enabled.ToArray());
        Assert.AreEqual(WorkspaceViewState.ConfirmSources, ai.State(SourcePolicyState.Valid, enabled, false));
        Assert.AreEqual(WorkspaceViewState.Configured, ai.State(SourcePolicyState.Valid, Grants("codex", grant), true));
    }

    [TestMethod]
    public void KnownMixedOrUnrecognizedRowsAreNotHiddenByTheQuotaSourceCheck()
    {
        var codex = Text("ai.codex.quota.primary.reset");
        var claude = Text(ClaudeDesktopUsage.SevenDay.Value);
        var unknown = Text("ai.codex.quota.primary.reset.custom");
        var ai = WidgetWorkspaceProjection.Create(new MetricComposition([codex, claude]), WidgetWorkspace.Ai);
        Assert.AreEqual(WorkspaceViewState.Configured, ai.State(SourcePolicyState.Valid, Grants("claude-desktop"), true));
        Assert.AreEqual(WorkspaceViewState.ConfigureMetrics,
            ai.State(SourcePolicyState.Valid, Grants("antigravity-callback"), true));

        ai = WidgetWorkspaceProjection.Create(new MetricComposition([codex, unknown]), WidgetWorkspace.Ai);
        Assert.AreEqual(WorkspaceViewState.Configured, ai.State(SourcePolicyState.Valid, Grants("claude-desktop"), true));
    }

    [TestMethod]
    public void SavingSourcesOpensTheOnlyViewThatGainedOne()
    {
        Assert.AreEqual(WidgetWorkspace.Ai, WidgetWorkspaceProjection.Gained([], ["codex", "claude-callback", "history"]));
        Assert.AreEqual(WidgetWorkspace.Game, WidgetWorkspaceProjection.Gained(["codex"], ["codex", "hardware"]));
        Assert.IsNull(WidgetWorkspaceProjection.Gained([], ["codex", "hardware"]), "both gained one");
        Assert.IsNull(WidgetWorkspaceProjection.Gained(["codex", "hardware"], ["hardware", "history"]), "recording is not a source");
    }

    [TestMethod]
    public void CompactStartupOnlyChoosesAWorkspaceWithBothRowsAndConfirmedSources()
    {
        var layout = new MetricComposition([Text("ai.codex.quota.primary.remaining")]);
        var game = WidgetWorkspaceProjection.Create(layout, WidgetWorkspace.Game);
        var ai = WidgetWorkspaceProjection.Create(layout, WidgetWorkspace.Ai);
        var aiOnly = Grants("codex");
        Assert.AreEqual(WidgetWorkspace.Ai, WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Game,
            game.State(SourcePolicyState.Valid, aiOnly, true), ai.State(SourcePolicyState.Valid, aiOnly, true)));

        var gameOnly = Grants("gaming");
        Assert.IsNull(WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Game,
            game.State(SourcePolicyState.Valid, gameOnly, true), ai.State(SourcePolicyState.Valid, gameOnly, true)));
        Assert.IsNull(WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Game,
            game.State(SourcePolicyState.Valid, aiOnly, false), ai.State(SourcePolicyState.Valid, aiOnly, false)));

        var both = Grants("gaming", "codex");
        game = WidgetWorkspaceProjection.Create(new MetricComposition([Text("game.fps.display")]), WidgetWorkspace.Game);
        Assert.AreEqual(WidgetWorkspace.Ai, WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Ai,
            game.State(SourcePolicyState.Valid, both, true), ai.State(SourcePolicyState.Valid, both, true)));
        Assert.AreEqual(WidgetWorkspace.Game, WidgetWorkspaceProjection.CompactStartup(WidgetWorkspace.Game,
            game.State(SourcePolicyState.Valid, both, true), ai.State(SourcePolicyState.Valid, both, true)));
    }

    [TestMethod]
    public void OnlyTheConfirmedAiWorkspaceOffersExistingQuotaPagesWithoutRequiringMatchingLayoutRows()
    {
        var enabled = Grants("codex", "hardware", "history", "claude-desktop", "opencode-activity",
            "antigravity-callback", "deepseek-balance-import", "antigravity", "mistral-billing");
        Assert.IsTrue(QuotaPreset.Added(enabled, enabled).IsEmpty, "A no-change save is not an inspection.");
        var available = WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Valid, enabled, true);
        CollectionAssert.AreEqual(new[] { "antigravity-callback", "claude-desktop", "codex", "mistral-billing" },
            available.Select(p => p.Grant).ToArray());
        Assert.IsTrue(WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Game, SourcePolicyState.Valid, enabled, true).IsEmpty);
        Assert.IsTrue(WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Invalid, enabled, true).IsEmpty);
        Assert.IsTrue(WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Missing, enabled, true).IsEmpty);
        Assert.IsTrue(WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Valid, enabled, false).IsEmpty);
        var other = Grants("history", "opencode-activity", "claude-usage-report", "antigravity", "unknown", "CODEX");
        Assert.IsTrue(WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, SourcePolicyState.Valid, other, true).IsEmpty);
    }

    [TestMethod]
    public void KnownSourceInventoryKeepsHistoryAndTheRetiredRouteOutOfBothWorkspaces()
    {
        var owned = SourcePermissions.Supported.ToLookup(WidgetWorkspaceProjection.ForSource);
        CollectionAssert.AreEquivalent(new[] {"hardware", "gaming"}, owned[WidgetWorkspace.Game].ToArray());
        CollectionAssert.AreEquivalent(new[]
        {
            "codex", "cursor", "ark-coding-plan", "ark-agent-plan", "zcode", "github-copilot",
            "opencode-go", "kiro", "command-code", "qoder-cn", "mistral-billing", "openrouter-daily", "claude-desktop", "opencode-activity",
            "claude-callback", "antigravity-callback", "antigravity-cli", "claude-statusline",
            "muse-import", "kimi-snapshot", "antigravity-statusline", "claude-usage-report", "deepseek-balance-import"
        }, owned[WidgetWorkspace.Ai].ToArray());
        CollectionAssert.AreEquivalent(new[] {"history", "antigravity"}, owned[null].ToArray());
        Assert.IsNull(WidgetWorkspaceProjection.ForSource("history"), "Recording alone is not a reading source.");
        Assert.IsNull(WidgetWorkspaceProjection.ForSource("antigravity"), "The retired RPC grant no longer exposes readings.");
        Assert.IsNull(WidgetWorkspaceProjection.ForSource("future"));
    }
}
