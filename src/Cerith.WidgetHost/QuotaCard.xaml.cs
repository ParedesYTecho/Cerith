#nullable enable
using System;
using System.Linq;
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
    internal bool HasTrend => _shown?.Meters.Any(meter => meter.Trend is not null) == true;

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
        Icon.Glyph = card.Glyph;
        StateText.Text = card.Status ?? "";
        Status.Visibility = card.Status is null ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, VisualStateFor(card.State), false);
        // A measured game is what the person is looking at, so its card stands out.
        var lead = card.Meters is [{ Lead: true }, ..];
        VisualStateManager.GoToState(this, lead ? "Playing" : card.Area.ToString(), false);

        // The reading a card is about takes the left half; up to three of the others stand beside it.
        int count = card.Meters.Length, columns = count > 1 ? 2 : 1, beside = lead ? Math.Min(3, count - 1) : 0;
        int rows = beside + (count - (lead ? beside + 1 : 0) + columns - 1) / columns;
        Meters.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        while (Meters.Children.Count > count) Meters.Children.RemoveAt(count);
        while (Meters.Children.Count < count) Meters.Children.Add(new QuotaMeter());
        if (Meters.ColumnDefinitions.Count != columns)
        {
            Meters.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++) Meters.ColumnDefinitions.Add(new());
        }
        Meters.RowSpacing = lead ? 4 : 8;
        while (Meters.RowDefinitions.Count < rows) Meters.RowDefinitions.Add(new());
        while (Meters.RowDefinitions.Count > rows) Meters.RowDefinitions.RemoveAt(rows);
        foreach (var row in Meters.RowDefinitions) row.Height = GridLength.Auto;
        for (int i = 0; i < count; i++)
        {
            var meter = (QuotaMeter)Meters.Children[i];
            var below = lead ? i - beside - 1 : i;
            Grid.SetRow(meter, below >= 0 ? beside + below / columns : Math.Max(0, i - 1));
            Grid.SetColumn(meter, below >= 0 ? below % columns : i == 0 ? 0 : 1);
            Grid.SetRowSpan(meter, lead && i == 0 ? Math.Max(1, beside) : 1);
            // Recent lines take the height a card has to spare.
            var line = card.Meters[i].Trend is not null;
            if (line) Meters.RowDefinitions[Grid.GetRow(meter)].Height = new(1, GridUnitType.Star);
            meter.VerticalAlignment = line ? VerticalAlignment.Stretch : lead && i == 0 ? VerticalAlignment.Center : VerticalAlignment.Top;
            meter.Apply(card.Meters[i], card.Area, showStatus: card.Meters[i].Status != card.Status);
        }
    }
}
