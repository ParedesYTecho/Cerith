#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using Cerith.Core;
using static Cerith.TelemetryService.Providers.AI.AntigravityCli.AntigravityProjectionFields;

namespace Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;

internal static class AntigravityStatusLineProjection
{
    internal const string Source = "Antigravity.StatusLine.Import.v1";
    // Only the four documented/corroborated statusLine pairs, not all CLI usage IDs.
    private static readonly (string Id, string Label, TimeSpan Duration)[] Buckets =
    [
        ("gemini-5h", "Gemini 5h", TimeSpan.FromHours(5)),
        ("gemini-weekly", "Gemini weekly", TimeSpan.FromDays(7)),
        ("3p-5h", "3P 5h", TimeSpan.FromHours(5)),
        ("3p-weekly", "3P weekly", TimeSpan.FromDays(7))
    ];

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = CreateDescriptors("antigravity-statusline", "import");

    internal static IReadOnlyList<MetricDescriptor> CreateDescriptors(string grant, string channel)
    {
        var metrics = new List<MetricDescriptor>();
        foreach (var (id, label, _) in Buckets)
        {
            var prefix = $"ai.{grant}.quota.{id}.";
            var title = $"Antigravity statusLine {channel} {label}";
            metrics.Add(new(new MetricId(prefix + "remaining"), $"{title} remaining",
                "quota_remaining", MetricValueKind.Double, unit: "%"));
            metrics.Add(new(new MetricId(prefix + "used"), $"{title} used",
                "quota_used_percent", MetricValueKind.Double, unit: "%"));
            metrics.Add(new(new MetricId(prefix + "remaining_count"), $"{title} remaining count",
                "quota_remaining_count", MetricValueKind.Int64));
            metrics.Add(new(new MetricId(prefix + "reset"), $"{title} reset",
                "timestamp", MetricValueKind.DateTimeOffset));
        }
        return metrics.AsReadOnly();
    }

    internal static void ValidateClient(JsonElement payload)
    {
        var version = payload.GetProperty("version").GetString();
        // 1.5.29 fixed the previous account's data surviving a switch or sign-out.
        if (payload.GetProperty("product").GetString() != "antigravity" ||
            version is not { Length: <= 32 } || !Version.TryParse(version, out var cli) ||
            cli.Build < 0 || cli.Revision >= 0 || cli < new Version(1, 5, 29) || cli.ToString() != version)
            throw new JsonException();
    }

    internal static int BucketIndex(JsonProperty property) =>
        Array.FindIndex(Buckets, b => property.NameEquals(b.Id));

    internal static (decimal? Fraction, long? Count, DateTimeOffset? Reset) ReadBucket(JsonElement bucket)
    {
        bool hasReset = bucket.TryGetProperty("reset_time", out var stamp);
        DateTimeOffset? reset = hasReset ? ReadReset(stamp) : null;
        decimal? fraction = bucket.TryGetProperty("remaining_fraction", out var n) ? ReadFraction(n) : null;
        long? count = bucket.TryGetProperty("remaining_amount", out var amount) ? amount.GetInt64() : null;
        if (count < 0 || (count is not null && fraction is not null)) throw new JsonException();
        if (bucket.TryGetProperty("disabled", out var flag) && flag.GetBoolean()) return default;
        return hasReset && reset is null ? default : (fraction, count, reset);
    }

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope)
    {
        try
        {
            Fields(payload, "product", "version", "quota");
            ValidateClient(payload);
            return ProjectMeters(payload.GetProperty("quota"), observedAt, now, scope, Descriptors, Source);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            throw new JsonException();
        }
    }

    internal static IReadOnlyList<MetricSnapshot> ProjectMeters(JsonElement quota, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope, IReadOnlyList<MetricDescriptor> descriptors, string source)
    {
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            var rows = new List<MetricSnapshot>();
            var seen = new HashSet<int>();
            foreach (var property in quota.EnumerateObject())
            {
                var index = BucketIndex(property);
                if (index < 0 || !seen.Add(index)) throw new JsonException();
                var bucket = property.Value;
                if (source == Source)
                    Fields(bucket, "remaining_fraction", "remaining_amount", "reset_time", "disabled");
                else
                    Fields(bucket, "remaining_fraction", "remaining_amount", "reset_time");
                var (fraction, count, reset) = ReadBucket(bucket);
                if (reset <= now) continue;

                if (fraction is decimal part)
                {
                    Add(0, QuotaPercent.FromDecimal(part * 100m));
                    Add(1, QuotaPercent.FromDecimal((1m - part) * 100m));
                }
                if (count is long left) Add(2, MetricValue.From(left));
                if (reset is DateTimeOffset at) Add(3, MetricValue.From(at));

                void Add(int offset, MetricValue? value) => rows.Add(new MetricSnapshot(
                    descriptors[4 * index + offset].Id, value, observedAt,
                    value is null ? MetricState.Unavailable : MetricState.Stale, MetricConfidence.Unknown,
                    source, value is null ? QuotaPercent.PrecisionUnavailable : null) { Scope = scope, WindowDuration = Buckets[index].Duration });
            }
            return rows;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new JsonException();
        }
    }
}
