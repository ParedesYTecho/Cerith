#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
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
        if (Fixed.TryGetValue(id.Value, out var name) || (name = Device(id.Value, displayName)) is not null) return name;
        var kind = Balance(id) ?? (id.Value.EndsWith(".reset", StringComparison.Ordinal) ||
            id.Value.EndsWith(".reset_at", StringComparison.Ordinal) ? "reset" : null);
        if (Provider(id.Value) is not { } provider || kind is null) return displayName ?? id.Value;
        // Only a reported window names the period; without one keep the source's own name.
        if (window is { Ticks: > 0 } period) return $"{provider} · {Period(period)} {kind}";
        // Before the source answers there is no name either; the id still tells which allowance it is.
        return displayName ?? (Meter(id, "", null) is { Length: > 0 } meter ? $"{provider} · {meter} {kind}" : id.Value);
    }

    // What a sensor of a numbered device measures. The first graphics card needs no number.
    private static readonly Dictionary<string, (string Alone, string InCard)> Sensors = new(StringComparer.Ordinal)
    {
        ["gpu.usage"] = ("", "Usage"), ["gpu.temperature.core"] = ("temperature", "Temperature"), ["gpu.clock.core"] = ("clock", "Clock"),
        ["gpu.vram.used.bytes"] = ("memory used", "Memory"), ["gpu.vram.total.bytes"] = ("memory total", "Memory total"),
        ["gpu.fan.rpm"] = ("fan", "Fan"), ["storage.usage"] = ("used", "Used"), ["storage.total.bytes"] = ("size", "Size"),
        ["storage.free.bytes"] = ("free", "Free"), ["network.usage"] = ("usage", "Usage"),
        ["network.download.bytes_per_second"] = ("download", "Download"), ["network.upload.bytes_per_second"] = ("upload", "Upload"),
    };

    private static string? Device(string id, string? displayName)
    {
        var parts = id.Split('.', 3);
        if (parts.Length < 3 || !Sensors.TryGetValue(parts[0] + "." + parts[2], out var sensor)) return null;
        // The source names a network adapter as Windows does; the other devices only have their number.
        if (parts[0] == "network" && displayName is not null) return displayName;
        var device = parts[0] switch { "gpu" => "GPU", "storage" => "Storage", _ => "Network" };
        if (parts is not ["gpu", "0", _]) device += " " + parts[1];
        return sensor.Alone.Length == 0 ? device : device + " " + sensor.Alone;
    }

    /// <summary>The name of a reading inside its card, which already says which device it belongs to.</summary>
    internal static string PcMeter(string id, string displayName) => id switch
    {
        // The unit beside the number already says FPS.
        "game.fps.display.interval" => "Frame rate",
        "game.fps.display.p01" => "1% low",
        "game.frametime.display.interval.max" => "Slowest",
        _ when id.Split('.', 3) is { Length: 3 } parts && Sensors.TryGetValue(parts[0] + "." + parts[2], out var sensor) => sensor.InCard,
        _ => Fixed.GetValueOrDefault(id) ?? displayName
    };

    /// <summary>Whether the source counts what is left or what is used. The two are never converted.</summary>
    internal static string? Balance(MetricId id) => id.Value[(id.Value.LastIndexOf('.') + 1)..] switch
    {
        "remaining" or "remaining_percent" or "percent_remaining" or "remaining_count" => "left",
        "used" or "used_percent" => "used",
        _ => null
    };

    // Names of the allowance inside a provider's card, by the id segment that identifies it.
    private static readonly Dictionary<string, string> Meters = new(StringComparer.Ordinal)
    {
        ["5h"] = "5\u00a0h", ["five_hour"] = "5\u00a0h", ["rolling"] = "5\u00a0h", ["session"] = "Session",
        ["daily"] = "Daily", ["weekly"] = "Weekly", ["seven_day"] = "Weekly", ["monthly"] = "Monthly",
        ["gemini-5h"] = "Gemini 5\u00a0h", ["gemini-weekly"] = "Gemini week",
        ["3p-5h"] = "Others 5\u00a0h", ["3p-weekly"] = "Others week",
        ["total"] = "Plan total", ["auto"] = "Plan Auto", ["period"] = "Grok Bot",
        ["chat"] = "Chat", ["completions"] = "Completions", ["premium_interactions"] = "Premium requests",
        ["included"] = "Included credits", ["vibe"] = "Vibe Code", ["tools"] = "Tools", ["requests"] = "Requests today (UTC)",
    };

    internal static string Meter(MetricId id, string displayName, TimeSpan? window)
    {
        var parts = id.Value.Split('.');
        var segment = parts.Length > 1 ? parts[^2] : "";
        if (Meters.TryGetValue(segment, out var name)) return name;
        if (segment == "api") return id.Value.StartsWith("ai.cursor.", StringComparison.Ordinal) ? "Plan API" : "API";
        // Codex numbers its windows; only the reported duration says which one this is.
        if (segment is "primary" or "secondary")
            return window is { Ticks: > 0 } period ? char.ToUpperInvariant(Period(period)[0]) + Period(period)[1..]
                : segment == "primary" ? "Primary" : "Secondary";
        return displayName;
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

    // The PC, the game and AI. The network goes last because Windows lists many adapters that carry nothing.
    private static readonly string[] Areas = ["cpu", "ram", "system", "gpu", "storage", "game", "ai", "network"];

    internal static bool NeedsConfirmation(string id, IEnumerable<MetricDescriptor> reported, ISet<string> used) =>
        !string.IsNullOrWhiteSpace(id) && !used.Contains(id) && !reported.Any(metric => metric.Id.Value == id);

    /// <summary>What Configure metrics offers: every metric the service reports and those the layout already has.</summary>
    internal static (string Id, string Name)[] ForPicker(IEnumerable<MetricDescriptor> reported, IEnumerable<string> layout)
    {
        // Diagnostics and retired frame metrics stay available by their exact id.
        var metrics = reported.Where(m => m.Id.Value is not ("game.fps.display" or "game.frametime.display") &&
            !m.Id.Value.StartsWith("cerith.", StringComparison.Ordinal))
            .DistinctBy(m => m.Id).ToDictionary(m => m.Id.Value, m => (string?)m.DisplayName, StringComparer.Ordinal);
        foreach (var id in layout) metrics.TryAdd(id, null);
        var ids = metrics.Keys.ToArray();
        // The widget's own name comes first, so only an adapter is renamed when the service answers.
        var names = ids.Select(id => For(new(id), id.StartsWith("network.", StringComparison.Ordinal) ? metrics[id] : null, null)
            is var name && name != id ? name : metrics[id] ?? id).ToArray();
        Disambiguate(names, i => $" · {ids[i]}");
        var numeric = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
        return ids.Zip(names).OrderBy(m => Array.IndexOf(Areas, m.First.Split('.')[0]) is >= 0 and var area ? area : Areas.Length)
            .ThenBy(m => m.Second, numeric).ToArray();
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
