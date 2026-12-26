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
    private Func<Task<string?>>? _read;
    private bool _refreshing;
    // Someone pressed the button and waits for the answer.
    private bool _pressed;
    private int _failures;
    private DateTimeOffset _asked;
    private DateTimeOffset? _newest;
    private bool _expired;
    private string? _progress;

    public QuotaCard() => InitializeComponent();

    /// <summary>Whether the card is read from afar, on the dashboard: larger numbers, and more room for its recent line.</summary>
    internal bool Large
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_shown is { } card) Draw(card);
        }
    }

    internal bool HasReadings => _shown is { Meters.IsEmpty: false };
    internal double? Left => _shown?.Left;
    internal bool HasTrend => _shown?.Meters.Any(meter => meter.Trend is not null) == true;

    // Reading runs the client once and returns what went wrong, or null.
    internal void AllowRefresh(string client, Func<Task<string?>> read)
    {
        _read = read;
        var hint = $"Asks your signed-in {client} for its limits now. Cerith also asks about every 30 minutes while AI is open and the display is on.";
        AutomationProperties.SetName(Refresh, $"Refresh {client}");
        AutomationProperties.SetHelpText(Refresh, hint);
        ToolTipService.SetToolTip(Refresh, hint);
        Refresh.Visibility = Visibility.Visible;
        Grid.SetColumnSpan(Status, 1);
    }

    private void OnRefresh(object sender, RoutedEventArgs args) => Ask(pressed: true);

    /// <summary>Asks the client again when its last answer is old. Only for a card on screen.</summary>
    internal void KeepCurrent(DateTimeOffset now)
    {
        if (ClientReading.IsDue(now, _asked, _newest, _failures, _expired)) Ask(pressed: false);
    }

    private async void Ask(bool pressed)
    {
        if (_read is null) return;
        _pressed = pressed || _refreshing && _pressed;
        if (_refreshing) return;
        // The button stays enabled so that it keeps the keyboard focus.
        _refreshing = true;
        var first = _asked == default;
        _asked = DateTimeOffset.UtcNow;
        Say(null);
        ShowProgress("Asking…");
        try
        {
            var problem = await _read();
            _failures = problem is null ? 0 : _failures + 1;
            ShowProgress(problem is null && !(_newest > _asked) ? "Reading received" : null);
            // One failure between answers is repeated in a moment. A client that never answered needs its explanation now.
            Say(_pressed || first || _failures > 1 ? problem : null);
        }
        finally { _refreshing = false; }
    }

    internal void Say(string? text)
    {
        if (RefreshText.Text == (text ?? "")) return;
        RefreshText.Text = text ?? "";
        RefreshText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        if (text is not null) Announce(RefreshText);
    }

    // Takes the place of the state, so the card keeps its height and the dashboard its scale.
    internal void ShowProgress(string? text)
    {
        if (_progress == text) return;
        _progress = text;
        ShowState();
        if (text is not null) Announce(StateText);
    }

    private void ShowState()
    {
        // A green dot is enough while all is well; every meter still says its state to a screen reader.
        var text = _progress ?? (_shown?.Status == nameof(MetricState.Fresh) ? "" : _shown?.Status ?? "");
        StateText.Text = text;
        Status.ColumnSpacing = text.Length == 0 ? 0 : 7;
        Status.Visibility = _progress is null && _shown?.Status is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // What Cerith does by itself must not interrupt a screen reader.
    private void Announce(TextBlock text)
    {
        if (_pressed && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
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
        (_newest, _expired) = (card.Newest, card.Expired);
        // A reading newer than the last question answers it, whatever the message said.
        if (!_refreshing && _newest > _asked)
        {
            Say(null);
            ShowProgress(null);
        }
        if (_shown?.Shows(card) == true) return;
        _shown = card;
        Draw(card);
    }

    private void Draw(GlanceCard card)
    {
        Title.Text = card.Title;
        Title.FontSize = Large ? 18 : 15;
        Icon.FontSize = Large ? 18 : 15;
        Icon.Glyph = card.Glyph;
        ShowState();
        VisualStateManager.GoToState(this, VisualStateFor(card.State), false);
        // A measured game is what the person is looking at, so its card stands out.
        var lead = card.Meters is [{ Lead: true }, ..];
        VisualStateManager.GoToState(this, lead ? "Playing" : card.Area.ToString(), false);

        // The reading a card is about takes the left half; up to three of the others stand beside it.
        // On the dashboard a recent line leads its card the same way.
        var leads = lead || Large && card.Meters is [{ Trend: not null }, { Trend: null }, ..];
        int count = card.Meters.Length, columns = count > 1 ? 2 : 1, beside = leads ? Math.Min(3, count - 1) : 0;
        int rows = beside + (count - (leads ? beside + 1 : 0) + columns - 1) / columns;
        Meters.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        while (Meters.Children.Count > count) Meters.Children.RemoveAt(count);
        while (Meters.Children.Count < count) Meters.Children.Add(new QuotaMeter());
        if (Meters.ColumnDefinitions.Count != columns)
        {
            Meters.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++) Meters.ColumnDefinitions.Add(new());
        }
        Meters.RowSpacing = lead ? Large ? 10 : 5 : 10;
        Meters.Margin = new(0, Large ? 14 : 8, 0, 0);
        while (Meters.RowDefinitions.Count < rows) Meters.RowDefinitions.Add(new());
        while (Meters.RowDefinitions.Count > rows) Meters.RowDefinitions.RemoveAt(rows);
        foreach (var row in Meters.RowDefinitions) row.Height = GridLength.Auto;
        for (int i = 0; i < count; i++)
        {
            var meter = (QuotaMeter)Meters.Children[i];
            var below = leads ? i - beside - 1 : i;
            Grid.SetRow(meter, below >= 0 ? beside + below / columns : Math.Max(0, i - 1));
            Grid.SetColumn(meter, below >= 0 ? below % columns : i == 0 ? 0 : 1);
            Grid.SetRowSpan(meter, leads && i == 0 ? Math.Max(1, beside) : 1);
            // Recent lines take the height a card has to spare, and the readings beside one spread over it.
            var line = card.Meters[i].Trend is not null;
            for (int row = Grid.GetRow(meter), end = row + Grid.GetRowSpan(meter); line && row < end; row++)
                Meters.RowDefinitions[row].Height = new(1, GridUnitType.Star);
            meter.VerticalAlignment = line ? VerticalAlignment.Stretch : lead && i == 0 || i > 1 && i < beside ? VerticalAlignment.Center
                : i > 1 && i == beside || !leads && Alike(i, i ^ 1) ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            meter.Apply(card.Meters[i], card.Area, showStatus: card.Meters[i].Status != card.Status, Size(card.Meters[i]));
        }

        // Two meters with the same lines under their names stay level when one of the names needs two lines.
        bool Alike(int a, int b) => b < count && card.Meters[a] is var one && card.Meters[b] is var other &&
            (one.Reset is null) == (other.Reset is null) && (one.Percent is null == other.Percent is null || one.Reset is not null) &&
            one.Status == card.Status && other.Status == card.Status;

        // From afar, the numbers a card is about come first, then the allowances, then the details around a larger number.
        double Size(GlanceMeter meter)
        {
            if (meter.Lead) return Large ? 76 : 56;
            if (!Large) return 18;
            return meter.Trend is not null ? 34 : beside > 0 ? 22 : 24;
        }
    }
}
