#nullable enable

using System;
using System.Globalization;
using System.Text.Json;

namespace Cerith.TelemetryService.Providers.AI;

internal static class ClaudeProjectionFields
{
    internal static bool TryPercentage(JsonElement percent, out decimal used)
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
}
