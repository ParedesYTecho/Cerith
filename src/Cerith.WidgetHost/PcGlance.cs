#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Cerith.Core;

namespace Cerith.WidgetHost;

/// <summary>The Gaming overview: the layout's rows, grouped into one card per part of the PC.</summary>
internal static class PcGlance
{
    private const string GameName = "game.session.application";

    // Cards follow the first row of each part and meters keep the order of the layout.
    // Only a running game changes that: its card goes first until it ends.
    internal static ImmutableArray<GlanceCard> Create(IEnumerable<CompositionRow> rows, IReadOnlySet<string> enabled,
        Func<string, MetricDescriptor?> descriptor, Func<string, MetricSnapshot?> snapshot,
        Func<string, MetricSparklineSequence?> trend, DateTimeOffset now)
    {
        return rows.DistinctBy(r => r.Id, StringComparer.Ordinal).GroupBy(r => Part(r.Id), StringComparer.Ordinal)
            .Select(part => (Part: part.Key, Card: Card(part.Key, part.ToArray())))
            .OrderBy(c => c.Part == "game" && (!c.Card.Meters.IsEmpty || Running() is not null) ? 0 : 1)
            .Select(c => c.Card).ToImmutableArray();

        string? Running() => snapshot(GameName) is { State: MetricState.Fresh, Value: { Kind: MetricValueKind.String } name } &&
            Path.GetFileNameWithoutExtension(name.AsString()) is { Length: > 0 } game ? game : null;

        GlanceCard Card(string part, CompositionRow[] own)
        {
            var title = part == "game" && Running() is { } game ? game : Title(part);
            if (Source(part) is { } source && !enabled.Contains(source)) return GlanceCard.Waiting(title, "Off in Sources");
            var meters = new List<GlanceMeter>();
            foreach (var row in own)
            {
                // The game's name is the title, and a total belongs beside the amount used of it.
                if (row.Id == GameName || own.Any(r => TotalOf(r.Id) == row.Id) ||
                    descriptor(row.Id) is not { } about || snapshot(row.Id) is not { } reading) continue;
                var percent = about.Unit == "%" ? Number(reading) : null;
                string? caption = null;
                if (TotalOf(row.Id) is { } id && own.Any(r => r.Id == id) && descriptor(id) is { } whole &&
                    snapshot(id) is { State: MetricState.Fresh, Value: not null } total && reading.State == MetricState.Fresh)
                {
                    caption = "of " + MetricPresentation.Create(new(whole.Id, row.Format), whole, total).ValueText;
                    // The bar only draws the two reported amounts against each other; it states no new number.
                    percent = Number(reading) / Number(total) * 100;
                }
                var traced = MetricSparklineSequence.Traces(about) ? trend(row.Id) : null;
                meters.Add(GlanceCard.Meter(title, MetricLabels.PcMeter(row.Id, about.DisplayName), row.Format, about, reading, now,
                    percent is >= 0 and <= 100 ? percent : null, caption is null ? null : (caption, null, false)) with
                    { Trend = traced, TrendAt = traced is { Samples: [.., var last] } ? last.Time : null });
            }
            var card = GlanceCard.From(title, meters);
            return part == "game" && card is { Meters.IsEmpty: true, State: MetricState.Stopped }
                ? GlanceCard.Waiting(title, "No game running") : card;
        }
    }

    private static string? TotalOf(string id) =>
        id.EndsWith(".used.bytes", StringComparison.Ordinal) ? id[..^".used.bytes".Length] + ".total.bytes" : null;

    private static double? Number(MetricSnapshot reading) => reading.Value switch
    {
        { Kind: MetricValueKind.Double } value => value.AsDouble(),
        { Kind: MetricValueKind.Int64 } value => value.AsInt64(),
        _ => null
    };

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
