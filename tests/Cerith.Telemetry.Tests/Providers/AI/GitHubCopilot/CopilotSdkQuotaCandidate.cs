#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.Telemetry.Tests.Providers.AI.GitHubCopilot;

// Test assembly only. No transport, login, session, provider registration or history writes.
internal static class CopilotSdkQuotaCandidate
{
    internal const int MaximumBytes = 16 * 1024;
    internal enum Outcome { NoGrant, OwnerChanged, Unavailable, Invalid, Received }
    internal enum Kind { Absent, NoAllocation, Unlimited, Percent }
    internal readonly record struct Meter(Kind Kind, MetricSnapshot? Reading = null);
    internal sealed record Result(Outcome Outcome, Meter Chat = default, Meter Completions = default,
        Meter Premium = default);

    internal static async Task<Result> ObserveAsync(Func<MetricScope?> currentGrant,
        Func<CancellationToken, Task<ReadOnlyMemory<byte>>> getQuota,
        TimeProvider clock, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        // Non-null only during one uninterrupted, explicitly opted-in, owner-verified runtime epoch.
        var before = Grant();
        if (before is null) return new(Outcome.NoGrant);
        ReadOnlyMemory<byte> response;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            // Exactly one argument-free account.getQuota result. The double owns the buffer.
            response = await getQuota(timeout.Token).WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            throw new OperationCanceledException(stop);
        }
        catch (Exception)
        {
            // Never forward runtime data or the error message.
            return new(Outcome.Unavailable);
        }

        MetricScope? Grant()
        {
            try { return currentGrant(); }
            catch (Exception) { return null; }
        }

        stop.ThrowIfCancellationRequested();
        if (!ReferenceEquals(Grant(), before)) return new(Outcome.OwnerChanged);
        if (response.IsEmpty || response.Length > MaximumBytes) return new(Outcome.Invalid);

        try
        {
            using var doc = JsonDocument.Parse(response, new JsonDocumentOptions
                { AllowDuplicateProperties = false, MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != 1 ||
                !root.TryGetProperty("quotaSnapshots", out var map) || map.ValueKind != JsonValueKind.Object ||
                map.GetPropertyCount() > 3) return new(Outcome.Invalid);

            var received = clock.GetUtcNow();
            var known = 0;
            var result = new Result(Outcome.Received, Read("chat"), Read("completions"), Read("premium_interactions"));
            if (known != map.GetPropertyCount()) return new(Outcome.Invalid);
            stop.ThrowIfCancellationRequested();
            return ReferenceEquals(Grant(), before) ? result : new(Outcome.OwnerChanged);

            Meter Read(string key)
            {
                if (!map.TryGetProperty(key, out var item)) return new(Kind.Absent);
                known++;
                return Project(item, key, received, before);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return new(Outcome.Invalid);
        }
    }

    private static Meter Project(JsonElement item, string key, DateTimeOffset received, MetricScope scope)
    {
        var hasReset = item.TryGetProperty("resetDate", out var reset);
        if (item.GetPropertyCount() != (hasReset ? 8 : 7)) throw new JsonException();
        // The wire keys must be present before a generated SDK object could supply default zeroes.
        var entitlement = item.GetProperty("entitlementRequests").GetInt64();
        var unlimited = item.GetProperty("isUnlimitedEntitlement").GetBoolean();
        var used = item.GetProperty("usedRequests").GetInt64();
        var overage = item.GetProperty("overage");
        _ = item.GetProperty("overageAllowedWithExhaustedQuota").GetBoolean();
        _ = item.GetProperty("usageAllowedWithExhaustedQuota").GetBoolean();
        var percentage = item.GetProperty("remainingPercentage");
        var raw = percentage.GetRawText();
        if (entitlement < -1 || unlimited != (entitlement == -1) || used < 0 ||
            !double.IsFinite(overage.GetDouble()) || overage.GetRawText().StartsWith('-') ||
            raw.Length > 27 || raw.AsSpan().ContainsAny('-', 'e', 'E') ||
            !percentage.TryGetDecimal(out var percent) || percent > 100)
            throw new JsonException();
        if (hasReset && reset.ValueKind != JsonValueKind.Null)
        {
            if (reset.GetString() is not { Length: >= 20 and <= 33 } stamp ||
                (!stamp.EndsWith('Z') && stamp[^6] is not ('+' or '-')) ||
                !reset.TryGetDateTimeOffset(out _)) throw new JsonException();
        }

        // No reliable capture time or expiry in this type. No % for unbounded or unallocated buckets.
        if (unlimited) return new(Kind.Unlimited);
        if (entitlement == 0) return new(Kind.NoAllocation);
        return new(Kind.Percent, new MetricSnapshot(new($"ai.copilot-sdk-candidate.quota.{key}.percent_remaining"),
            MetricValue.From(percent), received, MetricState.Stale, MetricConfidence.Unknown,
            "GitHubCopilot.SdkCandidate.v2") { Scope = scope });
    }
}
