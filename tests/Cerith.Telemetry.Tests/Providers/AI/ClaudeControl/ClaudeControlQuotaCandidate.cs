#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI;

namespace Cerith.Telemetry.Tests.Providers.AI.ClaudeControl;

// Tests only: a cooperating Query already exists. Never start, resume or attach to Claude.
internal static class ClaudeControlQuotaCandidate
{
    internal enum Outcome { NoGrant, OwnerChanged, Invalid, Unavailable, NotExposed, NoData, Observed }
    internal sealed record Result(Outcome Outcome, IReadOnlyList<MetricSnapshot> Samples);

    // Only the reduced control result for three named weekly windows; no session, errors or account fields.
    internal static async Task<Result> ReadAsync(Func<MetricScope?> grant,
        Func<bool, CancellationToken, Task<ReadOnlyMemory<byte>>> readWithSkipBehaviors,
        TimeProvider clock, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var scope = Scope();
        if (scope is null) return new(Outcome.NoGrant, []);
        ReadOnlyMemory<byte> data;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            data = await readWithSkipBehaviors(true, timeout.Token).WaitAsync(timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
        }
        catch (Exception)
        {
            stop.ThrowIfCancellationRequested();
            return new(Outcome.Unavailable, []);
        }

        if (!ReferenceEquals(scope, Scope())) return new(Outcome.OwnerChanged, []);
        if (data.IsEmpty || data.Length > 4096) return new(Outcome.Invalid, []);
        try
        {
            using var doc = JsonDocument.Parse(data, new JsonDocumentOptions
                { AllowDuplicateProperties = false, MaxDepth = 3 });
            var result = Project(doc.RootElement, scope, clock.GetUtcNow());
            stop.ThrowIfCancellationRequested();
            return ReferenceEquals(scope, Scope()) ? result : new(Outcome.OwnerChanged, []);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or FormatException)
        {
            return new(Outcome.Invalid, []);
        }

        MetricScope? Scope()
        {
            try { return grant(); }
            catch (Exception) { return null; }
        }
    }

    private static Result Project(JsonElement answer, MetricScope scope, DateTimeOffset receipt)
    {
        if (answer.GetPropertyCount() != 2 || !answer.TryGetProperty("rate_limits_available", out var flag) ||
            !answer.TryGetProperty("rate_limits", out var limits)) throw new JsonException();
        if (limits.ValueKind == JsonValueKind.Null)
            return new(flag.GetBoolean() ? Outcome.Unavailable : Outcome.NotExposed, []);
        if (!flag.GetBoolean()) throw new JsonException();

        var samples = new List<MetricSnapshot>(6);
        var week = TimeSpan.FromDays(7);
        int known = 0;
        foreach (var key in new[] { "seven_day_opus", "seven_day_sonnet", "seven_day_oauth_apps" })
        {
            if (!limits.TryGetProperty(key, out var item)) continue;
            known++;
            if (item.ValueKind == JsonValueKind.Null) continue;
            bool detail = item.TryGetProperty("utilization_precise", out var precise);
            if (item.GetPropertyCount() != (detail ? 3 : 2) ||
                !item.TryGetProperty("utilization", out var usedField) ||
                !item.TryGetProperty("resets_at", out var resetField)) throw new JsonException();
            if (detail) _ = Percentage(precise); // Display only; never replace the enforcement meter.
            var used = Percentage(usedField);
            if (resetField.ValueKind == JsonValueKind.Null) continue;
            var reset = resetField.GetString();
            if (reset is not { Length: 20 or >= 22 and <= 28 } ||
                !DateTimeOffset.TryParseExact(reset, reset.Length == 20
                    ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) ||
                end - receipt > week) throw new JsonException();
            if (!used.HasValue || end <= receipt) continue;

            Add("remaining", MetricValue.From((double)(100m - used.Value)));
            Add("reset", MetricValue.From(end));

            void Add(string suffix, MetricValue value) =>
                samples.Add(new(new($"ai.claude-control-candidate.quota.{key}.{suffix}"), value, receipt,
                    MetricState.Stale, MetricConfidence.Unknown, "Claude.ControlCandidate.v1")
                    { Scope = scope, WindowDuration = week });
        }
        if (limits.GetPropertyCount() != known) throw new JsonException();
        return new(samples.Count == 0 ? Outcome.NoData : Outcome.Observed, samples);

        static decimal? Percentage(JsonElement field)
        {
            if (field.ValueKind == JsonValueKind.Null) return null;
            if (!ClaudeProjectionFields.TryPercentage(field, out var value)) throw new JsonException();
            return value;
        }
    }
}
