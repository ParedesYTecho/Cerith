#nullable enable

using System;
using System.Diagnostics;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public sealed partial class MetricReadout : UserControl
{
    private readonly MetricPresentationSpec _spec;
    private readonly MetricSparklineSequence? _trend;
    private MetricPresentationResult? _lastPresentation;
    private string? _fullName;
    private readonly bool _offerPreview;
    private bool _tightOverview;
    private Size _overviewRoom;
    private Button? _previewButton;
    private ThresholdPreviewPane? _preview;
    private ThresholdAlert? _alert;
    private Stopwatch? _alertClock;
    private TextBlock? _alertNotice;
    private TextBlock? _alertEvaluation;
    internal event Action? PresentationChanged;

    internal MetricReadout(MetricPresentationSpec spec, bool separator = true, bool overview = false, bool offerPreview = false)
    {
        _spec = spec;
        _offerPreview = offerPreview;
        InitializeComponent();
        if (!separator) Separator.Visibility = Visibility.Collapsed;
        if (spec.Style == MetricPresentationStyle.QuotaReset)
            ValueText.FontSize = 16; // Keep reported reset times secondary to quota values.
        if (overview)
        {
            _trend = new(new MetricRangeSpec(spec, 0, 100), overview: true);
            Grid.SetRowSpan(Reading, 2);
            Grid.SetColumnSpan(Status, 1);
            ConfidenceText.Visibility = Visibility.Collapsed;
            ContentLayout.Padding = new Thickness(14, 12, 14, 12);
            // Overview rows are cards; the gap between cards replaces the separator line.
            Separator.Visibility = Visibility.Collapsed;
            ReadoutRoot.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CerithCardBrush"];
            ReadoutRoot.BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CerithCardStrokeBrush"];
            ReadoutRoot.BorderThickness = new Thickness(1);
            ReadoutRoot.CornerRadius = new CornerRadius(8);
            Margin = new Thickness(0, 0, 0, 8);
            ValueText.MinWidth = 76;
            ValueText.FontSize = 28;
            ValueText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            Loaded += (_, _) => DrawTrend();
        }
    }

    // Keep an oversized row tight for this viewport instead of changing its rhythm on each sample.
    internal double MeasureOverview(Size room)
    {
        if (_tightOverview && room != _overviewRoom) SetTight(false);
        _overviewRoom = room;
        var limit = new Size(room.Width, double.PositiveInfinity);
        Measure(limit);
        if (!_tightOverview && DesiredSize.Height > room.Height)
        {
            SetTight(true);
            Measure(limit);
        }
        return DesiredSize.Height;

        void SetTight(bool tight)
        {
            _tightOverview = tight;
            ReadoutRoot.MinHeight = tight ? 48 : 64;
            ContentLayout.ColumnSpacing = tight ? 10 : 16;
            ContentLayout.Padding = tight ? new Thickness(12, 4, 12, 4) : new Thickness(14, 12, 14, 12);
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
            bool canOpen = supported || _alert?.Armed is not null;
            if (_previewButton is { } button && button.IsEnabled != canOpen) button.IsEnabled = canOpen;
            ApplyAlert(subscription);
        }
        var presentation = MetricPresentation.Create(_spec, subscription);
        var fullName = subscription.Descriptor?.DisplayName ?? _spec.MetricId.Value;
        var label = MetricLabels.For(_spec.MetricId, subscription.Descriptor?.DisplayName, subscription.Snapshot?.WindowDuration);
        if (_lastPresentation == presentation && LabelText.Text == label && _fullName == fullName) return;
        _fullName = fullName;
        _lastPresentation = presentation;
        LabelText.Text = label;
        // The unit is shown smaller beside the number; the accessible name keeps the full text.
        var unit = subscription.Descriptor?.Unit;
        var hasUnit = !string.IsNullOrEmpty(unit) && presentation.ValueText.EndsWith(" " + unit, StringComparison.Ordinal);
        ValueRun.Text = hasUnit ? presentation.ValueText[..^(unit!.Length + 1)] : presentation.ValueText;
        UnitRun.Text = hasUnit ? " " + unit : "";
        var showConfidence = subscription.Snapshot is { Value: not null } or { Confidence: not MetricConfidence.Unknown };
        // A measured reading is the norm; name the confidence only when it is something else.
        // The accessible name below always includes it.
        showConfidence &= presentation.ConfidenceText != nameof(MetricConfidence.Measured);
        StateText.Text = _trend is not null && showConfidence
            ? $"{presentation.StateText} · {presentation.ConfidenceText}" : presentation.StateText;
        ToolTipService.SetToolTip(StateText, subscription.Snapshot?.ErrorCode);
        if (_spec.Style == MetricPresentationStyle.QuotaReset)
            ToolTipService.SetToolTip(ValueText, presentation.ValueDetails);
        ShowQuotaBar(subscription.Descriptor, subscription.Snapshot);
        if (_trend is null) ConfidenceText.Text = presentation.ConfidenceText;
        VisualStateManager.GoToState(this, presentation.State switch
        {
            MetricState.Fresh or MetricState.Unlimited => "Live",
            MetricState.Stale => "Stale",
            MetricState.Error => "Error",
            _ => "Off"
        }, false);
        AutomationProperties.SetName(this,
            $"{fullName}, {presentation.ValueDetails ?? presentation.ValueText}, {presentation.StateText}, {presentation.ConfidenceText}");
        PresentationChanged?.Invoke();
    }

    // A bar only for an AI percentage the source actually reported; no value or an Error hides it.
    private void ShowQuotaBar(MetricDescriptor? descriptor, MetricSnapshot? snapshot)
    {
        var show = descriptor is { Unit: "%" } && _spec.MetricId.Value.StartsWith("ai.", StringComparison.Ordinal)
            && snapshot is { State: MetricState.Fresh or MetricState.Stale, Value: { Kind: MetricValueKind.Double } value }
            && value.AsDouble() is >= 0 and <= 100;
        QuotaBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var percent = snapshot!.Value!.Value.AsDouble();
        QuotaFilled.Width = new GridLength(percent, GridUnitType.Star);
        QuotaEmpty.Width = new GridLength(100 - percent, GridUnitType.Star);
    }

    // Keep the number next to the first line of a long label, before scrolling for its state.
    internal void AlignOverviewValue(bool overflowing)
    {
        var alignment = overflowing || _tightOverview ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (Reading.VerticalAlignment != alignment) Reading.VerticalAlignment = alignment;
    }

    private Button AddPreviewButton()
    {
        var host = new ContentControl();
        var flyout = new Flyout { Content = host };
        flyout.Opening += async (_, _) =>
        {
            var pane = new ThresholdPreviewPane(_spec.MetricId, LabelText.Text, _alert?.Armed, ConfigureAlert);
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
        AutomationProperties.SetHelpText(button, "Preview a threshold or set an alert for this session.");
        Grid.SetRow(button, ContentLayout.RowDefinitions.Count);
        Grid.SetColumnSpan(button, 2);
        ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ContentLayout.Children.Add(button);
        return button;
    }

    private void ConfigureAlert(ThresholdPreset? draft)
    {
        if (draft is null)
        {
            _alert = null;
            _alertClock = null;
            if (_alertNotice is { } notice && _alertEvaluation is { } evaluation)
            {
                notice.Visibility = evaluation.Visibility = Visibility.Collapsed;
                notice.Text = evaluation.Text = "";
            }
            return;
        }

        var alert = new ThresholdAlert(_spec.MetricId);
        alert.Configure(draft, DateTimeOffset.UtcNow);
        _alertClock = Stopwatch.StartNew();
        _alert = alert;
        if (_alertNotice is null || _alertEvaluation is null)
        {
            var caption = (Style)Application.Current.Resources["CerithCaptionTextStyle"];
            _alertNotice = new TextBlock { Style = caption, Margin = new Thickness(0, 4, 0, 0) };
            _alertEvaluation = new TextBlock { Style = caption };
            // Only a new match is a live announcement, not each second of a hold or cooldown.
            AutomationProperties.SetLiveSetting(_alertNotice, AutomationLiveSetting.Polite);
            AutomationProperties.SetLiveSetting(_alertEvaluation, AutomationLiveSetting.Off);
            var status = new StackPanel { Spacing = 2, Children = { _alertNotice, _alertEvaluation } };
            Grid.SetRow(status, ContentLayout.RowDefinitions.Count);
            Grid.SetColumnSpan(status, 2);
            ContentLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ContentLayout.Children.Add(status);
        }
        _alertNotice.Visibility = _alertEvaluation.Visibility = Visibility.Visible;
        _alertNotice.Text = $"Session alert on: {draft.Threshold}% threshold.";
        _alertEvaluation.Text = "Waiting for a new reading.";
    }

    private void ApplyAlert(MetricSubscription subscription)
    {
        if (_alert is not { Armed: { } armed } alert || _alertClock is not { } clock ||
            _alertNotice is not { } notice || _alertEvaluation is not { } evaluation) return;
        var previous = alert.LastEvaluation;
        var match = alert.Observe(subscription.Descriptor, subscription.Snapshot, DateTimeOffset.UtcNow, clock.Elapsed);
        if (alert.LastEvaluation is { } reason && reason != previous)
            evaluation.Text = $"Last check: {reason}";
        if (match is not DateTimeOffset matched) return;
        var text = $"Last session alert: {armed.Threshold}% threshold matched {matched.ToLocalTime():d MMM HH:mm:ss zzz}.";
        if (notice.Text == text) return;
        notice.Text = text;
        if (notice.IsLoaded && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged) &&
            FrameworkElementAutomationPeer.CreatePeerForElement(notice) is { } peer && !peer.IsOffscreen())
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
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
