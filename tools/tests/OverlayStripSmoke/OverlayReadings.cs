#nullable enable

using System;
using System.Globalization;
using Cerith.Core;
using Windows.Foundation;

namespace Cerith.WidgetHost;

internal readonly record struct OverlayReadings(MetricSnapshot? Fps, MetricSnapshot? Frame,
    MetricSnapshot? Cpu = null, MetricSnapshot? Ram = null);

public sealed partial class OverlayStrip
{
    // The test host supplies both decisions. Values, an app label or a prior
    // session cannot establish a foreground grant.
    internal void Update(OverlayReadings readings, DateTimeOffset now, Size area, bool enabled = false,
        bool foreground = false, bool expanded = false)
    {
        if (!enabled || !foreground || !double.IsFinite(area.Width) || !double.IsFinite(area.Height) ||
            readings.Fps is not { Source: "PresentMon" } fps || readings.Frame is not { Source: "PresentMon" } frame ||
            fps.ObservedAt != frame.ObservedAt ||
            Read(fps, "game.fps.display", now) is not double rate || rate <= 0 ||
            Read(frame, "game.frametime.display", now) is not double ms || ms <= 0)
        {
            Dismiss();
            return;
        }

        ShowValues(area,
            rate < 1 ? "<1" : rate.ToString("0", CultureInfo.InvariantCulture),
            ms < .01 ? "<0.01" : ms.ToString("0.00", CultureInfo.InvariantCulture),
            expanded ? Usage(Read(readings.Cpu, "cpu.total.usage", now)) : null,
            expanded ? Usage(Read(readings.Ram, "ram.usage", now)) : null);
    }

    private static double? Read(MetricSnapshot? sample, string metric, DateTimeOffset now) =>
        sample is { State: MetricState.Fresh, Confidence: MetricConfidence.Measured, Value: { Kind: MetricValueKind.Double } value }
        && sample.MetricId.Value == metric && sample.ObservedAt <= now &&
        now - sample.ObservedAt < TimeSpan.FromSeconds(2) && double.IsFinite(value.AsDouble()) ? value.AsDouble() : null;

    private static string Usage(double? value) => value switch
    {
        null or < 0 or > 100 => "—",
        > 0 and < 1 => "<1%",
        > 99 and < 100 => ">99%",
        _ => value.Value.ToString("0", CultureInfo.InvariantCulture) + "%"
    };
}
