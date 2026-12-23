#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Cerith.WidgetHost;

// Operate only on the editor's private list. A trial never edits the live layout or source grants.
internal sealed class CompositionTemplates(List<CompositionRow> rows)
{
    internal static MetricComposition Pc { get; } = new((CompositionRow[])[
        new(CompositionKind.Text, "cpu.total.usage", "0.0"),
        new(CompositionKind.Text, "ram.usage", "0.0"),
        MetricComposition.UptimeExample
    ]);

    internal static MetricComposition Gaming { get; } = new((CompositionRow[])[
        new(CompositionKind.Text, "game.fps.display.interval", "0.0"),
        new(CompositionKind.Text, "game.frametime.display.interval", "0.00"),
        new(CompositionKind.Text, "game.fps.display.p01", "0.0")
    ]);

    internal static MetricComposition FramePacing { get; } = new(Gaming.Rows.Insert(1,
        new(CompositionKind.Text, "game.frametime.display.interval.max", "0.00")));

    internal static MetricComposition DefaultGaming { get; } =
        new(MetricComposition.Default.Rows.Where(IsGaming));

    private static readonly CompositionRow Battery = new(CompositionKind.Text, "system.battery.charge", "0");
    private (MetricComposition Layout, int Selected)? _original;

    internal int? AddBattery()
    {
        var existing = rows.FindIndex(row => row.Id == Battery.Id);
        if (existing >= 0) return existing;
        if (rows.Count >= MetricComposition.MaximumRows) return null;
        rows.Add(Battery);
        return rows.Count - 1;
    }

    internal int? PreviewGaming(MetricComposition template, int selected)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(selected);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(selected, rows.Count);
        // Keep the content and relative order of every row in the other workspace.
        var firstGaming = Math.Max(0, rows.FindIndex(IsGaming));
        var preserved = rows.Where(row => !IsGaming(row)).ToList();
        if (preserved.Count + template.Rows.Length > MetricComposition.MaximumRows) return null;

        _original ??= (new MetricComposition(rows), selected);
        preserved.InsertRange(firstGaming, template.Rows);
        rows.Clear();
        rows.AddRange(preserved);
        return firstGaming;
    }

    private static bool IsGaming(CompositionRow row) =>
        WidgetWorkspaceProjection.ForMetric(row.Id) == WidgetWorkspace.Game;

    internal int? Restore()
    {
        if (_original is not { } draft) return null;
        Replace(draft.Layout);
        _original = null;
        return draft.Selected;
    }

    private void Replace(MetricComposition layout)
    {
        rows.Clear();
        rows.AddRange(layout.Rows);
    }
}
