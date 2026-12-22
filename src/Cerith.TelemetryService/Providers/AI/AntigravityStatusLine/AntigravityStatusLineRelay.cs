#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;

internal static class AntigravityStatusLineRelay
{
    internal const string Source = "Antigravity.StatusLine.Callback.v1";
    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } =
        AntigravityStatusLineProjection.CreateDescriptors("antigravity-callback", "local capture");

    // The consent-gated caller bounds stdin and disables duplicate JSON properties.
    // Never relay a subtree: the CLI also sends paths, account and conversation data.
    internal static byte[] Filter(JsonElement raw)
    {
        try
        {
            CheckDistinct(raw);
            AntigravityStatusLineProjection.ValidateClient(raw);
            switch (raw.GetProperty("agent_state").GetString())
            {
                case "initializing" or "authenticating" or "error":
                    return "{}"u8.ToArray();
                case "idle" or "working" or "tool_use" or "reviewing":
                    break;
                default:
                    throw new JsonException();
            }
            if (!raw.TryGetProperty("quota", out var quota)) return "{}"u8.ToArray();

            var buckets = new SortedDictionary<int, JsonProperty>();
            foreach (var property in quota.EnumerateObject())
            {
                int index = AntigravityStatusLineProjection.BucketIndex(property);
                if (index < 0) continue; // An unsupported pool must not hide independent known pools.
                if (!buckets.TryAdd(index, property)) throw new JsonException();
            }

            // Stable ordering, numeric forms and UTC. Never refresh on a changing countdown.
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer);
            writer.WriteStartObject();
            foreach (var property in buckets.Values)
            {
                var bucket = property.Value;
                CheckDistinct(bucket);
                if (bucket.TryGetProperty("window", out _) || bucket.TryGetProperty("id", out _))
                    throw new JsonException();
                var (fraction, count, reset) = AntigravityStatusLineProjection.ReadBucket(bucket);
                if (fraction is null && count is null && reset is null) continue;
                // An untouched pool can report 100% and the Unix epoch, not an elapsed
                // reset. Match the original spelling before UTC conversion or truncation.
                if (fraction == 1m && reset == DateTimeOffset.UnixEpoch &&
                    bucket.GetProperty("reset_time").ValueEquals("1970-01-01T00:00:00Z") &&
                    (!bucket.TryGetProperty("reset_in_seconds", out var seconds) ||
                     (seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt64(out var n) && n == 0)))
                    reset = null;
                writer.WriteStartObject(property.Name);
                if (fraction is decimal part)
                {
                    writer.WritePropertyName("remaining_fraction");
                    writer.WriteRawValue(CanonicalFraction(part));
                }
                if (count is long left) writer.WriteNumber("remaining_amount", left);
                if (reset is DateTimeOffset at) writer.WriteString("reset_time", at.UtcDateTime);
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
            writer.Flush();
            if (buffer.WrittenCount > 2048) throw new JsonException();
            return buffer.WrittenSpan.ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException
            or ArgumentException or KeyNotFoundException or OverflowException)
        {
            throw new JsonException();
        }
    }

    // A compact exponent can contain 28 digits including the scale. General
    // formatting may expand it beyond ReadFraction's 28-character wire limit.
    private static string CanonicalFraction(decimal value)
    {
        var text = value.ToString("0.############################", CultureInfo.InvariantCulture);
        if (text.Length <= 28) return text;
        var digits = text[2..];
        return digits.TrimStart('0') + "e-" + digits.Length.ToString(CultureInfo.InvariantCulture);
    }

    private static void CheckDistinct(JsonElement item)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
            if (!seen.Add(property.Name)) throw new JsonException();
    }

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset receivedAt,
        DateTimeOffset now, MetricScope scope)
    {
        if (receivedAt > now) throw new JsonException();
        return AntigravityStatusLineProjection.ProjectMeters(payload, receivedAt, now, scope, Descriptors, Source);
    }
}
