#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

internal sealed record ActivityHistory(string[] Models, string Selected, string Summary, ActivityHistory.Row[] Rows)
{
    internal sealed record Row(string Heading, string Tokens);
    internal const string AllModels = "All models";
    private const int SearchLimit = 128;
    private const int DisplayLimit = 8;

    internal static ActivityHistory Read(string path, DateTimeOffset from, DateTimeOffset to, string? selected)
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

        using var store = HistoryStore.OpenReader(path);
        var recent = store.ReadRecentOpenCodeEvents(from, to, SearchLimit + 1);
        var rows = new List<Row>();
        var matches = 0;
        foreach (var item in recent.Take(SearchLimit))
        {
            if (item.Model != OpenCodeActivityFields.Redacted) models.Add(item.Model);
            if (selected != AllModels && item.Model != selected) continue;
            if (++matches > DisplayLimit) continue;
            var model = item.Model == OpenCodeActivityFields.Redacted ? "Model hidden" : item.Model;
            var provider = item.Provider == OpenCodeActivityFields.Redacted ? "Provider hidden" : item.Provider;
            rows.Add(new Row(
                $"{item.At.ToLocalTime():d MMM yyyy HH:mm:ss.fff zzz}  ·  {model}  ·  {provider}",
                $"Input {item.InputTokens:N0} · Output {item.OutputTokens:N0} · Reasoning {item.ReasoningTokens:N0} · " +
                $"Cache read {item.CacheReadTokens:N0} · Cache write {item.CacheWriteTokens:N0}"));
        }

        var summary = recent.Count == 0 ? "No saved OpenCode observations. Try a longer range or check Sources."
            : matches == 0 ? "No matches for this model in the observations checked."
            : matches > DisplayLimit ? $"Showing the latest {DisplayLimit} matches."
            : matches == 1 ? "One saved observation." : $"{matches} saved observations, newest first.";
        if (recent.Count > SearchLimit) summary += $" Only the latest {SearchLimit} observations in range were checked.";
        return new([AllModels, .. models], selected, summary, [.. rows]);
    }
}
