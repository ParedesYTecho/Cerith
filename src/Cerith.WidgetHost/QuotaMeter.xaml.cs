#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public sealed partial class QuotaMeter : UserControl
{
    private MetricSparklineSequence? _trend;
    private (GlanceMeter Meter, CardArea Area, bool Status)? _shown;

    public QuotaMeter() => InitializeComponent();

    internal void Apply(GlanceMeter meter, CardArea area, bool showStatus)
    {
        // One reading of a card changes while the others stay; redraw only that one.
        if (_shown == (meter, area, showStatus)) return;
        _shown = (meter, area, showStatus);
        LabelText.Text = meter.Low ? meter.Label + " · low" : meter.Label;
        VisualStateManager.GoToState(this, meter.Low ? "Low" : area.ToString(), false);
        ValueRun.Text = meter.Value;
        ValueText.FontSize = meter.Lead ? 40 : 18;
        UnitRun.FontSize = meter.Lead ? 16 : 12;
        // The larger reading stands under its name instead of beside it.
        Grid.SetRow(ValueText, meter.Lead ? 1 : 0);
        Grid.SetColumn(ValueText, meter.Lead ? 0 : 1);
        Grid.SetColumnSpan(ValueText, meter.Lead ? 2 : 1);
        ValueText.HorizontalAlignment = meter.Lead ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        // A short reason fits beside the dash, so the row keeps its height when the first value arrives.
        var beside = showStatus && !GlanceCard.HasValue(meter.State) && meter.Status.Length < 15;
        UnitRun.Text = beside ? " " + meter.Status.ToLowerInvariant() : meter.Unit;
        // Without a reported percentage there is no bar: an empty one would look like zero.
        Bar.Visibility = meter.Percent is null || meter.Trend is not null ? Visibility.Collapsed : Visibility.Visible;
        _trend = meter.Trend;
        Trend.Visibility = _trend is null ? Visibility.Collapsed : Visibility.Visible;
        DrawTrend();
        if (meter.Percent is { } percent)
        {
            Filled.Width = new GridLength(percent, GridUnitType.Star);
            Empty.Width = new GridLength(100 - percent, GridUnitType.Star);
        }
        ResetText.Text = meter.Reset ?? "";
        // Keep reset lines level across a row when a count has no bar.
        ResetText.Margin = new Thickness(0, meter.Percent is null ? 11 : 4, 0, 0);
        ResetText.Visibility = meter.Reset is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(ResetText, meter.ResetExact);
        // A reset date is worth the emphasis; a total beside an amount is not.
        ResetText.Opacity = meter.ResetExact is null ? 0.7 : 1;
        StateText.Text = meter.Status;
        Status.Visibility = showStatus && !beside ? Visibility.Visible : Visibility.Collapsed;
        VisualStateManager.GoToState(this, QuotaCard.VisualStateFor(meter.State), false);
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
