#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.ClaudeStatusline;

internal static class ClaudeStatuslineProjection
{
    internal const string Source = "Claude.Statusline.Import.v1";

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = Array.AsReadOnly<MetricDescriptor>(
    [
        new(new("ai.claude-statusline.quota.five_hour.remaining"), "Claude 5h Remaining (import)", "quota_remaining", MetricValueKind.Double, unit: "%"),
        new(new("ai.claude-statusline.quota.five_hour.reset"), "Claude 5h Reset (import)", "timestamp", MetricValueKind.DateTimeOffset),
        new(new("ai.claude-statusline.quota.seven_day.remaining"), "Claude 7d Remaining (import)", "quota_remaining", MetricValueKind.Double, unit: "%"),
        new(new("ai.claude-statusline.quota.seven_day.reset"), "Claude 7d Reset (import)", "timestamp", MetricValueKind.DateTimeOffset)
    ]);

    internal static IReadOnlyList<MetricSnapshot> Project(
        JsonElement payload, DateTimeOffset observedAt, DateTimeOffset now, MetricScope scope) =>
        ReadWindows(payload, observedAt, scope, excludeResetBy: now);

    internal static IReadOnlyList<MetricSnapshot> ReadWindows(
        JsonElement payload, DateTimeOffset observedAt, MetricScope scope, DateTimeOffset? excludeResetBy)
    {
        if (payload.ValueKind != JsonValueKind.Object || payload.GetPropertyCount() != 1 ||
            !payload.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException();
        }

        // Match the exact projected shape, including when a caller permits duplicate JSON properties.
        var hasFiveHour = limits.TryGetProperty("five_hour", out var fiveHour);
        var hasSevenDay = limits.TryGetProperty("seven_day", out var sevenDay);
        if (limits.GetPropertyCount() != (hasFiveHour ? 1 : 0) + (hasSevenDay ? 1 : 0))
        {
            throw new JsonException();
        }

        var samples = new List<MetricSnapshot>(4);
        if (hasFiveHour) AddWindow(fiveHour, 0, TimeSpan.FromHours(5));
        if (hasSevenDay) AddWindow(sevenDay, 2, TimeSpan.FromDays(7));
        return samples;

        void AddWindow(JsonElement window, int index, TimeSpan duration)
        {
            if (window.ValueKind != JsonValueKind.Object || window.GetPropertyCount() != 2 ||
                !window.TryGetProperty("used_percentage", out var percent) ||
                !ClaudeProjectionFields.TryPercentage(percent, out var used) ||
                !window.TryGetProperty("resets_at", out var timestamp) || timestamp.ValueKind != JsonValueKind.Number ||
                !timestamp.TryGetInt64(out long seconds) || seconds is < 0 or > 253402300799)
            {
                throw new JsonException();
            }

            var reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            if (reset - observedAt > duration) throw new JsonException();
            if (reset <= excludeResetBy) return;

            // A status line redraw can repeat a cached value. An import never proves a live reading.
            samples.Add(Snapshot(Descriptors[index], MetricValue.From((double)(100m - used))));
            samples.Add(Snapshot(Descriptors[index + 1], MetricValue.From(reset)));

            MetricSnapshot Snapshot(MetricDescriptor descriptor, MetricValue value) =>
                new(descriptor.Id, value, observedAt, MetricState.Stale, MetricConfidence.Measured, Source)
                {
                    Scope = scope,
                    WindowDuration = duration
                };
        }
    }
}
