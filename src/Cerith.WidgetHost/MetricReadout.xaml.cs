#nullable enable

using System;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class MetricReadout : UserControl
{
    private readonly MetricPresentationSpec _spec;
    private readonly MetricSparklineSequence? _trend;
    private MetricPresentationResult? _lastPresentation;
    private readonly bool _offerPreview;
    private Button? _previewButton;
    private ThresholdPreviewPane? _preview;
    internal event Action? PresentationChanged;

    internal MetricReadout(MetricPresentationSpec spec, bool separator = true, bool overview = false, bool offerPreview = false)
    {
        _spec = spec;
        _offerPreview = offerPreview;
        InitializeComponent();
        if (!separator) Separator.Visibility = Visibility.Collapsed;
        if (overview)
        {
            _trend = new(new MetricRangeSpec(spec, 0, 100), overview: true);
            Grid.SetRowSpan(Reading, 2);
            Grid.SetColumnSpan(Status, 1);
            ConfidenceText.Visibility = Visibility.Collapsed;
            ContentLayout.Padding = new Thickness(0, 15, 0, 16);
            ValueText.MinWidth = 76;
            ValueText.FontSize = 29;
            Loaded += (_, _) => DrawTrend();
        }
    }

    internal void Apply(MetricSubscription subscription)
    {
        if (_trend is not null && _trend.Apply(subscription.Descriptor, subscription.Snapshot) && IsLoaded)
            DrawTrend();
        // Equal formatted values can still be new observations. Do not skip them in a hold.
        _preview?.Apply(subscription.Descriptor, subscription.Snapshot);
        if (_offerPreview)
        {
            var supported = subscription.Descriptor?.Id == _spec.MetricId && ThresholdPreview.Supports(subscription.Descriptor);
            if (supported) _previewButton ??= AddPreviewButton();
            if (_previewButton is { } button && button.IsEnabled != supported) button.IsEnabled = supported;
        }
        var presentation = MetricPresentation.Create(_spec, subscription);
        var label = subscription.Descriptor?.DisplayName ?? _spec.MetricId.Value;
        if (_lastPresentation == presentation && LabelText.Text == label) return;
        _lastPresentation = presentation;
        LabelText.Text = label;
        // The unit is shown smaller beside the number; the accessible name keeps the full text.
        var unit = subscription.Descriptor?.Unit;
        var hasUnit = !string.IsNullOrEmpty(unit) && presentation.ValueText.EndsWith(" " + unit, StringComparison.Ordinal);
        ValueRun.Text = hasUnit ? presentation.ValueText[..^(unit!.Length + 1)] : presentation.ValueText;
        UnitRun.Text = hasUnit ? " " + unit : "";
        var showConfidence = subscription.Snapshot is { Value: not null } or { Confidence: not MetricConfidence.Unknown };
        StateText.Text = _trend is not null && showConfidence
            ? $"{presentation.StateText} · {presentation.ConfidenceText}" : presentation.StateText;
        ToolTipService.SetToolTip(StateText, subscription.Snapshot?.ErrorCode);
        if (_trend is null) ConfidenceText.Text = presentation.ConfidenceText;
        VisualStateManager.GoToState(this, presentation.State switch
        {
            MetricState.Fresh or MetricState.Unlimited => "Live",
            MetricState.Stale => "Stale",
            MetricState.Error => "Error",
            _ => "Off"
        }, false);
        AutomationProperties.SetName(this,
            $"{label}, {presentation.ValueText}, {presentation.StateText}, {presentation.ConfidenceText}");
        PresentationChanged?.Invoke();
    }

    private Button AddPreviewButton()
    {
        var host = new ContentControl();
        var flyout = new Flyout { Content = host };
        flyout.Opening += async (_, _) =>
        {
            var pane = new ThresholdPreviewPane(_spec.MetricId, LabelText.Text);
            host.Content = _preview = pane;
            await pane.LoadPresetsAsync(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        };
        flyout.Closed += (_, _) =>
        {
            _preview?.Stop();
            _preview = null;
            host.Content = null;
        };
        var button = new Button
        {
            Content = "Preview threshold", Flyout = flyout, FontSize = 12, Margin = new Thickness(0, 4, 0, 0)
        };
        AutomationProperties.SetName(button, $"Preview threshold for {_spec.MetricId.Value}");
        Grid.SetRow(button, ContentLayout.RowDefinitions.Count);
        Grid.SetColumnSpan(button, 2);
        ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ContentLayout.Children.Add(button);
        return button;
    }

    private void DrawTrend()
    {
        if (_trend is null || _trend.Samples.Count < 2)
        {
            Trend.Visibility = Visibility.Collapsed;
            return;
        }
        Trace.Points = MetricSparkline.CreatePoints(_trend, Trend.Width - 2, Trend.Height - 2);
        Trend.Visibility = Visibility.Visible;
    }
}
