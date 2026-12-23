#nullable enable
using System;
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
    private int _split;

    internal double Zoom => _layout.Scale;

    /// <summary>The height to fill, or 0 to keep the size of the cards, and the first card of the second group.</summary>
    internal void Arrange(double room, int split)
    {
        if (_room == room && _split == split) return;
        (_room, _split) = (room, split);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        // Cards are only ever as tall or shorter at their final width, so what fits here also fits there.
        _layout = CardLayout.Fit(available.Width, _room, Heights(_room > 0 ? CardLayout.RoomyWidth : CardLayout.MinimumWidth), _split);
        return new(available.Width, CardLayout.Tallest(Heights(_layout.ColumnWidth), _layout.Columns) * _layout.Scale);

        double[] Heights(double width)
        {
            foreach (var card in Children) card.Measure(new(width, double.PositiveInfinity));
            return Children.Select(card => card.DesiredSize.Height).ToArray();
        }
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (width, scale) = (_layout.ColumnWidth, _layout.Scale);
        // Enlarged cards stay centred when they do not need the whole width.
        var x = _room > 0 ? Math.Max(0, (final.Width - CardLayout.Width(_layout.Columns.Count, width) * scale) / 2) : 0;
        var tallest = CardLayout.Tallest(Children.Select(card => card.DesiredSize.Height).ToArray(), _layout.Columns);
        var i = 0;
        foreach (var count in _layout.Columns)
        {
            // A shorter column gives its spare height to its recent lines, so the columns end level.
            var column = Children.Skip(i).Take(count).ToArray();
            var spare = tallest - column.Sum(card => card.DesiredSize.Height) - (count - 1) * CardLayout.Gap;
            var extra = column.Count(Traced) is > 0 and var lines ? Math.Min(MaximumExtra, spare / lines) : 0;
            double y = 0;
            foreach (var card in column)
            {
                var height = card.DesiredSize.Height + (Traced(card) ? extra : 0);
                card.RenderTransform = scale == 1 ? null : new ScaleTransform { ScaleX = scale, ScaleY = scale };
                card.Arrange(new(x, y, width, height));
                y += (height + CardLayout.Gap) * scale;
            }
            i += count;
            x += (width + CardLayout.ColumnGap) * scale;
        }
        return final;

        static bool Traced(UIElement card) => card is QuotaCard { HasTrend: true };
    }
}
