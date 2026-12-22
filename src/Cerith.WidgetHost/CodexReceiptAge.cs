#nullable enable
using System;
using Cerith.Core;

namespace Cerith.WidgetHost;

// One ordinary Codex value on one pipe. Reset timestamps are observations, not proof of a refill.
internal sealed class CodexReceiptAge(TimeProvider clock, bool reset = false)
{
    private MetricSnapshot? _reading;
    private DateTimeOffset? _observed;
    private long _start;
    private TimeSpan _initialAge;
    private bool _stale;
    private DateTimeOffset? _resetAt;
    private MetricValue? _accepted;

    // Age is measured from the source observation, not the time the UI subscribes.
    private TimeSpan MaximumAge =>
        _resetAt is { } boundary && _observed is { } observed && boundary - observed < CodexReceiptLifetime.MaximumAge
            ? boundary - observed : CodexReceiptLifetime.MaximumAge;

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
        if (frame.Confidence != MetricConfidence.Measured || frame.Value?.Kind !=
            (reset ? MetricValueKind.DateTimeOffset : MetricValueKind.Double))
            return null;

        var now = clock.GetUtcNow();
        if (frame.ObservedAt > now) return null;
        if (_observed is { } previous && frame.ObservedAt < previous) return null;
        DateTimeOffset? boundary = null;
        if (reset)
        {
            boundary = frame.Value.Value.AsDateTimeOffset();
        }
        else
        {
            var percentage = frame.Value.Value.AsDouble();
            if (!double.IsFinite(percentage) || percentage is < 0 or > 100) return null;
        }
        // One observation has one value. A frame that disagrees with the accepted one shows nothing.
        if (_observed == frame.ObservedAt && !Nullable.Equals(_accepted, frame.Value)) return null;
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

        _resetAt = boundary;
        _accepted = frame.Value;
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

    public TimeSpan UntilTransition()
    {
        var limit = MaximumAge;
        if (!_stale && CodexReceiptLifetime.StaleAfter < limit) limit = CodexReceiptLifetime.StaleAfter;
        return limit - Age();
    }

    public MetricSnapshot? Project()
    {
        if (_reading is not { } sample) return null;
        var age = Age();
        if (age >= MaximumAge)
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
