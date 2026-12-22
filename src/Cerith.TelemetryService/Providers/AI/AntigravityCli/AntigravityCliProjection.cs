#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using Cerith.Core;
using static Cerith.TelemetryService.Providers.AI.AntigravityCli.AntigravityProjectionFields;

namespace Cerith.TelemetryService.Providers.AI.AntigravityCli;

internal static class AntigravityCliProjection
{
    internal const string Source = "Antigravity.CliUsage.Import.v1";
    private static readonly (string Id, string Group, string Window)[] Buckets =
    [
        ("gemini-5h", "Gemini", "5h"),
        ("gemini-weekly", "Gemini", "weekly"),
        ("3p-5h", "3P", "5h"),
        ("3p-weekly", "3P", "weekly"),
        ("gemini-argon-wtu-weekly", "Argon", "weekly")
    ];

    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } = CreateDescriptors();

    private static IReadOnlyList<MetricDescriptor> CreateDescriptors()
    {
        var descriptors = new List<MetricDescriptor>();
        foreach (var (id, group, window) in Buckets)
        {
            var prefix = $"ai.antigravity-cli.quota.{id}.";
            var title = $"Antigravity CLI import · {group} {window}";
            descriptors.Add(new(new MetricId(prefix + "remaining"), $"{title} remaining",
                "quota_remaining", MetricValueKind.Double, unit: "%"));
            descriptors.Add(new(new MetricId(prefix + "used"), $"{title} used",
                "quota_used_percent", MetricValueKind.Double, unit: "%"));
            descriptors.Add(new(new MetricId(prefix + "reset"), $"{title} reset",
                "timestamp", MetricValueKind.DateTimeOffset));
        }
        return descriptors.AsReadOnly();
    }

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            Fields(payload, "version", "status", "command");
            var version = Text(payload, "version");
            if (!Version.TryParse(version, out var cli) || cli.Build < 0 || cli.Revision >= 0 ||
                cli < new Version(1, 5, 22) || cli.ToString() != version || Text(payload, "status") != "SUCCESS")
                throw new JsonException();
            var command = payload.GetProperty("command");
            Fields(command, "name", "data");
            if (Text(command, "name") != "usage") throw new JsonException();
            var data = command.GetProperty("data");
            Fields(data, "groups");
            var seen = new HashSet<int>();
            var points = new List<MetricSnapshot>();
            foreach (var group in Entries(data, "groups"))
            {
                Fields(group, "buckets");
                foreach (var bucket in Entries(group, "buckets"))
                {
                    Fields(bucket, "id", "window", "remaining_fraction", "reset_time", "disabled");
                    var id = Text(bucket, "id");
                    var index = Array.FindIndex(Buckets, b => b.Id == id);
                    if (index < 0 || !seen.Add(index) || Text(bucket, "window") != Buckets[index].Window)
                        throw new JsonException();
                    var disabled = bucket.TryGetProperty("disabled", out var flag) && flag.GetBoolean();
                    bool hasReset = bucket.TryGetProperty("reset_time", out var stamp);
                    DateTimeOffset? reset = hasReset ? ReadReset(stamp) : null;
                    decimal? left = bucket.TryGetProperty("remaining_fraction", out var fraction)
                        ? ReadFraction(fraction) : null;
                    if (disabled || (hasReset && reset is null) || reset <= now) continue;

                    var duration = Buckets[index].Window == "5h" ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);
                    if (left is decimal value)
                    {
                        Add(0, QuotaPercent.FromDecimal(value * 100m));
                        Add(1, QuotaPercent.FromDecimal((1m - value) * 100m));
                    }
                    if (reset is DateTimeOffset instant) Add(2, MetricValue.From(instant));

                    void Add(int offset, MetricValue? value) => points.Add(new MetricSnapshot(
                        Descriptors[3 * index + offset].Id, value, observedAt,
                        value is null ? MetricState.Unavailable : MetricState.Stale,
                        value is null ? MetricConfidence.Unknown : MetricConfidence.Measured,
                        Source, value is null ? QuotaPercent.PrecisionUnavailable : null) { Scope = scope, WindowDuration = duration });
                }
            }
            return points;
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new JsonException();
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() is { Length: > 0 and <= 48 } text ? text : throw new JsonException();

    private static JsonElement.ArrayEnumerator Entries(JsonElement parent, string name)
    {
        var array = parent.GetProperty(name);
        if (array.GetArrayLength() > Buckets.Length) throw new JsonException();
        return array.EnumerateArray();
    }
}
