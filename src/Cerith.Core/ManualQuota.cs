#nullable enable

using System;

namespace Cerith.Core;

/// <summary>Unverified local sources have distinct namespaces. A callback is never a file grant.</summary>
public static class ManualQuota
{
    // Reserved source keys preserve the v5 contract: older writers accept opaque N-format keys.
    // These name public protocols, not accounts. Producer epochs are never stored as source keys.
    private static readonly (string Grant, string Source, string Key)[] Routes =
    [
        ("antigravity-cli", "Antigravity.CliUsage.Import.v1", "cbfaf194ee594660a9a721005f23257a"),
        ("antigravity-callback", "Antigravity.StatusLine.Callback.v1", "6c7c6d2394de42939605a2e67e2816b9"),
        ("claude-callback", "Claude.StatusLine.Callback.v1", "81f8889534e14aadbd1d57a7b778aced"),
        ("claude-statusline", "Claude.Statusline.Import.v1", "09b9801619a34c3ab0bf91cabe9b9db6"),
        ("muse-import", "Muse.Usage.Import.v1", "4b61b7bda0a34bd1a53fc71c9c4cb447"),
        ("kimi-snapshot", "Kimi.Usage.Import.v1", "4a8637fc11e946a596c4355eccbea582"),
        ("antigravity-statusline", "Antigravity.StatusLine.Import.v1", "8527cdd1085d40259a9d83659c6b4981"),
        ("claude-usage-report", "Claude.UsageReport.Import.v1", "66bc0e8928c84e9282782d70a4a4080e"),
        ("deepseek-balance-import", BalanceSource, "ce847ef7c05c4f34940fc5ff282e733c")
    ];

    public static bool IsCallbackGrant(string grant) => grant is "claude-callback" or "antigravity-callback";

    public static bool IsGrant(string grant) =>
        !IsCallbackGrant(grant) && Array.Exists(Routes, r => r.Grant == grant);

    public static bool IsCallback(MetricId metric, string? source) =>
        source is "Claude.StatusLine.Callback.v1" or "Antigravity.StatusLine.Callback.v1" && Matches(metric, source);

    public static bool Matches(MetricId metric, string? source) =>
        source is not null && StorageKey(metric.Value, source) is not null;

    private const string BalanceSource = "DeepSeek.Balance.Import.v1";

    // Raw currency strings are not valid v5 units. Reserve only the exact metric, source
    // and unit combinations below; neither a suffix nor a caller-supplied label is enough.
    private static readonly (string Name, string Unit, string Key)[] Currencies =
    [
        ("ai.deepseek-balance-import.balance.usd.total", "USD", "9588e1f0cc604950bed230a9f36a3d70"),
        ("ai.deepseek-balance-import.balance.cny.total", "CNY", "58ccfba52b3746509e20e283d21ec848")
    ];

    internal static string? UnitKey(string name, string source, string unit)
    {
        if (source != BalanceSource) return null;
        foreach (var currency in Currencies)
            if (currency.Name == name && currency.Unit == unit) return currency.Key;
        return null;
    }

    internal static string? PublicUnit(string name, string? source, string key)
    {
        if (source != BalanceSource) return null;
        foreach (var currency in Currencies)
            if (currency.Name == name && currency.Key == key) return currency.Unit;
        return null;
    }

    private static bool Accepts(string grant, string name)
    {
        if (grant == "deepseek-balance-import")
            return Array.Exists(Currencies, row => row.Name == name);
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
            "antigravity-statusline" or "antigravity-callback" => slot is "gemini-5h" or "gemini-weekly" or "3p-5h" or "3p-weekly"
                && field is "remaining" or "used" or "remaining_count" or "reset",
            "claude-statusline" or "claude-callback" => slot is "five_hour" or "seven_day" && field is "remaining" or "reset",
            "claude-usage-report" => slot is "weekly_all" or "weekly_opus" or "weekly_sonnet" or "weekly_fable" or "weekly_haiku"
                && field is "remaining" or "reset",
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
