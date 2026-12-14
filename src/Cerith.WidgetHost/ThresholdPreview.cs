#nullable enable

using System;
using Cerith.Core;

namespace Cerith.WidgetHost;

// Session-only evaluation of one live percentage. No I/O or notifications.
internal sealed class ThresholdPreview
{
    internal const int HoldSeconds = 5, CooldownSeconds = 30, ClearPoints = 5;
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);
    private readonly MetricId _id;
    private readonly int _threshold;
    private readonly QuietHours? _quiet;
    private string? _source;
    private TimeSpan? _window;
    private (DateTimeOffset At, TimeSpan Elapsed)? _last, _start;
    private TimeSpan? _matched;
    private bool _active;

    internal sealed record QuietHours(TimeOnly Start, TimeOnly End, TimeZoneInfo Zone)
    {
        internal bool Contains(DateTimeOffset instant) =>
            TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime).IsBetween(Start, End);
    }

    internal ThresholdPreview(MetricId id, int threshold, QuietHours? quiet = null)
    {
        if (threshold is < ClearPoints or > 100) throw new ArgumentOutOfRangeException(nameof(threshold));
        if (quiet is not null && quiet.Start == quiet.End)
            throw new ArgumentException("Choose different quiet hour boundaries.", nameof(quiet));
        _id = id;
        _threshold = threshold;
        _quiet = quiet;
    }

    internal bool HasEvidence => _last.HasValue;
    internal bool IsQuiet(DateTimeOffset instant) => _quiet?.Contains(instant) == true;

    internal static bool Supports(MetricDescriptor? descriptor) =>
        descriptor is { SemanticType: "percentage", Unit: "%", ValueKind: MetricValueKind.Double };

    // Expiry can remove evidence, never turn a silent stream into a match.
    internal bool Expire(DateTimeOffset now, TimeSpan elapsed)
    {
        if (_last is not { } last) return false;
        if (now >= last.At && now - last.At <= Gap && elapsed >= last.Elapsed &&
            elapsed - last.Elapsed <= Gap && !IsQuiet(now))
            return false;
        ResetEvidence();
        return true;
    }

    internal string Observe(MetricDescriptor? descriptor, MetricSnapshot? sample, DateTimeOffset now, TimeSpan elapsed) =>
        Observe(descriptor, sample, now, elapsed, out _);

    internal string Observe(MetricDescriptor? descriptor, MetricSnapshot? sample, DateTimeOffset now, TimeSpan elapsed,
        out bool matchedNow)
    {
        matchedNow = false;
        if (sample is null) return ResetEvidence("Waiting for a reading.");
        if (descriptor?.Id != _id || !Supports(descriptor) || sample.MetricId != _id)
            return ResetEvidence("Incompatible metric.");
        if (sample.State != MetricState.Fresh)
            return ResetEvidence($"{sample.State}. Waiting for fresh data.");
        if (sample.Confidence != MetricConfidence.Measured)
            return ResetEvidence($"{sample.Confidence}. Needs measured readings.");
        if (sample.Value is not { Kind: MetricValueKind.Double } value) return ResetEvidence("Invalid percentage.");
        var percent = value.AsDouble();
        if (!double.IsFinite(percent) || percent is < 0 or > 100) return ResetEvidence("Invalid percentage.");

        var at = sample.ObservedAt;
        if (at > now || now - at > Gap) return ResetEvidence("Reading outside the live window.");
        // A delayed sample cannot cross either boundary of the local schedule.
        if (IsQuiet(now) || IsQuiet(at)) return ResetEvidence("Quiet hours. Reading skipped.");
        if (_last is { } last)
        {
            if (at <= last.At || elapsed < last.Elapsed) return ResetEvidence("Repeated or out-of-order reading.");
            // Apply the same deadline even if dispatch of the UI timer is delayed.
            if (_source != sample.Source || _window != sample.WindowDuration) ResetEvidence();
            else Expire(now, elapsed);
        }

        _source = sample.Source;
        _window = sample.WindowDuration;
        _last = (at, elapsed);
        if (_active && percent > _threshold - ClearPoints) return "Matched. Still above the clear level.";
        _active = false;
        if (_matched is { } matched && elapsed - matched < TimeSpan.FromSeconds(CooldownSeconds))
            return $"Cooling down. {CooldownSeconds - (int)(elapsed - matched).TotalSeconds} s left.";
        if (percent < _threshold)
        {
            _start = null;
            return "Ready. Below the threshold.";
        }

        // Require both observation span and real elapsed time. A backlog delivered in a
        // burst, repeated frame or forward wall-clock change cannot complete the hold.
        _start ??= _last;
        var start = _start.Value;
        var seconds = Math.Min((at - start.At).TotalSeconds, (elapsed - start.Elapsed).TotalSeconds);
        if (seconds < HoldSeconds) return $"Holding. {(int)seconds} of {HoldSeconds} s.";
        _active = true;
        _matched = elapsed;
        _start = null;
        matchedNow = true;
        return "Matched. Hold completed.";
    }

    private string ResetEvidence(string reason = "")
    {
        // Loss of evidence breaks the hold, but does not bypass the cooldown.
        _start = _last = null;
        _source = null;
        _window = null;
        _active = false;
        return reason;
    }
}

internal sealed class ThresholdAlert(MetricId id)
{
    private ThresholdPreview? _rule;
    private DateTimeOffset _armedAfter;
    internal ThresholdPreset? Armed { get; private set; }
    internal string? LastEvaluation { get; private set; }

    internal void Configure(ThresholdPreset? preset, DateTimeOffset now)
    {
        _rule = preset?.Start(id);
        Armed = preset;
        LastEvaluation = null;
        _armedAfter = now;
    }

    internal DateTimeOffset? Observe(MetricDescriptor? descriptor, MetricSnapshot? sample, DateTimeOffset now,
        TimeSpan elapsed)
    {
        if (_rule is not { } rule) return null;
        if (sample is not null && sample.ObservedAt <= _armedAfter) sample = null;
        LastEvaluation = rule.Observe(descriptor, sample, now, elapsed, out bool matched);
        return matched ? sample?.ObservedAt : null;
    }
}
