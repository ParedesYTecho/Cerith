#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.Kimi;

// A reduced managed quota result, not a credentialed KAP read or evidence of account ownership.
internal static class KimiUsageProjection
{
    internal const string Source = "Kimi.Usage.Import.v1";

    private sealed class Meter(string slot, string label, TimeSpan? duration = null)
    {
        public TimeSpan? Duration { get; } = duration;
        public MetricDescriptor Used { get; } = new(new($"ai.kimi-snapshot.quota.{slot}.used_percent"),
            $"Kimi import: {label} used", "quota_used", MetricValueKind.Decimal, unit: "%");
        public MetricDescriptor Reset { get; } = new(new($"ai.kimi-snapshot.quota.{slot}.reset"),
            $"Kimi import: {label} reset", "timestamp", MetricValueKind.DateTimeOffset);
    }

    private static readonly Meter Short = new("5h", "5-hour", TimeSpan.FromHours(5));
    private static readonly Meter Week = new("7d", "weekly", TimeSpan.FromDays(7));
    private static readonly Meter Month = new("month_total", "shared monthly");
    private static readonly Meter Code = new("month_code_component", "Code share of month");

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = Array.AsReadOnly<MetricDescriptor>(
        [Short.Used, Short.Reset, Week.Used, Week.Reset, Month.Used, Month.Reset, Code.Used, Code.Reset]);

    private readonly record struct Reading(decimal Percent, DateTimeOffset? Reset);

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (observedAt > now) throw new JsonException();
        try
        {
            if (payload.ValueKind != JsonValueKind.Object || payload.GetPropertyCount() != 2 ||
                !payload.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String ||
                !kind.ValueEquals("ok") || !payload.TryGetProperty("quota", out var quota) ||
                quota.ValueKind != JsonValueKind.Object ||
                !quota.TryGetProperty("usages", out var usages) || usages.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            var hasWallet = quota.TryGetProperty("extraUsage", out var wallet);
            if ((hasWallet && wallet.ValueKind != JsonValueKind.Null) || quota.GetPropertyCount() != (hasWallet ? 2 : 1))
                throw new JsonException();

            // Count each known key once. Unknown or repeated keys must never select a meter by order.
            var known = 0;
            Reading? Read(string key)
            {
                if (!usages.TryGetProperty(key, out var item)) return null;
                known++;
                var reading = Parse(item);
                return reading.Reset <= now ? null : reading;
            }

            var shortLimit = Read("limit5h");
            var weekly = Read("limit7d");
            var total = Read("monthTotal");
            var code = Read("monthCode");
            if (known != usages.GetPropertyCount()) throw new JsonException();

            var points = new List<MetricSnapshot>(Descriptors.Count);
            void Add(Meter meter, Reading? candidate)
            {
                if (candidate is not { } reading) return;
                MetricSnapshot Point(MetricDescriptor descriptor, MetricValue value) =>
                    new(descriptor.Id, value, observedAt, MetricState.Stale, MetricConfidence.Measured, Source)
                    { Scope = scope, WindowDuration = meter.Duration };
                points.Add(Point(meter.Used, MetricValue.From(reading.Percent)));
                if (reading.Reset is { } reset) points.Add(Point(meter.Reset, MetricValue.From(reset)));
            }

            Add(Short, shortLimit);
            Add(Week, weekly);
            Add(Month, total);
            // Kimi presents Code as a breakdown of the current total, never an extra allowance.
            if (total is { } parent && code is { } part)
            {
                if (part.Percent > parent.Percent ||
                    (part.Reset.HasValue && parent.Reset.HasValue && part.Reset != parent.Reset))
                    throw new JsonException();
                Add(Code, part);
            }
            return points;
        }
        catch (InvalidOperationException)
        {
            // Escaped invalid Unicode may fail only on materialization. Do not retain source text.
            throw new JsonException();
        }
    }

    private static Reading Parse(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("usedRatio", out var ratio) ||
            ratio.ValueKind != JsonValueKind.Number) throw new JsonException();
        // Plain JSON decimal, at most 18 fractional places. Never let a tiny exponent round to zero.
        var number = ratio.GetRawText();
        if (number.Length > 20 || number.AsSpan().ContainsAny('-', 'e', 'E') ||
            !ratio.TryGetDecimal(out var fraction) || fraction is < 0 or > 1)
            throw new JsonException();

        var hasReset = entry.TryGetProperty("resetAt", out var stamp);
        if (entry.GetPropertyCount() != (hasReset ? 2 : 1)) throw new JsonException();
        return new Reading(fraction * 100, hasReset ? ParseReset(stamp) : null);
    }

    private static DateTimeOffset ParseReset(JsonElement stamp)
    {
        if (stamp.ValueKind != JsonValueKind.String || stamp.GetString() is not { Length: >= 20 and <= 32 } text ||
            text[16] != ':' || text.EndsWith("-00:00", StringComparison.Ordinal))
            throw new JsonException();

        var zoneLength = text.EndsWith('Z') ? 1 : text[^6] is '+' or '-' ? 6 : 0;
        if (zoneLength == 0 || text.Length - zoneLength > 26 || !stamp.TryGetDateTimeOffset(out var reset))
            throw new JsonException();
        return reset;
    }
}
