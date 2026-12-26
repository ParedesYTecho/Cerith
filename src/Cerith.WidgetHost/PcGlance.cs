#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Cerith.Core;

namespace Cerith.WidgetHost;

/// <summary>What the widget holds for one metric of the layout.</summary>
internal readonly record struct PcReading(MetricDescriptor? Descriptor, MetricSnapshot? Snapshot,
    MetricConnectionState Connection, MetricSparklineSequence? Trend = null);

/// <summary>The Gaming overview: the layout's rows, grouped into one card per part of the PC.</summary>
internal static class PcGlance
{
    private const string GameName = "game.session.application";

    // Cards follow the first row of each part and meters keep the order of the layout.
    // Only a running game changes that: its card goes first until it ends.
    internal static ImmutableArray<GlanceCard> Create(IEnumerable<CompositionRow> rows, IReadOnlySet<string> enabled,
        Func<string, PcReading> read, DateTimeOffset now)
    {
        var all = rows.DistinctBy(r => r.Id, StringComparer.Ordinal).ToArray();
        var game = read(GameName).Snapshot is { State: MetricState.Fresh, Value: { Kind: MetricValueKind.String } name } &&
            name.AsString() is { Length: > 0 } running ? running : null;
        return all.GroupBy(r => Part(r.Id), StringComparer.Ordinal).Select(part => (Part: part.Key, Card: Card(part.Key, part.ToArray())))
            .OrderBy(c => c.Part == "game" && (!c.Card.Meters.IsEmpty || game is not null) ? 0 : 1)
            .Select(c => c.Card with
                { Area = c.Part == "game" ? CardArea.Game : CardArea.Hardware, Glyph = Glyph(c.Part) }).ToImmutableArray();

        GlanceCard Card(string part, CompositionRow[] own)
        {
            var title = part == "game" && game is not null ? game : Adapter(own) ?? Title(part);
            var source = Source(part);
            if (source is not null && !enabled.Contains(source)) return GlanceCard.Waiting(title, "Off in Sources");
            // A source announces all its metrics together, so once one is known the unknown ones are not coming.
            var announced = source is not null && all.Any(r => Source(Part(r.Id)) == source && read(r.Id).Descriptor is not null);
            var meters = new List<GlanceMeter>();
            foreach (var row in Readings(own))
                meters.Add(read(row.Id) is { Descriptor: { } about, Snapshot: { } reading } held
                    ? Meter(title, row, about, reading, held.Trend) : Missing(title, row.Id, read(row.Id), announced));
            if (part == "game" && own.Any(r => read(r.Id).Snapshot?.State == MetricState.Stopped) &&
                meters.All(m => m.State is not (MetricState.Fresh or MetricState.Stale)))
                return GlanceCard.Waiting(title, "No full-screen game");
            if (part == "game" && meters.Count > 1) meters[0] = meters[0] with { Lead = true };
            // Keep the game in place between frame batches while the application is still detected.
            return GlanceCard.From(title, meters, keepEmpty: part == "game" && game is not null);
        }

        // "Ethernet download" is a reading of the adapter that Windows calls Ethernet.
        string? Adapter(CompositionRow[] own) =>
            own.Where(r => r.Id.StartsWith("network.", StringComparison.Ordinal)).Select(r => read(r.Id).Descriptor?.DisplayName)
                .FirstOrDefault(n => n is not null) is { } name && name.LastIndexOf(' ') is > 0 and var end ? name[..end] : null;

        GlanceMeter Meter(string title, CompositionRow row, MetricDescriptor about, MetricSnapshot reading, MetricSparklineSequence? trend)
        {
            var percent = about.Unit == "%" ? MetricPresentation.Number(reading) : null;
            string? caption = null;
            if (TotalOf(row.Id) is { } id && all.Any(r => r.Id == id) && read(id) is
                { Descriptor: { } whole, Snapshot: { State: MetricState.Fresh, Value: not null } total } &&
                whole.Unit == about.Unit && reading.State == MetricState.Fresh)
            {
                caption = "of " + MetricPresentation.Create(new(whole.Id, row.Format), whole, total).ValueText;
                // The bar only draws the two reported amounts against each other; it states no new number.
                percent = MetricPresentation.Number(reading) / MetricPresentation.Number(total) * 100;
            }
            // RAM keeps its own reported percentage; the two amounts only say what it stands for.
            if (row.Id == "ram.usage" && reading.State == MetricState.Fresh &&
                Amount("ram.used.bytes") is { } used && Amount("ram.total.bytes") is { } installed)
                caption = $"{(used.EndsWith(" GB", StringComparison.Ordinal) && installed.EndsWith(" GB", StringComparison.Ordinal) ? used[..^3] : used)} of {installed}";
            var traced = MetricSparklineSequence.Traces(about) ? trend : null;
            return GlanceCard.Meter(title, MetricLabels.PcMeter(row.Id, about.DisplayName), row.Format, about, reading, now,
                percent is >= 0 and <= 100 ? percent : null, caption is null ? null : (caption, null, false)) with
                { Trend = traced, TrendAt = traced is { Samples: [.., var last] } ? last.Time : null };
        }

        string? Amount(string id) => all.FirstOrDefault(r => r.Id == id) is { } row && read(id) is
            { Descriptor: { Unit: "B" } about, Snapshot: { State: MetricState.Fresh, Value: not null } reading }
            ? MetricPresentation.Create(new(about.Id, row.Format), about, reading).ValueText : null;
    }

