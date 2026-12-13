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
        CancellationToken stop)
    {
        _dismissed = false;
        Picker.ItemsSource = presets.Select(p => p.Label).ToArray();
        Picker.SelectedIndex = 0;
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
                Hint.Text = ManualQuota.IsCallbackGrant(preset.Grant)
                    ? "The CLI status line needs separate setup. This preview does not change your layout."
                    : "Temporary preview. Your widget layout stays unchanged.";
                Waiting.Visibility = Visibility.Visible;
                var rows = preset.Composition.Rows.Select(r =>
                    new MetricReadout(new(new MetricId(r.Id), r.Format)) { Visibility = Visibility.Collapsed }).ToArray();
                foreach (var row in rows) Readings.Children.Add(row);
                try
                {
                    if (!await preset.WatchAsync(pipe, confirmed, Render, page.Token)) return;
                }
                finally
                {
                    _page = null;
                    Readings.Children.Clear();
                }

                void Render(MetricSubscription[] readings)
                {
                    var visible = preset.VisibleRows(i => readings[i].Snapshot?.Value is not null);
                    bool any = false;
                    for (int i = 0; i < rows.Length; i++)
                    {
                        var reading = readings[i];
                        // Do not display a raw ID in lieu of an as-yet-unregistered descriptor.
                        var show = visible.Contains(i) && reading.Descriptor?.ValueKind is
                            MetricValueKind.Double or MetricValueKind.Decimal or MetricValueKind.Int64;
                        if (show) rows[i].Apply(reading);
                        rows[i].Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                        any |= show;
                    }
                    Waiting.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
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
