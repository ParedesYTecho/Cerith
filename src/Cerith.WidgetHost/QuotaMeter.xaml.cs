#nullable enable
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class QuotaMeter : UserControl
{
    public QuotaMeter() => InitializeComponent();

    internal void Apply(GlanceMeter meter, bool showStatus)
    {
        LabelText.Text = meter.Low ? meter.Label + " · low" : meter.Label;
        VisualStateManager.GoToState(this, meter.Low ? "Low" : "Enough", false);
        ValueRun.Text = meter.Value;
        UnitRun.Text = meter.Unit;
        // Without a reported percentage there is no bar: an empty one would look like zero.
        Bar.Visibility = meter.Percent is null ? Visibility.Collapsed : Visibility.Visible;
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
        StateText.Text = meter.Status;
        Status.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
        VisualStateManager.GoToState(this, QuotaCard.VisualStateFor(meter.State), false);
        AutomationProperties.SetName(this, meter.AccessibleName);
    }
}
