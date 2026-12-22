#nullable enable

using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI;

// Desktop's own rolling cache is neither an account API nor evidence of the current
// Claude Code login. Do not retain organizations, create a scope, or infer reset times.
internal sealed class ClaudeDesktopUsageReader(string local, string roaming, TimeProvider? clock = null,
    string? policyRoot = null)
{
    private readonly QuotaImportFile.ClaudeDesktopStore _store = new();
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FiveHours = TimeSpan.FromHours(5);
    private static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTimeOffset _effectiveNow;
    private DateTimeOffset _newestObservation;
    private long _lastTick;
    private long _readTick;
    private MetricSnapshot[]? _last;

    internal async Task RunAsync(MetricRegistry registry, MetricBus bus, CancellationToken stop)
    {
        if (!registry.TryRegister(new(ClaudeDesktopUsage.FiveHour, "Claude Desktop 5h remaining (cache)",
                "quota_remaining", MetricValueKind.Double, unit: "%")) ||
            !registry.TryRegister(new(ClaudeDesktopUsage.SevenDay, "Claude Desktop 7d remaining (cache)",
                "quota_remaining", MetricValueKind.Double, unit: "%")))
            throw new InvalidOperationException("Duplicate Claude Desktop descriptor.");

        // Replay only the filtered snapshot for new IPC subscribers; no continuous file watcher.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), _clock);
        do
        {
            stop.ThrowIfCancellationRequested();
            var snapshots = Poll();
            foreach (var snapshot in snapshots)
                await bus.PublishAsync(snapshot, stop).ConfigureAwait(false);
            if (snapshots[0].ErrorCode == "desktop_revoked") return;
        } while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
    }

    // Product uses LocalAppData for both. Validation can isolate Cerith's grant from provider data.
    private bool Granted() => SourcePermissions.Load(policyRoot ?? local).Enabled.Contains(ClaudeDesktopUsage.Grant);

    internal MetricSnapshot[] Poll()
    {
        var tick = _clock.GetTimestamp();
        var now = _clock.GetUtcNow();
        // Reopening the exact same file must not extend its lifespan after a wall-clock correction.
        if (_effectiveNow != default) _effectiveNow += _clock.GetElapsedTime(_lastTick, tick);
        if (now > _effectiveNow) _effectiveNow = now;
        _lastTick = tick;

        if (!Granted()) return _last = Absent("desktop_revoked");
        if (_last is null || _clock.GetElapsedTime(_readTick, tick) >= Refresh)
        {
            _readTick = tick;
            _last = Read(now, out var observed);
            if (!Granted()) return _last = Absent("desktop_revoked");
            if (observed != default)
            {
                if (observed < _newestObservation)
                    return _last = Absent("desktop_invalid", MetricState.Error);
                if (observed > _newestObservation)
                {
                    // A distinct, later source sample gets its own age. The same timestamp
                    // (even with different percentages) keeps its original expiry.
                    _newestObservation = observed;
                    _effectiveNow = now;
                }
                if (_effectiveNow - observed >= Lifetime) return _last = Absent("desktop_expired");
            }
        }
        foreach (var row in _last)
        {
            if (row.Value is null) continue;
            if (row.ObservedAt > now) return _last = Absent("desktop_invalid", MetricState.Error);
            if (_effectiveNow - row.ObservedAt >= Lifetime) return _last = Absent("desktop_expired");
        }
        return _last;
    }

    private MetricSnapshot[] Read(DateTimeOffset now, out DateTimeOffset observed)
    {
        observed = default;
        try
        {
            // Fixed roots only. Never enumerate packages or inspect other profile files.
            Func<byte[]>[] reads =
            [
                () => QuotaImportFile.ReadClaudeDesktop(Path.Combine(roaming, "Claude")),
                () => _store.Read(local),
                () => QuotaImportFile.ReadClaudeDesktop(Path.Combine(local, "Packages",
                    QuotaImportFile.ClaudeDesktopStore.Family, "LocalCache", "Roaming", "Claude"))
            ];
            MetricSnapshot[]? result = null;
            DateTimeOffset candidateTime = default;
            foreach (var read in reads)
            {
                byte[] bytes;
                try { bytes = read(); }
                catch (FileNotFoundException) { continue; }
                try
                {
                    if (result is not null) return Absent("desktop_ambiguous");
                    result = Parse(bytes, now, out candidateTime);
                }
                finally { Array.Clear(bytes); }
            }
            observed = candidateTime;
            return result ?? Absent("desktop_missing");
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException or InvalidOperationException)
        {
            return Absent("desktop_invalid", MetricState.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return Absent("desktop_unreadable", MetricState.Error);
        }
    }

    private MetricSnapshot[] Parse(byte[] bytes, DateTimeOffset now, out DateTimeOffset sourceTime)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 6, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            !version.TryGetInt32(out var schema) || schema != 2 || !root.TryGetProperty("samples", out var samples) ||
            samples.ValueKind != JsonValueKind.Array || samples.GetArrayLength() is 0 or > 8192)
            throw new InvalidDataException();

        Guid? organization = null;
        long newest = 0;
        JsonElement meters = default;
        bool tied = false;
        foreach (var sample in samples.EnumerateArray())
        {
            if (sample.ValueKind != JsonValueKind.Object || !sample.TryGetProperty("org", out var org) ||
                !org.TryGetGuid(out var id) || id == Guid.Empty || (organization.HasValue && organization != id) ||
                !sample.TryGetProperty("t", out var time) || !TryMilliseconds(time, out var ms) ||
                ms <= 0 || ms > now.ToUnixTimeMilliseconds() ||
                !sample.TryGetProperty("u", out var usage) || usage.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException();
            organization = id;
            if (ms < newest) continue;
            tied = ms == newest;
            newest = ms;
            meters = usage;
        }
        if (tied) throw new InvalidDataException();
        var observed = DateTimeOffset.FromUnixTimeMilliseconds(newest);
        sourceTime = observed;

        // Both values must come from the same observation. No backfill from earlier windows.
        return
        [
            Remaining("fh", ClaudeDesktopUsage.FiveHour, FiveHours),
            Remaining("sd", ClaudeDesktopUsage.SevenDay, SevenDays)
        ];

        MetricSnapshot Remaining(string key, MetricId id, TimeSpan window)
        {
            if (!meters.TryGetProperty(key, out var value) || value.ValueKind == JsonValueKind.Null)
                return Missing(id, "desktop_missing_meter", MetricState.Unavailable);
            if (!ClaudeProjectionFields.TryPercentage(value, out var used))
                return Missing(id, "desktop_invalid_meter", MetricState.Error);
            return new(id, MetricValue.From((double)(100m - used)), observed, MetricState.Stale,
                MetricConfidence.Unknown, ClaudeDesktopUsage.Source) { WindowDuration = window };
        }
    }

    private static bool TryMilliseconds(JsonElement value, out long milliseconds)
    {
        if (value.TryGetInt64(out milliseconds)) return true;
        // Some v2 fixtures serialize a whole millisecond as a floating-point JSON number.
        // Do not round a fractional, overflowing or excessively precise timestamp.
        if (value.GetRawText().Length > 18 || !value.TryGetDecimal(out var number) ||
            number is <= 0 or > long.MaxValue || number != decimal.Truncate(number)) return false;
        milliseconds = (long)number;
        return true;
    }

    private MetricSnapshot[] Absent(string code, MetricState state = MetricState.Unavailable) =>
        [Missing(ClaudeDesktopUsage.FiveHour, code, state), Missing(ClaudeDesktopUsage.SevenDay, code, state)];

    private MetricSnapshot Missing(MetricId id, string code, MetricState state) =>
        new(id, null, _clock.GetUtcNow(), state, MetricConfidence.Unknown, ClaudeDesktopUsage.Source, code);
}
