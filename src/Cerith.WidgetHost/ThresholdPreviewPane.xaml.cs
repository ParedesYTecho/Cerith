#nullable enable

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class ThresholdPreviewPane : UserControl
{
    private static readonly string[] Times = Enumerable.Range(0, 48)
        .Select(index => ThresholdPreset.Slot(index).ToString("HH:mm", CultureInfo.InvariantCulture)).ToArray();
    private readonly MetricId _id;
    private readonly Action<ThresholdPreset?> _configureAlert;
    private ThresholdPreset? _armed;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private ThresholdPreview? _preview;
    private ThresholdPresets? _presets;
    private bool _busy;
    private bool _stopped;
    private bool _updatingAlert;

    internal ThresholdPreviewPane(MetricId id, string label, ThresholdPreset? armed, Action<ThresholdPreset?> configureAlert)
    {
        InitializeComponent();
        _id = id;
        _configureAlert = configureAlert;
        _armed = armed;
        InAppAlert.IsChecked = armed is not null;
        InAppAlert.Checked += (_, _) => ToggleAlert();
        InAppAlert.Unchecked += (_, _) => ToggleAlert();
        Title.Text = label;
        QuietStart.ItemsSource = QuietEnd.ItemsSource = Times;
        QuietStart.SelectedIndex = 22 * 2;
        QuietEnd.SelectedIndex = 7 * 2;
        Quiet.Checked += (_, _) => Reset();
        Quiet.Unchecked += (_, _) => Reset();
        QuietStart.SelectionChanged += (_, _) => Reset();
        QuietEnd.SelectionChanged += (_, _) => Reset();
        Level.ValueChanged += (_, _) => Reset();
        SavePreset.Click += async (_, _) => await StoreAsync(Draft());
        ForgetPreset.Click += async (_, _) => await StoreAsync(null);
        Reset();
        _expiry.Tick += CheckAge;
        Unloaded += (_, _) => Stop();
    }

    private ThresholdPreset Draft() => Quiet.IsChecked == true
        ? new((int)Level.Value, QuietStart.SelectedIndex, QuietEnd.SelectedIndex)
        : new((int)Level.Value);

    internal async Task LoadPresetsAsync(string localAppData)
    {
        SetBusy(true);
        PresetInfo.Text = "Checking for a saved preset…";
        var saved = await Task.Run(() => ThresholdPresets.Load(localAppData));
        if (_stopped) return;
        _presets = saved;
        Restore();
    }

    private void Restore()
    {
        var preset = _presets?.Find(_id);
        Level.Value = preset?.Threshold ?? 80;
        QuietStart.SelectedIndex = preset?.From ?? 44;
        QuietEnd.SelectedIndex = preset?.Until ?? 14;
        Quiet.IsChecked = preset?.From is not null;
        SetBusy(false);
        Reset();
    }

    private async Task StoreAsync(ThresholdPreset? draft)
    {
        if (_stopped || _busy || _presets is not { } baseline || draft is { IsValid: false }) return;
        SetBusy(true);
        PresetInfo.Text = draft is null ? "Removing preset…" : "Saving preset…";
        try
        {
            var saved = await Task.Run(() => baseline.Save(_id, draft));
            if (_stopped) return;
            _presets = saved;
            if (draft is null) Restore();
            else
            {
                SetBusy(false);
                ShowPresetState(draft);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (_stopped) return;
            _presets = null;
            SetBusy(false);
            PresetInfo.Text = "Could not update preset. Reopen the preview to check.";
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Level.IsEnabled = Quiet.IsEnabled = QuietStart.IsEnabled = QuietEnd.IsEnabled = !busy;
        if (busy) SavePreset.IsEnabled = ForgetPreset.IsEnabled = false;
        ShowAlertState(Draft());
    }

    private void ShowPresetState(ThresholdPreset draft)
    {
        var saved = _presets?.Find(_id);
        SavePreset.IsEnabled = _presets is not null && draft.IsValid && saved != draft;
        ForgetPreset.IsEnabled = saved is not null;
        PresetInfo.Text = _presets is null ? "Preset storage unavailable. Preview still works."
            : saved is null ? "No saved preset for this metric."
            : saved == draft ? "Saved for this metric." : "Unsaved changes.";
    }

    private void ToggleAlert()
    {
        if (_stopped || _updatingAlert) return;
        var draft = Draft();
        var next = InAppAlert.IsChecked == true ? draft : null;
        if (_busy || next is { IsValid: false })
        {
            _updatingAlert = true;
            InAppAlert.IsChecked = _armed is not null;
            _updatingAlert = false;
            return;
        }
        _configureAlert(next);
        _armed = next;
        ShowAlertState(draft);
    }

    private void ShowAlertState(ThresholdPreset draft)
    {
        InAppAlert.IsEnabled = !_busy && (_armed is not null || draft.IsValid);
        AlertInfo.Text = _armed is { } active
            ? $"On at {active.Threshold}%. " +
              (active.From is int from && active.Until is int until ? $"Quiet {Times[from]}–{Times[until]} local. " : "") +
              "Closing this preview keeps it on for the session. Switch off and enable again to apply edits."
            : "Off. A match appears on this row, without a popup or sound.";
    }

    private void Reset()
    {
        if (_stopped || _busy) return;
        _expiry.Stop();
        var draft = Draft();
        ShowPresetState(draft);
        ShowAlertState(draft);
        int threshold = draft.Threshold;
        Level.Header = $"At least {threshold}%";
        Rule.Text = $"Hold for {ThresholdPreview.HoldSeconds} s. Clear at {threshold - ThresholdPreview.ClearPoints}% or below. " +
            $"Wait {ThresholdPreview.CooldownSeconds} s between matches.";
        QuietRange.Visibility = draft.From is not null ? Visibility.Visible : Visibility.Collapsed;
        if (!draft.IsValid)
        {
            _preview = null;
            Result.Text = "Choose different start and end times.";
            return;
        }
        _preview = draft.Start(_id);
        Result.Text = "Waiting for a new reading.";
    }

    internal void Apply(MetricDescriptor? descriptor, MetricSnapshot? sample)
    {
        if (_preview is null || (_busy && _presets is null)) return;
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
