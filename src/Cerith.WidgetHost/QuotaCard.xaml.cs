#nullable enable
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class QuotaCard : UserControl
{
    private GlanceCard? _shown;

    public QuotaCard() => InitializeComponent();

    internal bool HasReadings => _shown is { Meters.IsEmpty: false };

    internal static string VisualStateFor(MetricState state) => state switch
    {
        MetricState.Fresh or MetricState.Unlimited => "Live",
        MetricState.Stale => "Stale",
        MetricState.Error => "Error",
        _ => "Off"
    };

    internal void Apply(GlanceCard card)
    {
        if (_shown?.Shows(card) == true) return;
        _shown = card;
        Title.Text = card.Title;
        StateText.Text = card.Status ?? "";
        Status.Visibility = card.Status is null ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, VisualStateFor(card.State), false);

        int count = card.Meters.Length, columns = count > 1 ? 2 : 1;
        Meters.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        while (Meters.Children.Count > count) Meters.Children.RemoveAt(count);
        while (Meters.Children.Count < count) Meters.Children.Add(new QuotaMeter());
        if (Meters.ColumnDefinitions.Count != columns)
        {
            Meters.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++) Meters.ColumnDefinitions.Add(new());
        }
        while (Meters.RowDefinitions.Count < (count + columns - 1) / columns)
            Meters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (int i = 0; i < count; i++)
        {
            var meter = (QuotaMeter)Meters.Children[i];
            Grid.SetRow(meter, i / columns);
            Grid.SetColumn(meter, i % columns);
            meter.Apply(card.Meters[i], showStatus: card.Status is null);
        }
    }
}
