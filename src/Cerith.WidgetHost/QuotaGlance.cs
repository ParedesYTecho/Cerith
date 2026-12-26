#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Cerith.Core;

namespace Cerith.WidgetHost;

/// <summary>What a card is about. Each area has its own colour and icon.</summary>
internal enum CardArea { Ai, Hardware, Game }

internal sealed record GlanceMeter(string Label, string Value, string Unit, double? Percent, string? Reset, string? ResetExact,
    MetricState State, string Status, string AccessibleName, bool Low = false)
{
    // The recent line of a percentage. The time of its last sample makes a longer line a different meter.
    internal MetricSparklineSequence? Trend { get; init; }
    internal DateTimeOffset? TrendAt { get; init; }
    // The reading a card is about: drawn larger than the ones around it.
    internal bool Lead { get; init; }
    // The share left of an allowance, only to order cards. What the source reports is never converted on screen.
    internal double? Left { get; init; }
}

// One enabled source as the AI overview shows it. Status is set when it applies to every meter.
internal sealed record GlanceCard(string Title, MetricState State, string? Status, ImmutableArray<GlanceMeter> Meters)
{
    internal DateTimeOffset? Newest { get; private init; }
    // An allowance was received from a client and is no longer valid, because of its age or because it was renewed.
    internal bool Expired { get; private init; }
    internal double? Left => Meters.Min(meter => meter.Left);
    internal CardArea Area { get; init; }
    internal string Glyph { get; init; } = "\uE99A";

    // At or below this share an allowance is about to run out. The bar and the label both say so.
    private const double LowPercent = 10;

    internal static GlanceCard Waiting(string title, string status = "Waiting for readings") =>
        new(title, MetricState.Unavailable, status, []);

    internal bool Shows(GlanceCard other) => Title == other.Title && Area == other.Area && State == other.State &&
        Status == other.Status && Meters.SequenceEqual(other.Meters);

    internal static GlanceCard Create(QuotaPreset page, Func<int, MetricDescriptor?> descriptor,
        Func<int, MetricSnapshot?> snapshot, DateTimeOffset now, TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        var callback = page.Grant == "antigravity-callback" ? AntigravityPreview.From(page, descriptor, snapshot)
            : (AntigravityPreview?)null;
        var rows = callback?.Rows ?? page.VisibleRows(i => snapshot(i)?.Value is not null);
        var meters = ImmutableArray.CreateBuilder<GlanceMeter>();
        DateTimeOffset? newest = null;
        foreach (var row in rows)
        {
            // A registered descriptor is needed for the unit; until it arrives the source is still waiting.
            if (page.IsResetRow(row) || !page.CanDisplay(row, descriptor(row)) || snapshot(row) is not { } reading) continue;
            var reset = ResetFor(row) is { } date && page.CanDisplay(date, descriptor(date)) && snapshot(date) is { } reported
                ? Reset(descriptor(date), reported) : null;
            // What was left before a reset says nothing about now.
            var renewed = reset?.At is { } at && at <= now && reading.ObservedAt < at;
            var about = descriptor(row)!;
            meters.Add(Meter(page.Label, MetricLabels.Meter(about.Id, about.DisplayName, reading.WindowDuration),
                about.Unit == "%" ? "0" : "0.##", about, reading, now, MetricPresentation.ReportedPercent(about, reading),
                reset?.Caption, timeZone, culture, renewed));
            if (reading.Value is not null && !(reading.ObservedAt <= newest)) newest = reading.ObservedAt;
        }
        if (!ManualQuota.IsCallbackGrant(page.Grant)) return From(page.Label, meters) with { Newest = newest };
        var codes = Enumerable.Range(0, page.Composition.Rows.Length).Select(i => snapshot(i)?.ErrorCode).ToArray();
        var expired = codes.Contains("callback_expired");
        return (meters.Count > 0 ? From(page.Label, meters)
            : Waiting(page.Label, codes.Contains("callback_invalid") ? "The last update was not valid"
                : codes.Contains("callback_revoked") ? "Disabled" : expired ? "Reading expired" : "No reading yet")) with
            { Newest = newest, Expired = expired };

        // Only the date the source reports for this same allowance; never another window's.
        int? ResetFor(int row)
        {
            var id = page.Composition.Rows[row].Id;
            var prefix = id[..(id.LastIndexOf('.') + 1)] + "reset";
            for (int i = 0; i < page.Composition.Rows.Length; i++)
                if (page.IsResetRow(i) && page.Composition.Rows[i].Id is var other && (other == prefix || other == prefix + "_at"))
                    return i;
            return null;
        }

        ((string Text, string? Exact, bool Stale) Caption, DateTimeOffset At)? Reset(MetricDescriptor? meter, MetricSnapshot reported)
        {
            if (reported is not { State: MetricState.Fresh or MetricState.Stale, Value: { Kind: MetricValueKind.DateTimeOffset } value })
                return null;
            var exact = MetricPresentation.Create(new(reported.MetricId, "0", MetricPresentationStyle.QuotaReset),
                meter, reported, timeZone, culture).ValueDetails!;
            var at = value.AsDateTimeOffset();
            return ((at > now ? $"resets in {Duration(at - now)}" : "reset time passed", exact, reported.State == MetricState.Stale), at);
        }
    }

