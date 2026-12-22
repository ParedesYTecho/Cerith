#nullable enable

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Cerith.WidgetHost;

public sealed partial class QuotaPreviewPane : UserControl
{
    private CancellationTokenSource? _page;
    private bool _dismissed;

    public QuotaPreviewPane() => InitializeComponent();

    internal async Task ShowAsync(ImmutableArray<QuotaPreset> presets, string pipe, Func<bool> confirmed,
        CancellationToken stop, MetricSubscription[]? layout = null, int selected = 0)
    {
        _dismissed = false;
        Picker.ItemsSource = presets.Select(p => p.Label).ToArray();
        Picker.SelectedIndex = selected;
        Picker.IsEnabled = presets.Length > 1;
        Scroll.Focus(FocusState.Programmatic);
        try
        {
            while (!_dismissed && !stop.IsCancellationRequested && Picker.SelectedIndex >= 0)
            {
                var preset = presets[Picker.SelectedIndex];
                using var page = CancellationTokenSource.CreateLinkedTokenSource(stop);
                _page = page;
                Scroll.ChangeView(null, 0, null, true);
                var antigravity = preset.Grant == "antigravity-callback";
                Hint.Text = antigravity ? AntigravityPreview.Setup : ManualQuota.IsCallbackGrant(preset.Grant)
                    ? "Press Refresh on the Claude Code card in AI, or set up the optional status line in Sources. Needs Claude Code 2.1.273 or later."
                    : "Temporary preview. Your widget layout stays unchanged.";
                Waiting.Text = antigravity ? AntigravityPreview.Waiting : "Waiting for readings.";
                Waiting.Visibility = Visibility.Visible;
                var rows = preset.Composition.Rows.Select((r, i) =>
                    new MetricReadout(new(new MetricId(r.Id), r.Format,
                        preset.IsResetRow(i) ? MetricPresentationStyle.QuotaReset : MetricPresentationStyle.Default))
                    { Visibility = Visibility.Collapsed }).ToArray();
                foreach (var row in rows) Readings.Children.Add(row);
                try
                {
                    if (!await preset.WatchAsync(pipe, confirmed, Render, page.Token, layout)) return;
                }
                finally
                {
                    _page = null;
                    Readings.Children.Clear();
                }

                void Render(MetricSubscription[] readings)
                {
                    AntigravityPreview? callback = antigravity ? AntigravityPreview.From(preset,
                        i => readings[i].Descriptor, i => readings[i].Snapshot) : null;
                    var visible = callback?.Rows ?? preset.VisibleRows(i => readings[i].Snapshot?.Value is not null);
                    bool any = false;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var reading = readings[i];
                        // Do not display a raw ID in lieu of an as-yet-unregistered descriptor.
                        var show = visible.Contains(i) && preset.CanDisplay(i, reading.Descriptor);
                        if (show) rows[i].Apply(reading);
                        rows[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                        any |= show;
                    }
                    if (callback?.Notice is { } notice) Waiting.Text = notice;
                    Waiting.Visibility = callback?.Notice is not null || !any ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }
        finally
        {
            _page = null;
            Readings.Children.Clear();
            Picker.ItemsSource = null;
        }
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_page is null) return;
        // Never show the previous source's values under a new selection while its pipe drains.
        Readings.Children.Clear();
        Waiting.Text = "Waiting for readings.";
        Waiting.Visibility = Visibility.Visible;
        _page.Cancel();
    }

    private void OnBack(object sender, RoutedEventArgs args) => Dismiss();

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != VirtualKey.Escape || Picker.IsDropDownOpen) return;
        args.Handled = true;
        Dismiss();
    }

    internal void Dismiss()
    {
        _dismissed = true;
        Readings.Children.Clear();
        _page?.Cancel();
    }
}
