#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.ClaudeUsageReport;

internal static class ClaudeUsageReportProjection
{
    internal const string Source = "Claude.UsageReport.Import.v1";

    private static readonly string[] Meters = ["All", "Opus", "Sonnet", "Fable", "Haiku"];
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = CreateDescriptors();

    private static IReadOnlyList<MetricDescriptor> CreateDescriptors()
    {
        var descriptors = new List<MetricDescriptor>();
        foreach (var meter in Meters)
        {
            string id = $"ai.claude-usage-report.quota.weekly_{meter.ToLowerInvariant()}";
            string title = $"Claude {meter} Weekly";
            descriptors.Add(new(new($"{id}.remaining"), $"{title} Remaining (import)", "quota_remaining", MetricValueKind.Double, unit: "%"));
            descriptors.Add(new(new($"{id}.reset"), $"{title} Reset (import)", "timestamp", MetricValueKind.DateTimeOffset));
        }
        return descriptors.AsReadOnly();
    }

    internal static IReadOnlyList<MetricSnapshot> Project(
        JsonElement payload, DateTimeOffset observedAt, DateTimeOffset now, MetricScope scope)
    {
        if (scope is null || observedAt.Offset != TimeSpan.Zero || observedAt > now ||
            payload.ValueKind != JsonValueKind.Object || payload.GetPropertyCount() != 1 ||
            !payload.TryGetProperty("limits", out var rows))
        {
            throw new JsonException();
        }
        if (rows.ValueKind == JsonValueKind.Null || now - observedAt >= TimeSpan.FromMinutes(15)) return [];
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > Meters.Length) throw new JsonException();

        var samples = new List<MetricSnapshot>(2 * rows.GetArrayLength());
        var seen = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            // Validate uniqueness before dropping expired rows. Never select a winner for the same ID.
            int meter = MeterIndex(row);
            if (!seen.Add(meter) ||
                !row.TryGetProperty("percent", out var percent) || !TryPercentage(percent, out var used) ||
                !row.TryGetProperty("resets_at", out var timestamp) || timestamp.ValueKind != JsonValueKind.String)
            {
                throw new JsonException();
            }

            var reset = ParseReset(timestamp);
            if (reset - observedAt > Week) throw new JsonException();
            if (reset <= now) continue;
            samples.Add(Snapshot(2 * meter, MetricValue.From((double)(100m - used))));
            samples.Add(Snapshot(2 * meter + 1, MetricValue.From(reset)));
        }
        return samples;

        MetricSnapshot Snapshot(int index, MetricValue value) =>
            new(Descriptors[index].Id, value, observedAt, MetricState.Stale, MetricConfidence.Measured, Source)
            {
                Scope = scope,
                WindowDuration = Week
            };
    }

    private static bool TryPercentage(JsonElement percent, out decimal used)
    {
        used = default;
        if (percent.ValueKind != JsonValueKind.Number) return false;

        // Decimal can silently round out-of-range values before comparison. The projected
        // token and exponent bounds keep its exact scale below 28, even in scientific notation.
        const int scale = 12;
        var token = percent.GetRawText().AsSpan();
        if (token.Length > 18) return false;
        int exponent = token.IndexOfAny('e', 'E');
        if (exponent >= 0 &&
            (!int.TryParse(token[(exponent + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int power) ||
             power is < -scale or > scale))
        {
            return false;
        }

        if (!percent.TryGetDecimal(out var original) || original is < 0 or > 100) return false;

        // Decimal equality ignores trailing zeros. Keep the bounded scale for the subtraction:
        // a high-scale zero can otherwise turn the double complement into more than 100.
        var normalized = decimal.Round(original, scale);
        if (normalized != original) return false;
        used = normalized;
        return true;
    }

    private static int MeterIndex(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("kind", out var kind) ||
            kind.ValueKind != JsonValueKind.String) throw new JsonException();
        if (kind.ValueEquals("weekly_all") && row.GetPropertyCount() == 3) return 0;
        if (kind.ValueEquals("weekly_scoped") && row.GetPropertyCount() == 4 &&
            row.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String)
        {
            // Only exact, model-only display labels. No version, surface or alias expansion.
            for (int i = 1; i < Meters.Length; i++)
            {
                if (model.ValueEquals(Meters[i])) return i;
            }
        }
        throw new JsonException();
    }

    private static DateTimeOffset ParseReset(JsonElement timestamp)
    {
        // The projector emits UTC with at most seven fractional digits. Do not truncate finer resets.
        string text = timestamp.GetRawText()[1..^1];
        if (text.Length is not (20 or >= 22 and <= 28) ||
            !DateTimeOffset.TryParseExact(text, text.Length == 20 ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var reset))
        {
            throw new JsonException();
        }
        return reset;
    }
}
