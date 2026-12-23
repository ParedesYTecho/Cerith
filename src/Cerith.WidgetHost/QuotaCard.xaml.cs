#nullable enable
using System;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class QuotaCard : UserControl
{
    private GlanceCard? _shown;
    private bool _refreshing;
    private DateTimeOffset _asked;
    private DateTimeOffset? _newest;

    public QuotaCard() => InitializeComponent();

    internal bool HasReadings => _shown is { Meters.IsEmpty: false };

    // Each press reads the client once and returns what went wrong, or null. Nothing repeats it.
    internal void AllowRefresh(string client, Func<Task<string?>> read)
    {
        var hint = $"Runs your signed-in {client} once to ask for its limits. It contacts the provider with its own sign-in.";
        AutomationProperties.SetName(Refresh, $"Refresh {client}");
        AutomationProperties.SetHelpText(Refresh, hint);
        ToolTipService.SetToolTip(Refresh, hint);
        Refresh.Visibility = Visibility.Visible;
        Grid.SetColumnSpan(Status, 1);
        Refresh.Click += async (_, _) =>
        {
            if (_refreshing) return;
            // The button stays enabled so that it keeps the keyboard focus.
            _refreshing = true;
            _asked = DateTimeOffset.UtcNow;
            Say($"Asking {client}…");
            try { Say(await read() ?? (_newest > _asked ? null : "Reading received")); }
            finally { _refreshing = false; }
        };
    }

    internal void Say(string? text)
    {
        if (RefreshText.Text == (text ?? "")) return;
        RefreshText.Text = text ?? "";
        RefreshText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is not null && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(RefreshText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal static string VisualStateFor(MetricState state) => state switch
    {
        MetricState.Fresh or MetricState.Unlimited => "Live",
        MetricState.Stale => "Stale",
        MetricState.Error => "Error",
        _ => "Off"
    };

    internal void Apply(GlanceCard card)
    {
        _newest = card.Newest;
        // A reading newer than the last press answers it, whatever the message said.
        if (!_refreshing && _newest > _asked) Say(null);
        if (_shown?.Shows(card) == true) return;
        _shown = card;
        Title.Text = card.Title;
        StateText.Text = card.Status ?? "";
        Status.Visibility = card.Status is null ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, VisualStateFor(card.State), false);

        int count = card.Meters.Length, columns = count > 1 ? 2 : 1, rows = (count + columns - 1) / columns;
        Meters.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        while (Meters.Children.Count > count) Meters.Children.RemoveAt(count);
        while (Meters.Children.Count < count) Meters.Children.Add(new QuotaMeter());
        if (Meters.ColumnDefinitions.Count != columns)
        {
            Meters.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++) Meters.ColumnDefinitions.Add(new());
        }
        while (Meters.RowDefinitions.Count < rows) Meters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        while (Meters.RowDefinitions.Count > rows) Meters.RowDefinitions.RemoveAt(rows);
        for (int i = 0; i < count; i++)
        {
            var meter = (QuotaMeter)Meters.Children[i];
            Grid.SetRow(meter, i / columns);
            Grid.SetColumn(meter, i % columns);
            // Readings beside a larger one share its baseline.
            meter.VerticalAlignment = card.Meters[0].Lead && i < columns ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            meter.Apply(card.Meters[i], showStatus: card.Meters[i].Status != card.Status);
        }
    }
}
