#nullable enable

using System;
using System.Collections.Generic;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal sealed record ActivityHistory(string[] Models, string Selected, string[] Providers, string SelectedProvider,
    string Summary, ActivityHistory.Row[] Rows)
{
    internal sealed record Row(string Heading, string Tokens);
    internal const string AllModels = "All models";
    internal const string AllProviders = "All providers";
    private const int SearchLimit = 128;
    private const int DisplayLimit = 8;

    internal static ActivityHistory Read(string path, DateTimeOffset from, DateTimeOffset to, string? selected,
        string? selectedProvider = null)
    {
        selected ??= AllModels;
        var models = new SortedSet<string>(StringComparer.Ordinal);
        if (selected != AllModels)
        {
            if (OpenCodeActivityFields.PublicModel(selected) == OpenCodeActivityFields.Redacted)
                throw new ArgumentException("Expected a public OpenCode model.", nameof(selected));
            // A shorter interval must not quietly widen the selected model to every observation.
            models.Add(selected);
        }

        selectedProvider ??= AllProviders;
        var providers = new SortedSet<string>(StringComparer.Ordinal);
        if (selectedProvider != AllProviders)
        {
            if (OpenCodeActivityFields.PublicProvider(selectedProvider) == OpenCodeActivityFields.Redacted)
                throw new ArgumentException("Expected a public OpenCode provider.", nameof(selectedProvider));
            providers.Add(selectedProvider);
        }

        using var store = HistoryStore.OpenReader(path);
        var recent = store.ReadRecentOpenCodeEvents(from, to, SearchLimit, out var hasMore);
        var rows = new List<Row>();
        var matches = 0;
        foreach (var item in recent)
        {
            if (item.Model != OpenCodeActivityFields.Redacted) models.Add(item.Model);
            if (item.Provider != OpenCodeActivityFields.Redacted) providers.Add(item.Provider);
            if ((selected != AllModels && item.Model != selected) ||
                (selectedProvider != AllProviders && item.Provider != selectedProvider)) continue;
            if (++matches > DisplayLimit) continue;
            var model = item.Model == OpenCodeActivityFields.Redacted ? "Model hidden" : item.Model;
            var provider = item.Provider == OpenCodeActivityFields.Redacted ? "Provider hidden" : item.Provider;
            rows.Add(new Row(
                $"{item.At.ToLocalTime():d MMM yyyy HH:mm:ss.fff zzz}  ·  {model}  ·  {provider}",
                $"Input {item.InputTokens:N0} · Output {item.OutputTokens:N0} · Reasoning {item.ReasoningTokens:N0} · " +
                $"Cache read {item.CacheReadTokens:N0} · Cache write {item.CacheWriteTokens:N0}"));
        }

        var summary = recent.Count == 0 ? "No saved OpenCode observations. Try a longer range or check Sources."
            : matches == 0 ? "No observations matched the selected filters."
            : matches > DisplayLimit ? $"Showing the latest {DisplayLimit} matches."
            : matches == 1 ? "One saved observation." : $"{matches} saved observations, newest first.";
        if (hasMore) summary += $" Only the latest {SearchLimit} observations in range were checked.";
        return new([AllModels, .. models], selected, [AllProviders, .. providers], selectedProvider, summary, [.. rows]);
    }
}
