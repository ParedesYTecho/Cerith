#nullable enable

using System;
using System.Globalization;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI.AntigravityCli;

internal static class AntigravityProjectionFields
{
    internal static void Fields(JsonElement item, params ReadOnlySpan<string> allowed)
    {
        var seen = 0;
        foreach (var property in item.EnumerateObject())
        {
            var index = allowed.IndexOf(property.Name);
            if (index < 0 || (seen & (1 << index)) != 0) throw new JsonException();
            seen |= 1 << index;
        }
    }

    internal static DateTimeOffset? ReadReset(JsonElement stamp)
    {
        if (stamp.GetString() is not { Length: >= 20 and <= 42 } text ||
            text[10] != 'T' || text[16] != ':' ||
            (text[^1] != 'Z' && (text[^6] is not ('+' or '-') || text[^3] != ':')) ||
            !stamp.TryGetDateTimeOffset(out var reset))
            throw new JsonException();
        // System.Text.Json truncates fractional digits after 100 ns. Do not treat
        // a real but unrepresentable reset as absent and keep its balance past expiry.
        int zoneLength = text[^1] == 'Z' ? 1 : 6;
        int clockEnd = text.Length - zoneLength;
        return clockEnd > 27 && text.AsSpan(27, clockEnd - 27).ContainsAnyExcept('0') ? null : reset;
    }

    internal static decimal ReadFraction(JsonElement field)
    {
        var text = field.GetRawText().AsSpan();
        if (text.Length > 28 || !field.TryGetDecimal(out var value) || value is < 0 or > 1)
            throw new JsonException();
        // TryGetDecimal may round 12e-29 to 1e-28. Reject unsupported precision instead.
        var marker = text.IndexOfAny('e', 'E');
        if (marker >= 0)
        {
            var dot = text[..marker].IndexOf('.');
            var places = dot >= 0 ? marker - dot - 1 : 0;
            if (!int.TryParse(text[(marker + 1)..], NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var exponent) || exponent < places - 28)
                throw new JsonException();
        }
        return value;
    }

    internal const string PrecisionUnavailable = "precision_unrepresentable";

    internal static bool HasPrecisionGap(MetricSnapshot row) =>
        row is { Value: null, State: MetricState.Unavailable, ErrorCode: PrecisionUnavailable };

    internal static MetricValue? ExactPercent(decimal percent)
    {
        // The existing history series and wire contract use Double. Parse the decimal's
        // spelling to get the nearest double; a direct decimal cast can miss it by one ULP.
        var text = percent.ToString("G29", CultureInfo.InvariantCulture);
        var number = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        var wire = number.ToString("R", CultureInfo.InvariantCulture);
        // Compare decimal digits without re-rounding the wire number into System.Decimal.
        return text == wire || JsonElement.DeepEquals(JsonElement.Parse(text), JsonElement.Parse(wire))
            ? MetricValue.From(number) : null;
    }
}
