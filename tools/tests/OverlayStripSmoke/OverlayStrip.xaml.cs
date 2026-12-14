#nullable enable

using System;
using System.Globalization;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

internal readonly record struct OverlayReadings(MetricSnapshot? Fps, MetricSnapshot? Frame,
    MetricSnapshot? Cpu = null, MetricSnapshot? Ram = null);

public sealed partial class OverlayStrip : UserControl
{
    internal OverlayStrip() => InitializeComponent();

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

        Fps.Text = rate < 1 ? "<1" : rate.ToString("0", CultureInfo.InvariantCulture);
        Frame.Text = ms < .01 ? "<0.01" : ms.ToString("0.00", CultureInfo.InvariantCulture);
        Visibility = Visibility.Visible;
        if (expanded)
        {
            Cpu.Text = Usage(Read(readings.Cpu, "cpu.total.usage", now));
            Ram.Text = Usage(Read(readings.Ram, "ram.usage", now));
            Hardware.Visibility = Visibility.Visible;
        }
        if (!expanded || !Fits(area))
        {
            CollapseHardware();
            if (!Fits(area))
            {
                Dismiss();
                return;
            }
        }
        var label = $"Displayed FPS {Fps.Text}, frame time {Frame.Text} ms";
        if (Hardware.Visibility == Visibility.Visible) label += $", CPU {Cpu.Text}, RAM {Ram.Text}";
        AutomationProperties.SetName(this, label);
    }

    private bool Fits(Size area)
    {
        PlateSurface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = PlateSurface.DesiredSize;
        return size.Width > 0 && size.Height > 0 &&
            size.Width + Margin.Left + Margin.Right <= area.Width &&
            size.Height + Margin.Top + Margin.Bottom <= area.Height;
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

    private void CollapseHardware()
    {
        Hardware.Visibility = Visibility.Collapsed;
        Cpu.Text = Ram.Text = "";
    }

    internal void Dismiss()
    {
        Visibility = Visibility.Collapsed;
        Fps.Text = Frame.Text = "";
        CollapseHardware();
        AutomationProperties.SetName(this, "");
    }
}
