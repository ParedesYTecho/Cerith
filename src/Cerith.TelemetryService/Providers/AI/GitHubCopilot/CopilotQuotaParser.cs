#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cerith.TelemetryService.Providers.AI.GitHubCopilot;

internal static class CopilotQuotaParser
{
    internal const int MaxResponseBytes = 1024 * 1024;
    internal const int MaxBuckets = 3;

    private static readonly HashSet<string> SupportedBuckets = new(StringComparer.Ordinal)
    {
        "chat",
        "completions",
        "premium_interactions"
    };

    internal static CopilotQuotaReading Parse(ReadOnlyMemory<byte> payload, long? expectedAccountId = null)
    {
        if (payload.Length > MaxResponseBytes)
            throw new CopilotQuotaParseException("response_too_large");

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidResponse();
            EnsureUniqueProperties(root);

            var accountId = ReadPositiveAccountId(root);
            if (expectedAccountId.HasValue && accountId != expectedAccountId.Value)
                throw new CopilotQuotaParseException("identity_mismatch");

            bool? tokenBasedBilling = root.TryGetProperty("token_based_billing", out _)
                ? ReadRequiredBoolean(root, "token_based_billing") : null;
            var accountKey = HashAccountId(accountId);
            var buckets = new Dictionary<string, CopilotQuotaBucket>(StringComparer.Ordinal);
            // Bucket flags can contradict an account flag but cannot establish it.
            var observedBilling = tokenBasedBilling;
            if (root.TryGetProperty("quota_snapshots", out var rawBuckets) && rawBuckets.ValueKind != JsonValueKind.Null)
            {
                if (rawBuckets.ValueKind != JsonValueKind.Object) throw InvalidResponse();
                EnsureUniqueProperties(rawBuckets);
                foreach (var property in rawBuckets.EnumerateObject())
                {
                    if (buckets.Count == MaxBuckets || !SupportedBuckets.Contains(property.Name) ||
                        property.Value.ValueKind != JsonValueKind.Object)
                        throw new CopilotQuotaParseException("unsupported_bucket");
                    EnsureUniqueProperties(property.Value);
                    if (property.Value.TryGetProperty("token_based_billing", out _))
                    {
                        var flag = ReadRequiredBoolean(property.Value, "token_based_billing");
                        if (observedBilling.HasValue && observedBilling.Value != flag) throw InvalidResponse();
                        observedBilling = flag;
                    }

                    buckets.Add(property.Name, ParseBucket(property.Value));
                }
            }

            return new CopilotQuotaReading(accountKey, tokenBasedBilling, buckets,
                observedBilling == true ? null : ReadFreePercentages(root, buckets), ReadAccountReset(root));
        }
        catch (CopilotQuotaParseException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
        catch (ArgumentOutOfRangeException)
        {
            throw InvalidResponse();
        }
        catch (OverflowException)
        {
            throw InvalidResponse();
        }
    }

    internal static long ReadAuthenticatedAccountId(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length > 64 * 1024)
            throw new CopilotQuotaParseException("response_too_large");

