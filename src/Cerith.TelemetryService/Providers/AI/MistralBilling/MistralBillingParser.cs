#nullable enable

using System;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cerith.TelemetryService.Providers.AI.MistralBilling;

internal readonly record struct MistralBudget(decimal UsedPercent, DateTimeOffset ResetAt);

internal static partial class MistralBillingParser
{
    internal static (MistralBudget? Api, MistralBudget? Vibe) Read(ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions
        {
            MaxDepth = 5, AllowDuplicateProperties = false
        });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("api_budget", out var api) || !root.TryGetProperty("vibe_budget", out var vibe))
            throw Invalid();
        return (ReadBudget(api), ReadBudget(vibe));
    }

    private static MistralBudget? ReadBudget(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("usage_percentage", out var percent) || !TryDecimal(percent, out var used) ||
            used > 100 ||
            !item.TryGetProperty("initial_budget", out var initialBudget) || !TryDecimal(initialBudget, out var initial) ||
            !item.TryGetProperty("reset_at", out var resetAt) || resetAt.ValueKind != JsonValueKind.String ||
            resetAt.GetString() is not string stamp || !UtcInstant().IsMatch(stamp) ||
            !DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var reset) ||
            (item.TryGetProperty("payg_enabled", out var payg) &&
                payg.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            throw Invalid();

        // The published example omits currency. Explicit null, unlike omission, means no budget was derived.
        if (item.TryGetProperty("currency", out var currency) &&
            (currency.ValueKind == JsonValueKind.Null ? initial != 0 :
                currency.ValueKind != JsonValueKind.String || currency.GetString() is not ("EUR" or "USD")))
            throw Invalid();

        return initial == 0 ? null : new(used, reset);
    }

    private static bool TryDecimal(JsonElement field, out decimal amount)
    {
        amount = 0;
        var text = field.ValueKind switch
        {
            JsonValueKind.String => field.GetString(),
            JsonValueKind.Number => field.GetRawText(),
            _ => null
        };
        // At most 28 digits prevents Decimal.TryParse from silently rounding the reported number.
        return text is { Length: >= 1 and <= 29 } && PlainDecimal().IsMatch(text) &&
            (text.Length != 29 || text.Contains('.')) &&
            decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount);
    }

    private static JsonException Invalid() => new("Unsupported Mistral budget response.");

    [GeneratedRegex(@"\A[0-9]{1,28}(?:\.[0-9]{1,27})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecimal();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]{1,6})?(?:Z|\+00:00)\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex UtcInstant();
}
