#nullable enable

namespace Cerith.Core;

/// <summary>Dedicated local cache. No verified account scope: display only, never persisted.</summary>
public static class ClaudeDesktopUsage
{
    public const string Grant = "claude-desktop";
    public const string Source = "Claude.Desktop.PlanHistory.v2";
    public static MetricId FiveHour { get; } = new("ai.claude-desktop.quota.five_hour.remaining");
    public static MetricId SevenDay { get; } = new("ai.claude-desktop.quota.seven_day.remaining");

    public static bool Matches(MetricId id) => id == FiveHour || id == SevenDay;
}
