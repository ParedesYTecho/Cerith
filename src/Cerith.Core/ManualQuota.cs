#nullable enable

using System;

namespace Cerith.Core;

/// <summary>Local imports have a distinct namespace; an existing account grant never includes one.</summary>
public static class ManualQuota
{
    // Reserved source keys preserve the v5 contract: older writers accept opaque N-format keys.
    // These name public protocols, not accounts. Producer epochs are never stored as source keys.
    private static readonly (string Grant, string Source, string Key)[] Routes =
    [
        ("antigravity-cli", "Antigravity.CliUsage.Import.v1", "cbfaf194ee594660a9a721005f23257a"),
        ("claude-statusline", "Claude.Statusline.Import.v1", "09b9801619a34c3ab0bf91cabe9b9db6"),
        ("muse-import", "Muse.Usage.Import.v1", "4b61b7bda0a34bd1a53fc71c9c4cb447"),
        ("kimi-snapshot", "Kimi.Usage.Import.v1", "4a8637fc11e946a596c4355eccbea582")
    ];

    public static bool IsGrant(string grant) => Array.Exists(Routes, r => r.Grant == grant);

    public static bool Matches(MetricId metric, string? source) =>
        source is not null && StorageKey(metric.Value, source) is not null;

    private static bool Accepts(string grant, string name)
    {
        var prefix = $"ai.{grant}.quota.";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = name[prefix.Length..];
        var separator = suffix.IndexOf('.');
        if (separator <= 0) return false;
        var slot = suffix[..separator];
        var field = suffix[(separator + 1)..];
        return grant switch
        {
            "antigravity-cli" => slot is "gemini-5h" or "gemini-weekly" or "3p-5h" or "3p-weekly" or "gemini-argon-wtu-weekly"
                && field is "remaining" or "used" or "reset",
            "claude-statusline" => slot is "five_hour" or "seven_day" && field is "remaining" or "reset",
            "muse-import" => slot is "window" or "weekly" && field is "used_percent" or "reset",
            "kimi-snapshot" => slot is "5h" or "7d" or "month_total" or "month_code_component" && field is "used_percent" or "reset",
            _ => false
        };
    }

    internal static string? StorageKey(string name, string source)
    {
        foreach (var route in Routes)
            if (source == route.Source && Accepts(route.Grant, name))
                return route.Key;
        return null;
    }

    internal static string? PublicName(string name, string key)
    {
        foreach (var route in Routes)
            if (key == route.Key && Accepts(route.Grant, name))
                return route.Source;
        return null;
    }
}
