#nullable enable

using System;
using System.Collections.Generic;
using Cerith.Core;

namespace Cerith.TelemetryService;

internal readonly record struct PresentMonDisplayBounds(long StartQpc, long EndQpc);

internal sealed class PresentMonIntervalWindow(long frequency, int capacity)
{
    internal const string Unverified = "display_interval_window_unverified";
    internal const string Unsupported = "display_interval_source_unsupported";
    internal const double MaxIntervalMilliseconds = 2000;

    private readonly Queue<(long Start, long End, double Milliseconds)> _intervals = new();
    private readonly long _recent = checked(2 * frequency);
    private readonly long _fresh = frequency * 3 / 4;
    private ulong _chain;
    private ulong _pollChain;
    private long _left;
    private long _last;
    private long _now;
    private bool _added;
    private string? _rejected;

    internal void BeginPoll(long now, bool overflow)
    {
        _now = now;
        _pollChain = 0;
        _added = false;
        _rejected = null;
        if (overflow) Reject(Unverified);
        else if (_last != 0 && (now < _last || now - _last > _recent)) ClearIntervalHistory();
    }

    internal void Observe(ulong chain, ulong presentQpc, byte dropped, double displayLatency, double interval)
    {
        if (_rejected is not null) return;
        if (chain == 0 || dropped > 1)
        {
            Reject(Unverified);
            return;
        }
        if (_pollChain != 0 && chain != _pollChain)
        {
            Reject("multiple_swap_chains");
            return;
        }
        _pollChain = chain;
        if (chain != _chain)
        {
            ClearIntervalHistory();
            _chain = chain;
        }
        // The frame API encodes absent display intervals as NaN for dropped rows.
        // They do not contribute a zero interval to this separate estimator.
        if (dropped == 1) return;
        if (presentQpc == 0 || presentQpc > (ulong)long.MaxValue ||
            !TryTicks(displayLatency, out var delay) ||
            presentQpc > (ulong)(long.MaxValue - delay))
        {
            Reject(Unverified);
            return;
        }
        // v2.6.0 exposes display latency from this present QPC, not a screen QPC.
        // Validate the reconstructed clock against the independently reported display delta.
        var screen = (long)presentQpc + delay;
        if (screen > _now || _now - screen > _recent)
        {
            Reject(Unverified);
            return;
        }
        // A collapsed runt may repeat the display timestamp with no interval.
        // It is not a new update and must not extend freshness or enter the average.
        if (screen == _last && double.IsNaN(interval)) return;
        if (!TryTicks(interval, out var intervalTicks))
        {
            Reject(Unverified);
            return;
        }
        if (_last == 0)
        {
            _left = _last = screen;
            return;
        }
        // Multiple displays of the same present may share a present QPC.
        // Only the reconstructed display timestamp must progress.
        if (screen <= _last || Math.Abs((screen - _last) - intervalTicks) > 1)
        {
            Reject(Unverified);
            return;
        }
        var previousScreen = _last;
        _last = screen;
        while (_intervals.TryPeek(out var oldest) && oldest.End <= screen - frequency) _intervals.Dequeue();
        if (_intervals.Count >= capacity)
        {
            Reject(Unverified);
            return;
        }
        _intervals.Enqueue((previousScreen, screen, interval));
        _added = true;
    }

    internal (MetricState State, double? Rate, double? Mean, double? Maximum, string? Code, TimeSpan? Age, PresentMonDisplayBounds? Bounds) Read(long completedAt)
    {
        if (_rejected is string reason) return (MetricState.Unavailable, null, null, null, reason, null, null);
        if (!_added || _intervals.Count < 2 || _last - _left < frequency ||
            completedAt < _last || completedAt - _last > _fresh)
            return (MetricState.Unavailable, null, null, null, Unverified, null, null);

        var sum = 0d;
        var maximum = 0d;
        foreach (var item in _intervals)
        {
            sum += item.Milliseconds;
            maximum = Math.Max(maximum, item.Milliseconds);
        }
        var mean = sum / _intervals.Count;
        var rate = 1000d / mean;
        return double.IsFinite(rate) && rate > 0
            ? (MetricState.Fresh, rate, mean, maximum, null,
                Age(completedAt - _last),
                new PresentMonDisplayBounds(_intervals.Peek().Start, _last))
            : (MetricState.Unavailable, null, null, null, Unverified, null, null);
    }

    // Round ages upward to the next UTC tick, never moving a source boundary later.
    private TimeSpan Age(long qpcTicks) => TimeSpan.FromTicks(
        (long)(((Int128)qpcTicks * TimeSpan.TicksPerSecond + frequency - 1) / frequency));

    private bool TryTicks(double milliseconds, out long ticks)
    {
        ticks = 0;
        if (!double.IsFinite(milliseconds) || milliseconds <= 0 || milliseconds > MaxIntervalMilliseconds) return false;
        ticks = (long)Math.Round(milliseconds * frequency / 1000d);
        return ticks > 0;
    }

    private void Reject(string reason)
    {
        _rejected = reason;
        ClearIntervalHistory();
    }

    private void ClearIntervalHistory()
    {
        _intervals.Clear();
        _last = _left = 0;
        _chain = 0;
        _added = false;
    }
}
