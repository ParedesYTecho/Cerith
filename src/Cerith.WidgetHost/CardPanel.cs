#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Cerith.WidgetHost;

/// <summary>Draws the overview cards in as many columns as fit. Given a height, it also enlarges them to fill it.</summary>
public sealed partial class CardPanel : Panel
{
    private const double MaximumExtra = 72;

    private CardLayout _layout = new([], 0, 1);
    private double _room;

    internal double Zoom => _layout.Scale;

    /// <summary>The height to fill, or 0 to keep the size of the cards.</summary>
    internal void Fill(double room)
    {
        if (_room == room) return;
        _room = room;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        // Cards are only ever as tall or shorter at their final width, so what fits here also fits there.
        _layout = CardLayout.Fit(available.Width, _room, Heights(_room > 0 ? CardLayout.RoomyWidth : CardLayout.MinimumWidth));
        return new(available.Width, Math.Max(_room, CardLayout.Tallest(Heights(_layout.ColumnWidth), _layout.Columns) * _layout.Scale));

        double[] Heights(double width)
        {
            foreach (var card in Children) card.Measure(new(width, double.PositiveInfinity));
            return Children.Select(card => card.DesiredSize.Height).ToArray();
        }
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (width, scale) = (_layout.ColumnWidth, _layout.Scale);
        var columns = new List<(UIElement[] Cards, double Height, int Lines)>();
        foreach (var count in _layout.Columns)
        {
            var cards = Children.Skip(columns.Sum(column => column.Cards.Length)).Take(count).ToArray();
            columns.Add((cards, cards.Sum(card => card.DesiredSize.Height) + (count - 1) * CardLayout.Gap, cards.Count(HasLine)));
        }
        // Recent lines take the spare height of their column, so the columns end level.
        // If every column has one, they also use the room left below.
        var bottom = Math.Max(columns.Max(column => column.Height),
            Math.Min(_room / scale, columns.Min(column => column.Height + column.Lines * MaximumExtra)));
        // Enlarged cards stay centred when they do not need the whole width.
        var x = _room > 0 ? Math.Max(0, (final.Width - CardLayout.Width(columns.Count, width) * scale) / 2) : 0;
        foreach (var (cards, height, lines) in columns)
        {
            // On a dashboard, let shorter charts reach the shared bottom of the columns.
            var extra = lines > 0 ? (bottom - height) / lines : 0;
            if (_room == 0) extra = Math.Min(MaximumExtra, extra);
            double y = 0;
            foreach (var card in cards)
            {
                var own = card.DesiredSize.Height + (HasLine(card) ? extra : 0);
                card.RenderTransform = scale == 1 ? null : new ScaleTransform { ScaleX = scale, ScaleY = scale };
                card.Arrange(new(x, y, width, own));
                y += (own + CardLayout.Gap) * scale;
            }
            x += (width + CardLayout.ColumnGap) * scale;
        }
        return final;

        static bool HasLine(UIElement card) => card is QuotaCard { HasTrend: true };
    }
}
