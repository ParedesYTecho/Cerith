#nullable enable

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.TelemetryService;

// A previously initialized, independently authorized first-party client must own framing,
// dispatch and the login epoch. This reader cannot discover or start a client or log in.
internal static class CodexAppServerQuotaReader
{
    internal const string Source = "Codex.AppServer.RateLimits.v2";
    internal const string SupportedVersion = "0.177.4";

    // A caller issues a new lease on each account, user, route or consent change. The
    // transport must cap a single response before buffering it and discard notifications.
    internal sealed class Lease(string version, string accountId, CancellationToken revoked,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task<ReadOnlyMemory<byte>>> exchange)
    {
        internal readonly string Version = version;
        internal readonly string AccountId = accountId;
        internal readonly CancellationToken Revoked = revoked;
        internal readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task<ReadOnlyMemory<byte>>> Exchange = exchange;
        internal readonly MetricScope Scope = new();
    }

    internal sealed record Observation(CodexQuotaReading Reading, DateTimeOffset ObservedAt, MetricScope? Scope)
    {
        public override string ToString() => nameof(Observation);
    }

    internal static async Task<Observation> ReadAsync(Func<Lease?> authorized, TimeProvider clock,
        CancellationToken stop = default)
    {
        Observation Missing(string code, bool unavailable = false)
        {
            var reading = CodexQuotaReading.Failure(code);
            if (unavailable) Array.Fill(reading.Points, CodexQuotaPoint.Unavailable(code));
            return new(reading, clock.GetUtcNow(), null);
        }

        stop.ThrowIfCancellationRequested();
        Lease? Current()
        {
            // Do not surface profile paths, account identifiers or connection errors from the host.
            try { return authorized(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }

        Lease? lease = null;
        ReadOnlyMemory<byte> response;
        var id = Guid.NewGuid().ToString("N");
        try
        {
            lease = Current();
            if (lease is null || lease.Revoked.IsCancellationRequested || string.IsNullOrWhiteSpace(lease.AccountId))
                return Missing("channel_unavailable", unavailable: true);
            if (lease.Version != SupportedVersion) return Missing("unsupported_version", unavailable: true);

            var request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id, method = "account/rateLimits/read", @params = new { excludeResetCreditDetails = true }
            });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop, lease.Revoked);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            timeout.Token.ThrowIfCancellationRequested();
            response = await lease.Exchange(request, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            stop.ThrowIfCancellationRequested();
            return lease?.Revoked.IsCancellationRequested == true
                ? Missing("owner_changed", unavailable: true) : Missing("request_timeout");
        }
        catch (TimeoutException) { return Missing("request_timeout"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Missing("transport_failure");
        }

        if (response.Length is 0 or > CodexQuotaProvider.MaxResponseBytes) return Missing("response_size");
        var observedAt = clock.GetUtcNow();
        try
        {
            using var document = JsonDocument.Parse(response,
                new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var frame = document.RootElement;
            if (frame.ValueKind != JsonValueKind.Object || frame.GetPropertyCount() != 2 ||
                !frame.TryGetProperty("id", out var correlation) || !correlation.ValueEquals(id))
                return Missing("protocol_invalid");
            if (frame.TryGetProperty("error", out _)) return Missing("rpc_failure");
            var result = frame.GetProperty("result");
            if (result.ValueKind != JsonValueKind.Object) return Missing("schema_invalid");
            if (!result.TryGetProperty("accountId", out var owner) || owner.ValueKind != JsonValueKind.String ||
                !owner.ValueEquals(lease.AccountId))
                return Missing("identity_mismatch");

            // In this specific server version only a non-null permission attests *both*
            // active user and workspace at response time. False is an observation too.
            if (!result.TryGetProperty("ordinaryUsageAllowed", out var allowed) || allowed.ValueKind == JsonValueKind.Null)
                return Missing("identity_unverified", unavailable: true);
            if (allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Missing("schema_invalid");

            // The server can fall back to the first bucket in its legacy view. Trust neither
            // position nor a model alias: require two consistent, explicit ordinary views.
            var main = result.GetProperty("rateLimits");
            var buckets = result.GetProperty("rateLimitsByLimitId");
            if (!main.GetProperty("limitId").ValueEquals("codex") ||
                Present(main, "limitName", out _) || Present(main, "normalModelSlug", out _) ||
                !JsonElement.DeepEquals(main, buckets.GetProperty("codex")))
                return Missing("bucket_ambiguous");
            foreach (var bucket in buckets.EnumerateObject())
            {
                if (bucket.NameEquals("codex")) continue;
                if (bucket.Name.Equals("codex", StringComparison.OrdinalIgnoreCase) ||
                    !bucket.Value.GetProperty("limitId").ValueEquals(bucket.Name))
                    return Missing("bucket_ambiguous");
            }

            var points = new CodexQuotaPoint[CodexQuotaParser.BankedResetsAvailable + 1];
            Array.Fill(points, CodexQuotaPoint.Unavailable());
            ReadWindow(main, "primary", CodexQuotaParser.PrimaryRemaining, observedAt, points);
            ReadWindow(main, "secondary", CodexQuotaParser.SecondaryRemaining, observedAt, points);
            points[CodexQuotaParser.OrdinaryUsageAllowed] =
                points[CodexQuotaParser.PrimaryRemaining].ErrorCode == "reset_elapsed" ||
                points[CodexQuotaParser.SecondaryRemaining].ErrorCode == "reset_elapsed"
                ? CodexQuotaPoint.Unavailable("reset_elapsed")
                : CodexQuotaPoint.Fresh(MetricValue.From(allowed.GetBoolean()));
            points[CodexQuotaParser.BankedResetsAvailable] = ReadCount(result);

            if (!ReferenceEquals(lease, Current()) || lease.Revoked.IsCancellationRequested)
                return Missing("owner_changed", unavailable: true);
            stop.ThrowIfCancellationRequested();
            return new(new CodexQuotaReading(points), observedAt, lease.Scope);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Missing("schema_invalid");
        }
    }

    private static bool Present(JsonElement parent, string name, out JsonElement value) =>
        parent.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;

    private static CodexQuotaPoint ReadCount(JsonElement result)
    {
        if (!Present(result, "rateLimitResetCredits", out var summary)) return CodexQuotaPoint.Unavailable();
        if (summary.ValueKind != JsonValueKind.Object || Present(summary, "credits", out _))
            return CodexQuotaPoint.Error("invalid_reset_summary");
        if (!Present(summary, "availableCount", out var count)) return CodexQuotaPoint.Unavailable();
        return count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var n) && n >= 0
            ? CodexQuotaPoint.Fresh(MetricValue.From(n)) : CodexQuotaPoint.Error("invalid_reset_count");
    }

    private static void ReadWindow(JsonElement main, string name, int slot, DateTimeOffset observedAt,
        CodexQuotaPoint[] points)
    {
        if (!Present(main, name, out var window)) return;
        int reset = slot + CodexQuotaParser.PrimaryReset, duration = slot + CodexQuotaParser.PrimaryDuration;
        if (window.ValueKind != JsonValueKind.Object)
        {
            points[slot] = points[reset] = points[duration] = CodexQuotaPoint.Error("schema_invalid");
            return;
        }
        if (Present(window, "resetsAt", out var epoch))
        {
            if (epoch.ValueKind == JsonValueKind.Number && epoch.TryGetInt64(out long seconds) &&
                seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                var boundary = DateTimeOffset.FromUnixTimeSeconds(seconds);
                if (boundary <= observedAt)
                {
                    points[slot] = points[reset] = points[duration] = CodexQuotaPoint.Unavailable("reset_elapsed");
                    return;
                }
                points[reset] = CodexQuotaPoint.Fresh(MetricValue.From(boundary));
            }
            else points[reset] = CodexQuotaPoint.Error("invalid_reset");
        }

        if (Present(window, "usedPercent", out var used))
            points[slot] = used.ValueKind == JsonValueKind.Number && used.TryGetInt32(out var percentage) &&
                percentage is >= 0 and <= 100
                ? CodexQuotaPoint.Fresh(MetricValue.From(100d - percentage))
                : CodexQuotaPoint.Error("invalid_quota");

        // App-server rounds up to whole minutes. This is not a raw backend duration.
        if (Present(window, "windowDurationMins", out var durationMins))
            points[duration] = durationMins.ValueKind == JsonValueKind.Number && durationMins.TryGetInt64(out long minutes) &&
                minutes is > 0 and <= long.MaxValue / TimeSpan.TicksPerMinute
                ? CodexQuotaPoint.Fresh(MetricValue.From(TimeSpan.FromTicks(minutes * TimeSpan.TicksPerMinute)))
                : CodexQuotaPoint.Error("invalid_duration");
    }
}
