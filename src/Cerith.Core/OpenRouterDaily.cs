#nullable enable

using System;

namespace Cerith.Core;

/// <summary>Source-specific contract for the free-model UTC day. Not a monetary allowance.</summary>
public static class OpenRouterDaily
{
    public const string Grant = "openrouter-daily";
    public const string Source = "OpenRouter.FreeRequests.ReadOnly.v1";
    public const string CredentialTarget = "Cerith/OpenRouter/FreeRequests";
    public static TimeSpan MaxReceiptAge { get; } = TimeSpan.FromMinutes(2);
    public static MetricId Remaining { get; } = new("ai.openrouter.quota.free_utc_day.requests.remaining");

    public static bool MatchesDescriptor(MetricDescriptor? descriptor) => descriptor is
        { ValueKind: MetricValueKind.Int64, Unit: "requests", SemanticType: "quota_remaining_count" } &&
        descriptor.Id == Remaining;
}
