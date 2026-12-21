#nullable enable
using System;
using Cerith.Core;

namespace Cerith.WidgetHost;

// Per ordinary percentage subscription, local to one pipe connection. No account data or polling.
internal sealed class CodexPercentAge(TimeProvider clock)
{
    private MetricSnapshot? _reading;
    private DateTimeOffset? _observed;
    private long _start;
    private TimeSpan _initialAge;
    private bool _stale;

    public bool HasReading => _reading is not null;

    public MetricSnapshot? Receive(MetricSnapshot frame)
    {
        _reading = null;
        if (frame.Source != CodexReceiptLifetime.Source) return frame;
        if (frame.State is not (MetricState.Fresh or MetricState.Stale))
        {
            // Always clear the value. Advance the per-pipe fence only for a withdrawal that
            // is not in the future at receipt; queued data can cross a backwards UTC step.
            // A replacement must postdate the last accepted observation and any withdrawal
            // that advanced the fence.
            if (frame.ObservedAt <= clock.GetUtcNow() &&
                (_observed is not { } last || frame.ObservedAt > last))
                _observed = frame.ObservedAt;
            _initialAge = CodexReceiptLifetime.MaximumAge;
            _stale = false;
            return frame;
        }
        if (frame.Confidence != MetricConfidence.Measured || frame.Value?.Kind != MetricValueKind.Double)
            return null;

        var now = clock.GetUtcNow();
        if (frame.ObservedAt > now) return null;
        if (_observed is { } previous && frame.ObservedAt < previous) return null;
        var percentage = frame.Value.Value.AsDouble();
        if (!double.IsFinite(percentage) || percentage is < 0 or > 100) return null;
        var age = now - frame.ObservedAt;
        if (_observed == frame.ObservedAt)
        {
            var elapsedAge = Age();
            if (elapsedAge > age) age = elapsedAge; // The same receipt cannot renew by republication.
        }
        else
        {
            _stale = false;
            _observed = frame.ObservedAt;
        }

        _initialAge = age;
        _start = clock.GetTimestamp();
        _reading = frame;
        _stale |= frame.State == MetricState.Stale;
        return Project();
    }

    private TimeSpan Age()
    {
        if (_observed is not { } observed) return CodexReceiptLifetime.MaximumAge;
        var utcAge = clock.GetUtcNow() - observed;
        var elapsed = clock.GetElapsedTime(_start);
        var cap = CodexReceiptLifetime.MaximumAge;
        if (utcAge < TimeSpan.Zero || elapsed < TimeSpan.Zero || _initialAge >= cap || elapsed >= cap - _initialAge)
            return cap;
        var monoAge = _initialAge + elapsed;
        return utcAge > monoAge ? utcAge : monoAge;
    }

    public TimeSpan UntilTransition() =>
        (_stale ? CodexReceiptLifetime.MaximumAge : CodexReceiptLifetime.StaleAfter) - Age();

    public MetricSnapshot? Project()
    {
        if (_reading is not { } sample) return null;
        var age = Age();
        if (age >= CodexReceiptLifetime.MaximumAge)
        {
            _reading = null;
            _initialAge = CodexReceiptLifetime.MaximumAge;
            return null;
        }
        if (age >= CodexReceiptLifetime.StaleAfter) _stale = true;
        if (!_stale || sample.State == MetricState.Stale) return sample;
        return new(sample.MetricId, sample.Value, sample.ObservedAt, MetricState.Stale, sample.Confidence,
                   sample.Source, sample.ErrorCode) { WindowDuration = sample.WindowDuration };
    }
}
