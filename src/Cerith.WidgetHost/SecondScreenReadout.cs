#nullable enable
using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

// These are separate overview readouts; the widget keeps its page and original geometry.
public sealed partial class MetricReadout
{
    // The full source name: Narrator announces it, while the visible label may be the short one.
    internal string ScreenLabel => _fullName ?? LabelText.Text;

    internal void UseSecondScreenLayout()
    {
        // The panel draws its own layout; overview cards would crowd its edge-to-edge readings.
        ReadoutRoot.Background = null;
        ReadoutRoot.BorderThickness = new Thickness(0);
        Margin = new Thickness(0);
        ContentLayout.ColumnDefinitions.RemoveAt(1);
        ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(Reading, 1);
        Grid.SetRowSpan(Reading, 1);
        Grid.SetColumn(Reading, 0);
        Grid.SetRow(Status, 2);
        Grid.SetRow(QuotaBar, 4);
        Reading.Orientation = Orientation.Vertical;
        ValueText.MinWidth = 0;
        ValueText.MaxWidth = double.PositiveInfinity;
        ValueText.TextAlignment = TextAlignment.Left;
        Reading.Children.Remove(Trend);
        Grid.SetRow(Trend, 3);
        Trend.Margin = new Thickness(0, 12, 0, 0);
        Trend.HorizontalAlignment = HorizontalAlignment.Left;
        ContentLayout.Children.Add(Trend);
    }

    internal void SizeForScreen(double width, double size, bool showTrace = true)
    {
        var inset = Math.Clamp(Math.Floor(size * .15), 6, 15);
        ContentLayout.Padding = new Thickness(0, inset, 0, inset);
        LabelText.FontSize = Math.Clamp(size * .29, 16, 34);
        StateText.FontSize = Math.Clamp(size * .21, 13, 22);
        StateDot.Width = StateDot.Height = Math.Clamp(size * .12, 7, 12);
        StateDot.Margin = new Thickness(0, Math.Ceiling(StateText.FontSize * .36), 0, 0);
        if (showTrace != ContentLayout.Children.Contains(Trend))
        {
            if (showTrace) ContentLayout.Children.Add(Trend);
            else ContentLayout.Children.Remove(Trend);
        }
        Trend.Width = Math.Max(4, width - 4);
        Trend.Height = Math.Clamp(size * .65, 26, 108);
        Trace.StrokeThickness = size >= 80 ? 2 : 1.5;
        FitScreenValue(width, size);
        DrawTrend();
    }

    internal void FitScreenValue(double width, double size)
    {
        var target = SecondScreenLayout.ValueSize(size, width, ValueRun.Text, UnitRun.Text);
        var unit = Math.Max(14, Math.Floor(target * .44));
        if (ValueText.FontSize != target) ValueText.FontSize = target;
        if (UnitRun.FontSize != unit) UnitRun.FontSize = unit;
    }

    // Even a brief pause could have missed a disconnect or non-Fresh observation.
    internal void BreakScreenTrace() => _trend?.Apply(null, null);
}