    // A configured reading that has not arrived keeps its place and says why.
    private static GlanceMeter Missing(string title, string id, PcReading held, bool announced)
    {
        var status = held switch
        {
            { Connection: MetricConnectionState.Unavailable } => "Service not connected",
            { Connection: MetricConnectionState.Waiting, Descriptor: null } when announced => "Not reported by this PC",
            _ => "Waiting for readings"
        };
        var label = MetricLabels.PcMeter(id, held.Descriptor?.DisplayName ?? id);
        return new(label, "—", "", null, null, null, MetricState.Unavailable, status, $"{title}, {label}, {status}");
    }

    /// <summary>The rows that are readings of their own: the game's name is a title, a total belongs beside the amount used
    /// of it, and both amounts of RAM belong to its percentage.</summary>
    internal static ImmutableArray<CompositionRow> Readings(IReadOnlyCollection<CompositionRow> rows) =>
        rows.Where(row => row.Id != GameName && !rows.Any(r => TotalOf(r.Id) == row.Id) &&
            !(row.Id == "ram.used.bytes" && rows.Any(r => r.Id == "ram.usage") && rows.Any(r => r.Id == "ram.total.bytes"))).ToImmutableArray();

    private static string? TotalOf(string id) =>
        id.EndsWith(".used.bytes", StringComparison.Ordinal) ? id[..^".used.bytes".Length] + ".total.bytes" : null;

    private static string Part(string id)
    {
        var parts = id.Split('.');
        return parts[0] switch
        {
            "cpu" or "ram" or "system" => "pc",
            "gpu" or "storage" or "network" when parts.Length > 1 => parts[0] + "." + parts[1],
            "game" => "game",
            _ => "other"
        };
    }

    // The source that reports each part. A part Cerith does not know says nothing about its source.
    private static string? Source(string part) => part switch
    {
        "game" => "gaming",
        "other" => null,
        _ => "hardware"
    };

    private static string Glyph(string part) => part.Split('.')[0] switch
    {
        "pc" => "\uE977",
        "game" => "\uE7FC",
        "storage" => "\uEDA2",
        "network" => "\uE839",
        _ => "\uE950"
    };

    // The first graphics card needs no number; the others keep the one their source gives them.
    private static string Title(string part) => part.Split('.') switch
    {
        ["pc"] => "PC",
        ["game"] => "Game",
        ["gpu", "0"] => "GPU",
        ["gpu", var index] => "GPU " + index,
        ["storage", var index] => "Storage " + index,
        ["network", var index] => "Network " + index,
        _ => "Other"
    };
}
