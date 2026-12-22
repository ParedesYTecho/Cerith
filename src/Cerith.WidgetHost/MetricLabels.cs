#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.WidgetHost;

/// <summary>Short on-screen names. The descriptor name stays the accessible and exported name.</summary>
internal static class MetricLabels
{
    private static readonly Dictionary<string, string> Fixed = new(StringComparer.Ordinal)
    {
        ["cpu.total.usage"] = "CPU",
        ["cpu.clock.limit.windows.min"] = "CPU frequency limit",
        ["ram.usage"] = "RAM",
        ["ram.used.bytes"] = "RAM used",
        ["ram.available.bytes"] = "RAM free",
        ["ram.total.bytes"] = "RAM total",
        ["system.battery.charge"] = "Battery",
        ["system.uptime.seconds"] = "Uptime",
        ["game.fps.display.interval"] = "FPS",
        ["game.frametime.display.interval"] = "Frame time",
        ["game.frametime.display.interval.max"] = "Longest frame",
        ["game.fps.display.p01"] = "1% low FPS",
        ["game.fps.display"] = "FPS (legacy)",
        ["game.frametime.display"] = "Frame time (legacy)",
        ["game.session.application"] = "Game",
    };

    // Longest prefix first, so "opencode-go" wins over "opencode".
    private static readonly (string Prefix, string Name)[] Providers =
    [
        ("ai.antigravity-callback.", "Antigravity"), ("ai.antigravity-cli.", "Antigravity"), ("ai.antigravity.", "Antigravity"),
        ("ai.ark-coding-plan.", "Ark"), ("ai.ark.", "Ark"),
        ("ai.claude-callback.", "Claude Code"), ("ai.claude-statusline.", "Claude Code"),
        ("ai.claude-desktop.", "Claude Desktop"), ("ai.claude-usage-report.", "Claude"),
        ("ai.codex.", "Codex"), ("ai.commandcode.", "Command Code"), ("ai.cursor.", "Cursor"),
        ("ai.deepseek-balance-import.", "DeepSeek"), ("ai.github_copilot.", "Copilot"),
        ("ai.kimi-snapshot.", "Kimi"), ("ai.kiro.", "Kiro"), ("ai.mistral.", "Mistral"),
        ("ai.muse-import.", "Muse"), ("ai.opencode-go.", "OpenCode Go"), ("ai.opencode.", "OpenCode"),
        ("ai.openrouter.", "OpenRouter"), ("ai.qoder-cn.", "Qoder"), ("ai.zcode.", "ZCode"),
    ];

    internal static string For(MetricId id, string? displayName, TimeSpan? window)
    {
        if (Fixed.TryGetValue(id.Value, out var name)) return name;
        var fallback = displayName ?? id.Value;
        var provider = Provider(id.Value);
        // Only a reported window names the period; without one keep the source's own name.
        if (provider is null || window is not { Ticks: > 0 } period) return fallback;
        var kind = id.Value[(id.Value.LastIndexOf('.') + 1)..] switch
        {
            "remaining" or "remaining_percent" or "percent_remaining" or "remaining_count" => "left",
            "used" or "used_percent" => "used",
            "reset" or "reset_at" => "reset",
            _ => null
        };
        return kind is null ? fallback : $"{provider} · {Period(period)} {kind}";
    }

    /// <summary>History picker names. Each must stay unique: the picker selects a series by its name.</summary>
    internal static string[] ForSeries(IReadOnlyList<HistoryMetric> catalog)
    {
        var names = catalog.Select(m =>
        {
            var name = For(m.MetricId, null, m.WindowDuration);
            if (m.Unit is { Length: > 0 } unit && !m.IsLegacy) name += $" ({unit})";
            return m.IsLegacy ? name + " · older record" : name;
        }).ToArray();
        // Add the source, then the local series number, only where names would otherwise repeat.
        Disambiguate(names, i => catalog[i].Source is { Length: > 0 } source ? $" · {source}" : "");
        Disambiguate(names, i => $" · #{catalog[i].SeriesId}");
        return names;
    }

    private static void Disambiguate(string[] names, Func<int, string> suffix)
    {
        var repeated = names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < names.Length; i++)
            if (repeated.Contains(names[i])) names[i] += suffix(i);
    }

    private static string? Provider(string id)
    {
        foreach (var (prefix, name) in Providers)
            if (id.StartsWith(prefix, StringComparison.Ordinal)) return name;
        return null;
    }

    private static string Period(TimeSpan window) => window switch
    {
        { TotalDays: 7 } => "weekly",
        { TotalDays: 1 } => "daily",
        { TotalDays: 30 or 31 } => "monthly",
        { Ticks: var t } when t % TimeSpan.TicksPerDay == 0 => $"{window.Days}\u00a0d",
        { Ticks: var t } when t % TimeSpan.TicksPerHour == 0 => $"{(int)window.TotalHours}\u00a0h",
        _ => $"{(int)window.TotalMinutes}\u00a0min",
    };
}
