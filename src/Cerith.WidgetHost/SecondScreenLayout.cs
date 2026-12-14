#nullable enable
using System;

namespace Cerith.WidgetHost;

// Widths are logical pixels in the actual pane, after title bar, warnings and footer.
// Only width is constrained. Wrapped text and larger system fonts can always add rows.
internal readonly record struct SecondScreenLayout(
    bool Beside, double PrimaryWidth, double PrimarySize, int Columns, double OtherWidth, double OtherSize,
    bool ShowLeadTrace)
{
    internal const double Gap = 24;
    internal double ShelfWidth => Columns == 0 ? 0 : Columns * OtherWidth + (Columns - 1) * Gap;
    internal double Width => Beside ? PrimaryWidth + Gap + ShelfWidth : Math.Max(PrimaryWidth, ShelfWidth);

    internal static SecondScreenLayout Measure(double width, double height, int count)
    {
        // Leave the overlay scrollbar and keyboard focus rings out of the text area.
        var usable = Math.Max(0, Math.Floor(width) - 24);
        bool beside = count > 1 && usable >= 680 && usable > height;
        var primary = Math.Min(820, beside ? Math.Floor(usable * (count > 5 ? .40 : .48)) : usable);
        var remaining = beside ? usable - primary - Gap : usable;
        int columns = Math.Min(count - 1, Math.Clamp((int)((remaining + Gap) / (264 + Gap)), 1, 3));
        if (count <= 4 && height >= (count - 1) * 156 + (beside ? 0 : 280)) columns = Math.Min(columns, 1);
        var other = columns switch
        {
            0 => 0,
            1 when !beside => primary,
            _ => Math.Min(560, Math.Floor((remaining + Gap) / columns) - Gap)
        };
        var rows = columns == 0 ? 1 : Math.Ceiling((count - 1d) / columns);
        var lead = Math.Clamp(Math.Floor(Math.Min(primary * .22, height * (beside || count == 1 ? .33 : .20))), 42, 172);
        var support = Math.Clamp(Math.Floor(Math.Min(other * .15, height * (beside ? .36 : .23) / rows)),
            26, Math.Min(78, lead * .72));
        return new(beside, primary, lead, columns, other, support, beside || count == 1 || height >= 320);
    }

    // Reserve room for common readings without resizing on ordinary digit changes.
    // Dates, very long units and exact balances can wrap at the legibility floor.
    internal static double ValueSize(double size, double width, string value, string unit) =>
        Math.Clamp(Math.Floor(width / (.66 * Math.Max(6, value.Length + unit.Length * .46))), 20, size);
}
