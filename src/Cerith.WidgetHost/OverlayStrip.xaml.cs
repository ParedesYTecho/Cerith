#nullable enable

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public sealed partial class OverlayStrip : UserControl
{
    internal OverlayStrip() => InitializeComponent();

    // This is a labelled sizing example, never a provider, metric subscription or history input.
    internal Size ShowExample(Size area)
    {
        ShowValues(area, "164", "6.14", "32%", "68%");
        return Visibility == Visibility.Visible ? PlateSize : default;
    }

    private Size PlateSize => new(
        Math.Ceiling(PlateSurface.DesiredSize.Width + Margin.Left + Margin.Right),
        Math.Ceiling(PlateSurface.DesiredSize.Height + Margin.Top + Margin.Bottom));

    private void ShowValues(Size area, string rate, string ms, string? cpu, string? ram)
    {
        Fps.Text = rate;
        Frame.Text = ms;
        Visibility = Visibility.Visible;
        if (cpu is not null && ram is not null)
        {
            Cpu.Text = cpu;
            Ram.Text = ram;
            Hardware.Visibility = Visibility.Visible;
        }
        if (cpu is null || ram is null || !Fits(area))
        {
            CollapseHardware();
            if (!Fits(area))
            {
                Dismiss();
                return;
            }
        }
        var label = $"{SampleLabel.Text}: displayed FPS {rate}, frame time {ms} ms";
        if (Hardware.Visibility == Visibility.Visible) label += $", CPU {cpu}, RAM {ram}";
        AutomationProperties.SetName(this, label);
    }

    private bool Fits(Size area)
    {
        PlateSurface.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = PlateSize;
        return double.IsFinite(area.Width) && double.IsFinite(area.Height) && PlateSurface.DesiredSize is
            { Width: > 0, Height: > 0 } && size.Width <= area.Width && size.Height <= area.Height;
    }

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
