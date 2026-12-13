#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.Muse;

internal static class MuseUsageProjection
{
    internal const string Source = "Muse.Usage.Import.v1";
    private const string Prefix = "ai.muse-import.quota.";
    private static readonly MetricDescriptor WindowUsed = Used("window");
    private static readonly MetricDescriptor WindowReset = Reset("window");
    private static readonly MetricDescriptor WeeklyUsed = Used("weekly");
    private static readonly MetricDescriptor WeeklyReset = Reset("weekly");

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } =
        [WindowUsed, WindowReset, WeeklyUsed, WeeklyReset];

    private static MetricDescriptor Used(string slot) => new(new MetricId($"{Prefix}{slot}.used_percent"),
        $"Muse import {slot} used", "quota_used_percent", MetricValueKind.Decimal, unit: "%");

    private static MetricDescriptor Reset(string slot) => new(new MetricId($"{Prefix}{slot}.reset"),
        $"Muse import {slot} reset", "timestamp", MetricValueKind.DateTimeOffset);

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (payload.ValueKind == JsonValueKind.Object && !payload.EnumerateObject().Any()) return [];
        var result = new List<MetricSnapshot>(4);
        try
        {
            Exact(payload, "usage");
            var usage = payload.GetProperty("usage");
            Exact(usage, "tier", "observedAtMs", "window", "weekly");
            // MSP timestamps the observation at the host. A later export cannot refresh it.
            if (usage.GetProperty("tier").GetString() != "redacted" ||
                Instant(usage, "observedAtMs") != observedAt || observedAt > now)
                throw new FormatException();

            var window = usage.GetProperty("window");
            Exact(window, "usedPercent", "resetsAtMs", "windowDurationMins");
            var minutes = Number(window, "windowDurationMins");
            if (minutes == 0 || minutes > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMinute)
                throw new FormatException();
            Add(window, WindowUsed, WindowReset, TimeSpan.FromTicks(minutes * TimeSpan.TicksPerMinute));

            var weekly = usage.GetProperty("weekly");
            Exact(weekly, "usedPercent", "resetsAtMs");
            Add(weekly, WeeklyUsed, WeeklyReset, null);
            return result;
        }
        catch (InvalidOperationException) { throw new FormatException(); }

        void Add(JsonElement row, MetricDescriptor used, MetricDescriptor reset, TimeSpan? duration)
        {
            var percent = Number(row, "usedPercent");
            var resetsAt = Instant(row, "resetsAtMs");
            if (resetsAt <= now) return;

            // Both MSP counters permit overages. Do not clamp or derive a negative allowance.
            result.Add(Snapshot(used, MetricValue.From((decimal)percent)));
            result.Add(Snapshot(reset, MetricValue.From(resetsAt)));

            MetricSnapshot Snapshot(MetricDescriptor descriptor, MetricValue value) =>
                new(descriptor.Id, value, observedAt, MetricState.Stale, MetricConfidence.Measured, Source)
                { Scope = scope, WindowDuration = duration };
        }
    }

    private static void Exact(JsonElement obj, params string[] fields)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new FormatException();
        var missing = new HashSet<string>(fields, StringComparer.Ordinal);
        foreach (var property in obj.EnumerateObject())
            if (!missing.Remove(property.Name)) throw new FormatException();
        if (missing.Count != 0) throw new FormatException();
    }

    private static long Number(JsonElement obj, string name) =>
        obj.GetProperty(name).TryGetInt64(out var n) && n >= 0 ? n : throw new FormatException();

    private static DateTimeOffset Instant(JsonElement obj, string name)
    {
        var milliseconds = Number(obj, name);
        if (milliseconds is < 946684800000 or > 253402300799999) throw new FormatException();
        return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
    }
}
