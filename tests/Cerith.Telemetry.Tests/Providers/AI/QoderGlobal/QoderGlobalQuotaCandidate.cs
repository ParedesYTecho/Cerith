#nullable enable

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.Telemetry.Tests.Providers.AI.QoderGlobal;

// One synthetic result of the International SDK Query.getUsageInfo(), not the CLI control envelope.
internal static class QoderGlobalQuotaCandidate
{
    internal const int MaximumBytes = 32 * 1024;
    internal enum Outcome { NoGrant, OwnerUnverified, Unavailable, Invalid, Expired, Received }
    internal sealed record Bucket(MetricSnapshot? Limit, MetricSnapshot? Used, MetricSnapshot? Remaining);
    internal sealed record Result(Outcome Outcome, Bucket? Included = null, Bucket? AddOn = null,
        Bucket? Organization = null, bool? Exceeded = null);

    // Non-null only for a separately authorized Global query with independently bound account and tenant.
    internal sealed class Grant(Func<string, bool> matchesOwner)
    {
        internal MetricScope Scope { get; } = new();
        internal bool Matches(string id) => matchesOwner(id);
    }

    internal static async Task<Result> ReadAsync(Func<Grant?> current,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> getUsageInfo, TimeProvider clock,
        CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var grant = Current();
        if (grant is null) return new(Outcome.NoGrant);

        ReadOnlyMemory<byte> response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            response = await getUsageInfo(timeout.Token).WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (Exception)
        {
            stop.ThrowIfCancellationRequested();
            return new(Outcome.Unavailable);
        }
        if (!ReferenceEquals(grant, Current())) return new(Outcome.OwnerUnverified);
        if (response.IsEmpty || response.Length > MaximumBytes) return new(Outcome.Invalid);

        try
        {
            using var doc = JsonDocument.Parse(response, new JsonDocumentOptions
                { AllowDuplicateProperties = false, MaxDepth = 8 });
            var result = Project(doc.RootElement, grant, clock.GetUtcNow());
            stop.ThrowIfCancellationRequested();
            return ReferenceEquals(grant, Current()) ? result : new(Outcome.OwnerUnverified);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return new(Outcome.Invalid);
        }

        Grant? Current()
        {
            try { return current(); }
            catch (Exception) { return null; }
        }
    }

    private static Result Project(JsonElement usage, Grant grant, DateTimeOffset received)
    {
        if (usage.ValueKind == JsonValueKind.Null) return new(Outcome.Unavailable);
        foreach (var field in usage.EnumerateObject())
            if (field.Name is not ("userId" or "userType" or "usageType" or "totalUsagePercentage" or
                "isHighestTier" or "expiresAt" or "upgradeUrl" or "isQuotaExceeded" or "isPlanQuotaProrated" or
                "userQuota" or "addOnQuota" or "orgResourcePackage" or "dedicatedResourcePackages" or "session"))
                throw new JsonException();
        if (!usage.TryGetProperty("userQuota", out _) && !usage.TryGetProperty("addOnQuota", out _) &&
            !usage.TryGetProperty("orgResourcePackage", out _)) return new(Outcome.Unavailable);

        // A missing userId is valid in the SDK, but cannot tie the result to this grant.
        if (!usage.TryGetProperty("userId", out var owner) || owner.GetString() is not { Length: > 0 and <= 256 } id ||
            string.IsNullOrWhiteSpace(id)) return new(Outcome.OwnerUnverified);
        try
        {
            if (!grant.Matches(id)) return new(Outcome.OwnerUnverified);
        }
        catch (Exception) { return new(Outcome.OwnerUnverified); }

        if (usage.TryGetProperty("expiresAt", out var expiry) &&
            DateTimeOffset.FromUnixTimeMilliseconds(expiry.GetInt64()) <= received)
            return new(Outcome.Expired);
        bool? exceeded = usage.TryGetProperty("isQuotaExceeded", out var over) ? over.GetBoolean() : null;
        var included = Pool("userQuota", "included");
        var addOn = Pool("addOnQuota", "add_on");
        var organization = Pool("orgResourcePackage", "organization");
        if (included is null && addOn is null && organization is null) return new(Outcome.Unavailable);
        return new(Outcome.Received, included, addOn, organization, exceeded);

        Bucket? Pool(string name, string slot)
        {
            if (!usage.TryGetProperty(name, out var item)) return null;
            bool shared = name == "orgResourcePackage";
            var ceiling = shared ? "cap" : "total";
            foreach (var field in item.EnumerateObject())
                if (field.Name != ceiling && field.Name is not ("unit" or "used" or "remaining" or "percentage") &&
                    !(shared && field.Name == "available") && !(name == "addOnQuota" && field.Name == "detailUrl"))
                    throw new JsonException();

            if (!item.TryGetProperty("unit", out var unit) || unit.GetString() != "credits") return null;
            if (shared && (!item.TryGetProperty("available", out var enabled) || !enabled.GetBoolean())) return null;
            var limit = Read(ceiling);
            var used = Read("used");
            var left = Read("remaining");
            if (limit is null && used is null && left is null) return null;
            if (left?.Value is MetricValue remaining &&
                (exceeded == true && remaining.AsDecimal() > 0 ||
                 limit?.Value is MetricValue maximum && remaining.AsDecimal() > maximum.AsDecimal()))
                throw new JsonException();
            return new(limit, used, left);

            MetricSnapshot? Read(string key)
            {
                if (!item.TryGetProperty(key, out var number)) return null;
                // The SDK exposes JS numbers. Keep a restricted fixed-point subset only.
                var raw = number.GetRawText();
                if (raw.Length > 28 || raw.AsSpan().ContainsAny('-', 'e', 'E') ||
                    !number.TryGetDecimal(out var value) || value > 9007199254740991m)
                    throw new JsonException();
                return new MetricSnapshot(new($"ai.qoder-global-candidate.credits.{slot}.{key}"),
                    MetricValue.From(value), received, MetricState.Stale, MetricConfidence.Unknown,
                    "Qoder.Global.SdkCandidate.v1") { Scope = grant.Scope };
            }
        }
    }
}
