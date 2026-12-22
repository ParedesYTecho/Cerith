#nullable enable

using System;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cerith.TelemetryService.Providers.AI.MistralBilling;

internal enum MistralMonthOwner { Unreported, Customer, Seat, User, Unclear }
internal readonly record struct MistralBudget(decimal UsedPercent, DateTimeOffset? ResetAt);
internal readonly record struct MistralWindow(MistralBudget? Budget, bool Invalid = false);
internal sealed record MistralBudgets(MistralBudget? Api, MistralBudget? Vibe, MistralWindow FiveHour,
    MistralWindow Weekly, MistralMonthOwner ApiOwner, MistralMonthOwner VibeOwner, DateTimeOffset? VibePeriodEnd);

internal static partial class MistralBillingParser
{
    internal static MistralBudgets Read(ReadOnlyMemory<byte> bytes, bool personalWindows = false)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions
        {
            MaxDepth = 5, AllowDuplicateProperties = false
        });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("api_budget", out var api) || !root.TryGetProperty("vibe_budget", out var vibe))
            throw Invalid();
        var apiOwner = MonthOwner(api);
        var vibeOwner = MonthOwner(vibe);
        // Old responses omit both sets of windows; the existing monthly IDs do not assert an owner.
        // Do not leak a member's seat month through the unmarked sibling pool of a newer response.
        static bool Monthly(MistralMonthOwner own, MistralMonthOwner sibling) => own == MistralMonthOwner.Customer ||
            (own == MistralMonthOwner.Unreported && sibling is MistralMonthOwner.Unreported or MistralMonthOwner.Customer);
        var apiBudget = Monthly(apiOwner, vibeOwner) ? ReadBudget(api) : null;
        var showVibe = Monthly(vibeOwner, apiOwner);
        var vibeBudget = showVibe || personalWindows ? ReadBudget(vibe) : null;
        return new(apiBudget, showVibe ? vibeBudget : null, !personalWindows || vibeBudget is null ? default : ReadPersonalWindow(vibe, "5h"),
            !personalWindows || vibeBudget is null ? default : ReadPersonalWindow(vibe, "week"), apiOwner, vibeOwner,
            personalWindows ? vibeBudget?.ResetAt : null);
    }

    private static MistralBudget? ReadBudget(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object ||
            !item.TryGetProperty("usage_percentage", out var percent) || !TryDecimal(percent, out var used) ||
            used > 100 ||
            !item.TryGetProperty("initial_budget", out var initialBudget) || !TryDecimal(initialBudget, out var initial) ||
            !item.TryGetProperty("reset_at", out var resetAt) || !TryInstant(resetAt, out var reset) ||
            (item.TryGetProperty("payg_enabled", out var payg) &&
                payg.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            throw Invalid();

        // The published example omits currency. Explicit null, unlike omission, means no budget was derived.
        if (item.TryGetProperty("currency", out var currency) &&
            (currency.ValueKind == JsonValueKind.Null ? initial != 0 :
                currency.ValueKind != JsonValueKind.String || currency.GetString() is not string code || !CurrencyCode().IsMatch(code)))
            throw Invalid();

        return initial == 0 ? null : new(used, reset);
    }

    // Only the asking user's own short windows belong in personal metrics. Never inspect a seat list
    // or substitute the monthly, organization or seat budget for an unavailable personal window.
    private static MistralWindow ReadPersonalWindow(JsonElement vibe, string name)
    {
        if (!vibe.TryGetProperty("windows", out var windows)) return default;
        if (windows.ValueKind != JsonValueKind.Array) return new(null, true);
        bool seen = false;
        MistralWindow result = default;
        foreach (var row in windows.EnumerateArray())
        {
            if (!Matches(row, "name", name) || !Matches(row, "counts_for", "user")) continue;
            if (seen) return new(null, true);
            seen = true;
            if (!row.TryGetProperty("amount", out var amount) ||
                !row.TryGetProperty("usage_percentage", out var field) || !TryDecimal(field, out var used) || used > 100 ||
                !row.TryGetProperty("resets_at", out var reset)) return new(null, true);
            DateTimeOffset? at = null;
            if (reset.ValueKind != JsonValueKind.Null)
            {
                if (!TryInstant(reset, out var instant)) return new(null, true);
                at = instant;
            }
            if (amount.ValueKind == JsonValueKind.Null) continue;
            if (!TryDecimal(amount, out var allocation)) return new(null, true);
            if (allocation > 0) result = new(new MistralBudget(used, at));
        }
        return result;
    }

    private static MistralMonthOwner MonthOwner(JsonElement budget)
    {
        if (budget.ValueKind != JsonValueKind.Object) throw Invalid();
        if (!budget.TryGetProperty("windows", out var windows)) return MistralMonthOwner.Unreported;
        if (windows.ValueKind != JsonValueKind.Array) return MistralMonthOwner.Unclear;
        MistralMonthOwner? found = null;
        foreach (var row in windows.EnumerateArray())
        {
            if (!Matches(row, "name", "month")) continue;
            if (found.HasValue || !row.TryGetProperty("counts_for", out var owner) || owner.ValueKind != JsonValueKind.String)
                return MistralMonthOwner.Unclear;
            found = owner.GetString() switch
            {
                "customer" => MistralMonthOwner.Customer, "seat" => MistralMonthOwner.Seat,
                "user" => MistralMonthOwner.User, _ => MistralMonthOwner.Unclear
            };
        }
        return found ?? MistralMonthOwner.Unclear;
    }

    private static bool Matches(JsonElement row, string key, string value) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.String && field.ValueEquals(value);

    private static bool TryInstant(JsonElement field, out DateTimeOffset instant)
    {
        instant = default;
        return field.ValueKind == JsonValueKind.String && field.GetString() is string stamp &&
            ExplicitInstant().IsMatch(stamp) && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal, out instant);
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

    [GeneratedRegex(@"\A[A-Z]{3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyCode();

    [GeneratedRegex(@"\A[0-9]{1,28}(?:\.[0-9]{1,27})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecimal();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]{1,7})?(?:Z|[+-](?:0[0-9]|1[0-4]):[0-5][0-9])\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitInstant();
}
