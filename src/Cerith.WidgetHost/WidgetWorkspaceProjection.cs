#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Cerith.Core;

namespace Cerith.WidgetHost;

internal enum WidgetWorkspace { Game, Ai }

internal enum WorkspaceViewState { ChooseSources, CheckSources, ConfirmSources, ConfigureMetrics, Configured }

internal sealed record WidgetWorkspaceProjection(
    WidgetWorkspace Workspace, ImmutableArray<CompositionRow> Details, ImmutableArray<CompositionRow> Overview)
{
    internal ImmutableArray<CompositionRow> Compact => Overview.Take(2).ToImmutableArray();

    // A view change only partitions the existing composition. It neither requests
    // metrics nor decides whether a provider is authorized to publish them.
    internal static WidgetWorkspaceProjection Create(MetricComposition composition, WidgetWorkspace workspace)
    {
        var details = composition.Rows.Where(row => ForMetric(row.Id) == workspace).ToImmutableArray();
        return new(workspace, details, details.DistinctBy(row => row.Id, StringComparer.Ordinal).ToImmutableArray());
    }

    internal static WidgetWorkspace ForMetric(string id) =>
        id.StartsWith("ai.", StringComparison.Ordinal) ? WidgetWorkspace.Ai : WidgetWorkspace.Game;

    // A user can inspect an enabled meter without adding it to a full or read-only layout.
    // Page selection is not authorization: recheck the saved and running grants on each read.
    internal static ImmutableArray<QuotaPreset> QuotaPages(WidgetWorkspace workspace, SourcePolicyState policy,
        IReadOnlySet<string> enabled, bool confirmed) =>
        workspace == WidgetWorkspace.Ai && policy == SourcePolicyState.Valid && confirmed
            ? QuotaPreset.Added(Array.Empty<string>(), enabled) : [];

    // These are reusable hints for Sources, not a second permission or dispatch list.
    // Unknown, retired and recording-only grants do not make a workspace ready.
    internal static WidgetWorkspace? ForSource(string grant) => grant switch
    {
        "hardware" or "gaming" => WidgetWorkspace.Game,
        "codex" or "cursor" or "ark-coding-plan" or "ark-agent-plan" or "zcode" or "github-copilot" or
        "opencode-go" or "kiro" or "command-code" or "qoder-cn" or "mistral-billing" or OpenRouterDaily.Grant or
        ClaudeDesktopUsage.Grant or "opencode-activity" => WidgetWorkspace.Ai,
        _ when ManualQuota.IsGrant(grant) || ManualQuota.IsCallbackGrant(grant) => WidgetWorkspace.Ai,
        _ => null
    };

    // The view to open after saving Sources: the only one that gained a source. Otherwise stay on the current one.
    internal static WidgetWorkspace? Gained(IEnumerable<string> before, IEnumerable<string> after)
    {
        var views = after.Except(before).Select(ForSource).OfType<WidgetWorkspace>().Distinct().ToArray();
        return views.Length == 1 ? views[0] : null;
    }

    internal WorkspaceViewState State(SourcePolicyState policy, IReadOnlySet<string> enabled, bool runningConfirmsPolicy)
    {
        if (policy == SourcePolicyState.Invalid) return WorkspaceViewState.CheckSources;
        if (policy != SourcePolicyState.Valid || !enabled.Any(id => ForSource(id) == Workspace))
            return WorkspaceViewState.ChooseSources;
        if (!runningConfirmsPolicy) return WorkspaceViewState.ConfirmSources;
        // Configured does not imply Fresh or even available. Keep the readout's own state.
        if (Details.IsEmpty || Workspace == WidgetWorkspace.Ai &&
            !Overview.Any(row => QuotaPreset.MayMatchSource(row.Id, enabled)))
            return WorkspaceViewState.ConfigureMetrics;
        return WorkspaceViewState.Configured;
    }

    internal static WidgetWorkspace? CompactStartup(
        WidgetWorkspace preferred, WorkspaceViewState game, WorkspaceViewState ai) =>
        (game == WorkspaceViewState.Configured, ai == WorkspaceViewState.Configured) switch
        {
            (true, true) => preferred,
            (true, false) => WidgetWorkspace.Game,
            (false, true) => WidgetWorkspace.Ai,
            _ => null
        };
}
