#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.ClaudeStatusline;

internal static class ClaudeStatusLineRelay
{
    internal const string Source = "Claude.StatusLine.Callback.v1";

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = Array.AsReadOnly<MetricDescriptor>(
    [
        new(new("ai.claude-callback.quota.five_hour.remaining"), "Claude Plan 5h Remaining", "quota_remaining", MetricValueKind.Double, unit: "%"),
        new(new("ai.claude-callback.quota.five_hour.reset"), "Claude Plan 5h Reset", "timestamp", MetricValueKind.DateTimeOffset),
        new(new("ai.claude-callback.quota.seven_day.remaining"), "Claude Plan 7d Remaining", "quota_remaining", MetricValueKind.Double, unit: "%"),
        new(new("ai.claude-callback.quota.seven_day.reset"), "Claude Plan 7d Reset", "timestamp", MetricValueKind.DateTimeOffset)
    ]);

    // stdin can contain paths, transcript names, prompt IDs and account metadata. Never forward a subtree.
    internal static byte[] Filter(JsonElement raw, DateTimeOffset observedAt)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw new JsonException();
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject("rate_limits");
            if (raw.TryGetProperty("rate_limits", out var limits))
            {
                if (limits.ValueKind != JsonValueKind.Object) throw new JsonException();
                bool malformed = false, emitted = false;
                foreach (var key in new[] { "five_hour", "seven_day" })
                {
                    if (!limits.TryGetProperty(key, out var window)) continue;
                    if (window.ValueKind != JsonValueKind.Object ||
                        !window.TryGetProperty("used_percentage", out var percent) ||
                        !ClaudeProjectionFields.TryPercentage(percent, out var used) ||
                        !window.TryGetProperty("resets_at", out var reset) || reset.ValueKind != JsonValueKind.Number ||
                        !reset.TryGetInt64(out long seconds) || seconds is < 0 or > 253402300799 ||
                        DateTimeOffset.FromUnixTimeSeconds(seconds) - observedAt >
                            (key == "five_hour" ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7)))
                    {
                        malformed = true;
                        continue;
                    }
                    emitted = true;
                    json.WriteStartObject(key);
                    json.WriteNumber("used_percentage", used);
                    json.WriteNumber("resets_at", seconds);
                    json.WriteEndObject();
                }
                // Omission withdraws the bad pair; never relay its data or discard a good sibling.
                // Keep all-malformed input distinct from a genuinely empty status-line redraw.
                if (malformed && !emitted) throw new JsonException();
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset receivedAt,
        DateTimeOffset _, MetricScope scope)
    {
        // The receiver must see even an already-reset window to retire its fingerprint before publication.
        var samples = ClaudeStatuslineProjection.ReadWindows(payload, receivedAt, scope, excludeResetBy: null);
        return samples.Select(row =>
        {
            var id = new MetricId(row.MetricId.Value.Replace("ai.claude-statusline.", "ai.claude-callback.", StringComparison.Ordinal));
            return new MetricSnapshot(id, row.Value, receivedAt, MetricState.Stale, MetricConfidence.Unknown, Source)
                { Scope = scope, WindowDuration = row.WindowDuration };
        }).ToArray();
    }
}
