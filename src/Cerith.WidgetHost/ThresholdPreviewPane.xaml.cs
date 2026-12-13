#nullable enable

using System;
using System.Diagnostics;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class ThresholdPreviewPane : UserControl
{
    private readonly MetricId _id;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private ThresholdPreview? _preview;

    internal ThresholdPreviewPane(MetricId id, string label)
    {
        InitializeComponent();
        _id = id;
        Title.Text = label;
        Level.ValueChanged += (_, _) => Reset();
        Reset();
        _expiry.Tick += CheckAge;
        Unloaded += (_, _) => Stop();
    }

    private void Reset()
    {
        _expiry.Stop();
        int threshold = (int)Level.Value;
        Level.Header = $"At least {threshold}%";
        Rule.Text = $"Hold for {ThresholdPreview.HoldSeconds} s. Clear at {threshold - ThresholdPreview.ClearPoints}% or below. " +
            $"Wait {ThresholdPreview.CooldownSeconds} s between matches.";
        Result.Text = "Waiting for a new reading.";
        _preview = new(_id, threshold);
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
        if (_preview?.Expire(DateTimeOffset.UtcNow, _clock.Elapsed) != true) return;
        Result.Text = "No recent reading. Hold reset.";
        _expiry.Stop();
    }

    internal void Stop()
    {
        _expiry.Stop();
        _expiry.Tick -= CheckAge;
        _preview = null;
    }
}