        try
        {
            using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new CopilotQuotaParseException("identity_unavailable");
            EnsureUniqueProperties(root);
            return ReadPositiveAccountId(root);
        }
        catch (CopilotQuotaParseException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new CopilotQuotaParseException("identity_unavailable");
        }
    }

    private static IReadOnlyDictionary<string, double>? ReadFreePercentages(JsonElement root,
        IReadOnlyDictionary<string, CopilotQuotaBucket> snapshots)
    {
        // VS Code's legacy Free SKU reports remaining counts, not consumed tokens. Never
        // synthesize a replacement for a modern snapshot, even an empty or uncapped seat.
        if (!root.TryGetProperty("access_type_sku", out var sku) || sku.ValueKind != JsonValueKind.String ||
            !sku.ValueEquals("free_limited_copilot"u8) ||
            !root.TryGetProperty("limited_user_quotas", out var remaining) || remaining.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("monthly_quotas", out var monthly) || monthly.ValueKind != JsonValueKind.Object)
            return null;

        EnsureUniqueProperties(remaining);
        EnsureUniqueProperties(monthly);
        var percentages = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var name in new[] { "chat", "completions" })
        {
            if (snapshots.ContainsKey(name) ||
                !monthly.TryGetProperty(name, out var total) || total.ValueKind != JsonValueKind.Number ||
                !total.TryGetInt32(out var limit) || limit <= 0 ||
                !remaining.TryGetProperty(name, out var count) || count.ValueKind != JsonValueKind.Number ||
                !count.TryGetInt32(out var left) || left < 0 || left > limit)
                continue;
            var percent = 100d * left / limit;
            // An Int32 count and the percent's round-trip decimal (at most 17 digits)
            // multiply exactly in Decimal. A recurring or over-precise ratio must stay absent.
            var published = decimal.Parse(percent.ToString("R", CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture);
            if (published * limit == 100m * left)
                percentages.Add(name, percent);
        }
        return percentages;
    }

    private static CopilotQuotaBucket ParseBucket(JsonElement raw)
    {
        var unlimited = ReadRequiredBoolean(raw, "unlimited");
        var hasQuota = ReadOptionalBoolean(raw, "has_quota");

        var entitlement = ReadOptionalFiniteNumber(raw, "entitlement");
        var creditsUsed = ReadOptionalNonNegativeNumber(raw, "credits_used");
        var quotaRemaining = ReadOptionalNonNegativeNumber(raw, "quota_remaining");
        var percentRemaining = ReadOptionalPercent(raw, "percent_remaining");
        var resetAt = ReadOptionalUnixSeconds(raw, "quota_reset_at");

        if (entitlement is < 0 && (!unlimited || entitlement != -1))
            throw InvalidResponse();

        if (entitlement is < 0) entitlement = null;

        return new CopilotQuotaBucket(entitlement, creditsUsed, quotaRemaining, percentRemaining,
            resetAt, unlimited, hasQuota);
    }

    private static long ReadPositiveAccountId(JsonElement root)
    {
        if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number ||
            !id.TryGetInt64(out var value) || value <= 0)
            throw new CopilotQuotaParseException("identity_unavailable");

        return value;
    }

    internal static string HashAccountId(long accountId)
    {
        var material = Encoding.UTF8.GetBytes("github.com:copilot-user:" + accountId.ToString(CultureInfo.InvariantCulture));
        return Convert.ToHexString(SHA256.HashData(material)).ToLowerInvariant();
    }

    private static bool ReadRequiredBoolean(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) ||
            value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            throw InvalidResponse();

        return value.GetBoolean();
    }

    private static bool? ReadOptionalBoolean(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind is not JsonValueKind.True and not JsonValueKind.False)
            throw InvalidResponse();

        return value.GetBoolean();
    }

    private static double? ReadOptionalNonNegativeNumber(JsonElement parent, string name)
    {
        var number = ReadOptionalFiniteNumber(parent, name);
        if (number is < 0) throw InvalidResponse();
        return number;
    }

    private static double? ReadOptionalFiniteNumber(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;

        double number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetDouble(out number)) throw InvalidResponse();
        }
        else if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
        }
        else
        {
            throw InvalidResponse();
        }

        if (!double.IsFinite(number)) throw InvalidResponse();
        return number;
    }

    private static double? ReadOptionalPercent(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind == JsonValueKind.String)
        {
            // Older clients can send invariant numeric strings, including +.5 or 005.
            var text = value.GetString()!.Trim();
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                throw InvalidResponse();
            var sign = text.StartsWith('-') ? "-" : "";
            var unsigned = text.TrimStart('+', '-');
            var exp = unsigned.IndexOfAny(['e', 'E']);
            var mantissa = (exp < 0 ? unsigned : unsigned[..exp]).TrimStart('0').TrimEnd('.');
            if (mantissa.Length == 0 || mantissa[0] == '.') mantissa = "0" + mantissa;
            value = JsonElement.Parse(sign + mantissa + (exp < 0 ? "" : unsigned[exp..]));
        }
        if (value.ValueKind != JsonValueKind.Number) throw InvalidResponse();
        if (!value.TryGetDouble(out var percent) || !double.IsFinite(percent) || percent is < 0 or > 100)
            return null;
        // A wire value that would serialize as a different number must not become a measured percentage.
        return JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(percent)) ? percent : null;
    }

    private static DateTimeOffset? ReadAccountReset(JsonElement root)
    {
        // A date alone is not an instant. TryGetDateTimeOffset also accepts local time
        // and truncates excess fractional digits, so require explicit UTC and exact precision.
        if (!root.TryGetProperty("quota_reset_date_utc", out var stamp) ||
            stamp.ValueKind != JsonValueKind.String || !stamp.TryGetDateTimeOffset(out var reset) ||
            stamp.GetString() is not { Length: >= 20 and <= 33 } text || text[16] != ':')
            return null;
        var zoneLength = text[^1] == 'Z' ? 1 : text.EndsWith("+00:00", StringComparison.Ordinal) ? 6 : 0;
        int length = text.Length - zoneLength;
        return zoneLength > 0 && length is 19 or (>= 21 and <= 27) ? reset : null;
    }

    private static DateTimeOffset? ReadOptionalUnixSeconds(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var seconds) ||
            seconds < 0 || seconds > (DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch).Ticks / (decimal)TimeSpan.TicksPerSecond)
            throw InvalidResponse();
        if (seconds == 0) return null;

        var ticks = seconds * TimeSpan.TicksPerSecond;
        // Decimal parsing can itself round a long JSON number. Keep only instants that
        // round-trip exactly from the wire, without suppressing a valid sibling quota.
        if (ticks != decimal.Truncate(ticks) ||
            !JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(seconds)))
            return null;
        return DateTimeOffset.UnixEpoch.AddTicks((long)ticks);
    }

    private static void EnsureUniqueProperties(JsonElement value)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw InvalidResponse();
        }
    }

    private static CopilotQuotaParseException InvalidResponse() => new("response_invalid");
}

internal sealed record CopilotQuotaReading(
    string StableAccountKey,
    bool? TokenBasedBilling,
    IReadOnlyDictionary<string, CopilotQuotaBucket> Buckets,
    IReadOnlyDictionary<string, double>? FreePercentages = null,
    DateTimeOffset? AccountResetAt = null)
{
    public override string ToString() => nameof(CopilotQuotaReading);
}

internal sealed record CopilotQuotaBucket(
    double? Entitlement,
    double? CreditsUsed,
    double? QuotaRemaining,
    double? PercentRemaining,
    DateTimeOffset? ResetAt,
    bool Unlimited,
    bool? HasQuota);

internal sealed class CopilotQuotaParseException(string errorCode) : Exception
{
    internal string ErrorCode { get; } = errorCode;
}
