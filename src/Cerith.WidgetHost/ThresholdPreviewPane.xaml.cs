#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class ThresholdPreviewPane : UserControl
{
    private static TimeOnly Slot(int index) => new(index / 2, index % 2 * 30);
    private static readonly string[] Times = Enumerable.Range(0, 48)
        .Select(index => Slot(index).ToString("HH:mm", CultureInfo.InvariantCulture)).ToArray();
    private readonly MetricId _id;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private ThresholdPreview? _preview;
    private bool _stopped;

    internal ThresholdPreviewPane(MetricId id, string label)
    {
        InitializeComponent();
        _id = id;
        Title.Text = label;
        QuietStart.ItemsSource = QuietEnd.ItemsSource = Times;
        QuietStart.SelectedIndex = 22 * 2;
        QuietEnd.SelectedIndex = 7 * 2;
        Quiet.Checked += (_, _) => Reset();
        Quiet.Unchecked += (_, _) => Reset();
        QuietStart.SelectionChanged += (_, _) => Reset();
        QuietEnd.SelectionChanged += (_, _) => Reset();
        Level.ValueChanged += (_, _) => Reset();
        Reset();
        _expiry.Tick += CheckAge;
        Unloaded += (_, _) => Stop();
    }

    private void Reset()
    {
        if (_stopped) return;
        _expiry.Stop();
        int threshold = (int)Level.Value;
        Level.Header = $"At least {threshold}%";
        Rule.Text = $"Hold for {ThresholdPreview.HoldSeconds} s. Clear at {threshold - ThresholdPreview.ClearPoints}% or below. " +
            $"Wait {ThresholdPreview.CooldownSeconds} s between matches.";
        bool enabled = Quiet.IsChecked == true;
        QuietRange.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        ThresholdPreview.QuietHours? quiet = null;
        if (enabled)
        {
            int start = QuietStart.SelectedIndex, end = QuietEnd.SelectedIndex;
            if (start < 0 || end < 0 || start == end)
            {
                _preview = null;
                Result.Text = "Choose different start and end times.";
                return;
            }
            quiet = new(Slot(start), Slot(end), TimeZoneInfo.Local);
        }
        _preview = new(_id, threshold, quiet);
        Result.Text = "Waiting for a new reading.";
    }

    internal void Apply(MetricDescriptor? descriptor, MetricSnapshot? sample)
    {
        if (_preview is null) return;
        var text = _preview.Observe(descriptor, sample, DateTimeOffset.UtcNow, _clock.Elapsed);
        if (Result.Text != text) Result.Text = text;
        if (!_preview.HasEvidence) _expiry.Stop();
        else if (!_expiry.IsEnabled) _expiry.Start();
    }

    private void CheckAge(object? sender, object args)
    {
        var now = DateTimeOffset.UtcNow;
        if (_preview is not { } preview || !preview.Expire(now, _clock.Elapsed)) return;
        Result.Text = preview.IsQuiet(now) ? "Quiet hours. Hold reset." : "No recent reading. Hold reset.";
        _expiry.Stop();
    }

    internal void Stop()
    {
        _stopped = true;
        _expiry.Stop();
        _expiry.Tick -= CheckAge;
        _preview = null;
    }
}
