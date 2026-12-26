#nullable enable
using System;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public sealed partial class QuotaMeter : UserControl
{
    private MetricSparklineSequence? _trend;
    private (GlanceMeter Meter, CardArea Area, bool Status, double Size)? _shown;

    public QuotaMeter() => InitializeComponent();

    internal void Apply(GlanceMeter meter, CardArea area, bool showStatus, double size)
    {
        // One reading of a card changes while the others stay; redraw only that one.
        if (_shown == (meter, area, showStatus, size)) return;
        _shown = (meter, area, showStatus, size);
        LabelText.Text = meter.Low ? meter.Label + " · low" : meter.Label;
        VisualStateManager.GoToState(this, meter.Low ? "Low" : area.ToString(), false);
        ValueRun.Text = meter.Value;
        ValueText.FontSize = size;
        UnitRun.FontSize = size > 30 ? 18 : size >= 22 ? 15 : 12;
        var stacked = meter.Lead || area == CardArea.Hardware && size >= 22;
        LabelText.FontSize = size >= 22 ? 14 : 12;
        // The name rests on the baseline of the number beside it.
        LabelText.Margin = new(0, 0, 0, stacked ? 0 : size / 4 - 3.5);
        // Keep long readings and their unit together within the available column.
        Grid.SetRow(Number, stacked ? 1 : 0);
        Grid.SetColumn(Number, stacked ? 0 : 1);
        Grid.SetColumnSpan(Number, stacked ? 2 : 1);
        // A short reason fits beside the dash, so the row keeps its height when the first value arrives.
        var beside = showStatus && !GlanceCard.HasValue(meter.State) && meter.Status.Length < 15;
        UnitRun.Text = beside ? " " + meter.Status.ToLowerInvariant() : meter.Unit;
        // Without a reported percentage there is no bar: an empty one would look like zero.
        Bar.Visibility = meter.Percent is null || meter.Trend is not null ? Visibility.Collapsed : Visibility.Visible;
        _trend = meter.Trend;
        Trend.Visibility = _trend is null ? Visibility.Collapsed : Visibility.Visible;
        Trend.MinHeight = size > 18 ? 82 : 32;
        Half.Visibility = size > 18 ? Visibility.Visible : Visibility.Collapsed;
        DrawTrend();
        if (meter.Percent is { } percent)
        {
            Filled.Width = new GridLength(percent, GridUnitType.Star);
            Empty.Width = new GridLength(100 - percent, GridUnitType.Star);
        }
        // The time left is what matters in a reset; the words before it and a total beside an amount step back.
        const string before = "resets in ";
        var caption = meter.Reset ?? "";
        var muted = caption.StartsWith(before, StringComparison.Ordinal) ? before.Length : meter.ResetExact is null ? caption.Length : 0;
        CaptionRun.Text = caption[..muted];
        ResetRun.Text = caption[muted..];
        // Keep reset lines level across a row when a count has no bar.
        ResetText.Margin = new Thickness(0, meter.Percent is null ? 11 : 4, 0, 0);
        ResetText.Visibility = meter.Reset is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(ResetText, meter.ResetExact);
        StateText.Text = meter.Status;
        Status.Visibility = showStatus && !beside ? Visibility.Visible : Visibility.Collapsed;
        VisualStateManager.GoToState(this, meter.Lead && meter.State == MetricState.Fresh
            ? "Leading" : QuotaCard.VisualStateFor(meter.State), false);
        AutomationProperties.SetName(this, meter.AccessibleName);
    }

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs args) => DrawTrend();

    private void DrawTrend()
    {
        double width = Plot.ActualWidth - 2, height = Plot.ActualHeight - 2;
        var drawn = _trend is { Samples.Count: > 1 } && width > 0 && height > 0;
        // Keep the room but not the baseline: an empty chart would look like zero.
        Trend.Opacity = drawn ? 1 : 0;
        if (!drawn) return;
        Trace.Points = MetricSparkline.CreatePoints(_trend!, width, height);
        var area = MetricSparkline.CreatePoints(_trend!, width, height);
        area.Add(new Point(1 + width, 1 + height));
        area.Add(new Point(1, 1 + height));
        Area.Points = area;
    }
}
