#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.DeepSeek;

// User-supplied API money, not a model quota, an account grant or proof of service availability.
internal static class DeepSeekBalanceProjection
{
    internal const string Source = "DeepSeek.Balance.Import.v1";
    private static readonly MetricDescriptor Usd = Balance("USD");
    private static readonly MetricDescriptor Cny = Balance("CNY");
    internal static IReadOnlyList<MetricDescriptor> Descriptors { get; } =
        Array.AsReadOnly<MetricDescriptor>([Usd, Cny]);

    private static MetricDescriptor Balance(string currency) =>
        new(new($"ai.deepseek-balance-import.balance.{currency.ToLowerInvariant()}.total"),
            $"DeepSeek import: {currency} API balance", "balance", MetricValueKind.Decimal, unit: currency);

    internal static IReadOnlyList<MetricSnapshot> Project(JsonElement payload, DateTimeOffset observedAt,
        DateTimeOffset now, MetricScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (observedAt.Offset != TimeSpan.Zero || observedAt > now ||
            payload.ValueKind != JsonValueKind.Object || payload.GetPropertyCount() != 1 ||
            !payload.TryGetProperty("balance_infos", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            rows.GetArrayLength() is < 1 or > 2)
            throw new JsonException();

        try
        {
            var points = new List<MetricSnapshot>(rows.GetArrayLength());
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object || row.GetPropertyCount() != 2 ||
                    !row.TryGetProperty("currency", out var currency) || currency.ValueKind != JsonValueKind.String ||
                    !row.TryGetProperty("total_balance", out var total) || total.ValueKind != JsonValueKind.String)
                    throw new JsonException();

                var descriptor = currency.GetString() switch
                {
                    "USD" => Usd,
                    "CNY" => Cny,
                    _ => throw new JsonException()
                };
                if (points.Count != 0 && points[0].MetricId == descriptor.Id) throw new JsonException();
                points.Add(new MetricSnapshot(descriptor.Id, MetricValue.From(Amount(total.GetString()!)),
                    observedAt, MetricState.Stale, MetricConfidence.Unknown, Source) { Scope = scope });
            }
            return points;
        }
        catch (InvalidOperationException)
        {
            // Escaped malformed Unicode can fail on first access. Never retain the payload in diagnostics.
            throw new JsonException();
        }
    }

    private static decimal Amount(string text)
    {
        // Match the offline string grammar and reject any input that might be rounded by Decimal.
        var digits = text.AsSpan();
        if (digits.StartsWith('-')) digits = digits[1..];
        var dot = digits.IndexOf('.');
        var whole = dot < 0 ? digits : digits[..dot];
        var fraction = dot < 0 ? default : digits[(dot + 1)..];
        if (whole.Length is < 1 or > 24 || fraction.Length > 24 || (dot >= 0 && fraction.IsEmpty) ||
            whole.Length + fraction.Length > 28 || whole.ContainsAnyExceptInRange('0', '9') ||
            fraction.ContainsAnyExceptInRange('0', '9') ||
            !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value)) throw new JsonException();
        return value;
    }
}