    // The status most meters would repeat moves to the card; only a meter in another state still shows its own.
    internal static GlanceCard From(string title, IReadOnlyList<GlanceMeter> meters, bool keepEmpty = false)
    {
        if (meters.Count == 0) return Waiting(title);
        var common = meters.GroupBy(m => (m.State, m.Status)).MaxBy(g => g.Count())!;
        // Several empty meters with one explanation say no more than the explanation itself.
        if (!keepEmpty && common.Count() == meters.Count && !HasValue(common.Key.State)) return new(title, common.Key.State, common.Key.Status, []);
        return new(title, common.Key.State, common.Count() * 2 > meters.Count ? common.Key.Status : null, meters.ToImmutableArray());
    }

    internal static bool HasValue(MetricState state) => state is MetricState.Fresh or MetricState.Stale or MetricState.Unlimited;

    internal static GlanceMeter Meter(string title, string label, string format, MetricDescriptor meter, MetricSnapshot reading,
        DateTimeOffset now, double? percent, (string Text, string? Exact, bool Stale)? caption,
        TimeZoneInfo? timeZone = null, CultureInfo? culture = null, bool renewed = false)
    {
        var shown = MetricPresentation.Create(new(meter.Id, format, MetricPresentationStyle.Glance), meter, reading, timeZone, culture);
        // The title of the card already says which source this is.
        var status = shown.StateText.Replace("Desktop cache · ", "", StringComparison.Ordinal);
        var received = reading.State == MetricState.Stale && ManualQuota.IsCallback(meter.Id, reading.Source);
        if (reading.State == MetricState.Stale) status = (received ? "Received " : "Stale · ") + Age(now - reading.ObservedAt);
        if (shown.ConfidenceText == nameof(MetricConfidence.Estimated)) status += " · Estimated";
        var (number, unit) = MetricPresentation.SplitUnit(shown.ValueText, meter.Unit);
        if (reading.State is MetricState.Fresh or MetricState.Stale && MetricLabels.Balance(meter.Id) is { } balance) unit += " " + balance;
        // An older date must not borrow the freshness of the amount above it.
        if (caption is { } old && old.Stale && reading.State == MetricState.Fresh) caption = old with { Text = old.Text + " · stale" };
        // Without a percentage, only a count of zero says how much is left.
        var left = renewed ? null : MetricLabels.Balance(meter.Id) switch
        {
            "left" => percent ?? (reading.State is MetricState.Fresh or MetricState.Stale && MetricPresentation.Number(reading) == 0 ? 0 : null),
            "used" => 100 - percent,
            _ => null
        };
        var low = left <= LowPercent;
        var name = $"{title}, {meter.DisplayName}, {number}{unit}, {(low ? "low, " : "")}" +
            (caption is { } extra ? extra.Text + ", " + (extra.Exact is null ? "" : extra.Exact + ", ") : "") +
            $"{status}, {(received ? "Stale, " : "")}{shown.ConfidenceText}";
        return new(label, number, unit, percent, caption?.Text, caption?.Exact, reading.State, status, name, low) { Left = left };
    }

    // Round down: a countdown must not promise more time than the source reported.
    internal static string Duration(TimeSpan left) => left switch
    {
        { TotalDays: >= 1 } => Join(left.Days, "d", left.Hours, "h"),
        { TotalHours: >= 1 } => Join(left.Hours, "h", left.Minutes, "min"),
        { TotalMinutes: >= 1 } => $"{left.Minutes}\u00a0min",
        _ => "under 1\u00a0min"
    };

    private static string Join(int major, string majorUnit, int minor, string minorUnit) =>
        minor == 0 ? $"{major}\u00a0{majorUnit}" : $"{major}\u00a0{majorUnit} {minor}\u00a0{minorUnit}";

    private static string Age(TimeSpan age) => age switch
    {
        { Ticks: < 0 } => "time ahead of this PC",
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } => $"{age.Minutes}\u00a0min ago",
        { TotalDays: < 1 } => $"{age.Hours}\u00a0h ago",
        _ => $"{age.Days}\u00a0d ago"
    };
}
