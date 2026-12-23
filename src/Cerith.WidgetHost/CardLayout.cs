#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Cerith.WidgetHost;

/// <summary>Cards in columns. Each column holds consecutive cards, so they are still read in order.</summary>
internal sealed record CardLayout(IReadOnlyList<int> Columns, double ColumnWidth, double Scale)
{
    // The narrowest card still tested, and the width from which its lines no longer wrap.
    internal const double Gap = 8, ColumnGap = 12, MinimumWidth = 304, RoomyWidth = 360;
    // Beyond this the numbers stop gaining legibility and the cards look empty.
    private const double MaximumScale = 3;

    // Without a height, or when the cards cannot fit in it, they keep their own size and the pane scrolls.
    // With one they grow until they fill it: fewer and larger columns win over more and smaller ones.
    internal static CardLayout Fit(double width, double height, IReadOnlyList<double> heights, int split)
    {
        var most = Math.Clamp((int)((width + ColumnGap) / (MinimumWidth + ColumnGap)), 1, Math.Max(1, heights.Count));
        var (columns, scale) = (Divide(heights, most, split), 1d);
        for (var count = 1; height > 0 && count <= heights.Count && Width(count, RoomyWidth) <= width; count++)
        {
            var candidate = Divide(heights, count, split);
            var fits = Math.Min(width / Width(candidate.Count, RoomyWidth), height / Tallest(heights, candidate));
            // In steps, so a line that wraps does not resize everything by a hair.
            fits = Math.Floor(Math.Min(fits, MaximumScale) * 20) / 20;
            if (fits >= scale) (columns, scale) = (candidate, fits);
        }
        // Never wider than the space two columns need: a value must stay near its label.
        var own = (width / scale - (columns.Count - 1) * ColumnGap) / columns.Count;
        return new(columns, Math.Floor(Math.Min(own, Width(2, MinimumWidth))), scale);
    }

    internal static double Width(int columns, double each) => columns * each + (columns - 1) * ColumnGap;

    internal static double Tallest(IReadOnlyList<double> heights, IReadOnlyList<int> columns)
    {
        double tallest = 0;
        for (int column = 0, i = 0; column < columns.Count; column++)
        {
            double used = -Gap;
            for (var end = i + columns[column]; i < end; i++) used += heights[i] + Gap;
            tallest = Math.Max(tallest, used);
        }
        return tallest;
    }

    // How many cards each column takes so that the tallest is as short as possible.
    // Two or more columns never mix the cards before the split with those after it.
    private static List<int> Divide(IReadOnlyList<double> heights, int most, int split)
    {
        for (var limit = heights.Count == 0 ? 0 : heights.Max(); ; limit += 4)
        {
            var columns = new List<int> { 0 };
            double used = -Gap;
            for (var i = 0; i < heights.Count; i++)
            {
                if (columns[^1] > 0 && (used + Gap + heights[i] > limit || most > 1 && i == split))
                {
                    columns.Add(0);
                    used = -Gap;
                }
                columns[^1]++;
                used += heights[i] + Gap;
            }
            if (columns.Count <= most) return columns;
        }
    }
}
