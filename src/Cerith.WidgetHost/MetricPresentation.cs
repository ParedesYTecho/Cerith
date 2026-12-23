#nullable enable

using System;
using System.Globalization;
using System.IO;
using Cerith.Core;

namespace Cerith.WidgetHost;

internal enum MetricPresentationStyle { Default, QuotaReset, Glance }

internal sealed record MetricPresentationSpec
{
    public MetricId MetricId { get; }
    public string NumberFormat { get; }
    public MetricPresentationStyle Style { get; }

    public MetricPresentationSpec(MetricId metricId, string numberFormat,
        MetricPresentationStyle style = MetricPresentationStyle.Default)
    {
        MetricId = metricId ?? throw new ArgumentNullException(nameof(metricId));
        ArgumentException.ThrowIfNullOrWhiteSpace(numberFormat);
        NumberFormat = numberFormat;
        Style = style;
    }
}

internal readonly record struct MetricPresentationResult(
    string ValueText,
    string StateText,
    string ConfidenceText,
    MetricState State,
    string? ValueDetails = null);

internal static class MetricPresentation
{
    public static MetricPresentationResult Create(MetricPresentationSpec spec, MetricSubscription subscription) =>
        subscription.Snapshot is { } snapshot
            ? Create(spec, subscription.Descriptor, snapshot)
            : new("—", subscription.ConnectionState.ToString(), "No snapshot", MetricState.Unavailable);

    public static MetricPresentationResult Create(MetricPresentationSpec spec, MetricDescriptor? descriptor,
        MetricSnapshot snapshot, TimeZoneInfo? timeZone = null, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.MetricId != spec.MetricId)
            throw new InvalidDataException("Snapshot MetricId does not match presentation spec.");
        if (descriptor is not null && descriptor.Id != spec.MetricId)
            throw new InvalidDataException("Descriptor MetricId does not match presentation spec.");
        if (descriptor is not null && snapshot.Value is { } metricValue && metricValue.Kind != descriptor.ValueKind)
            throw new InvalidDataException("Snapshot value kind does not match metric descriptor.");

        var imported = ManualQuota.Matches(snapshot.MetricId, snapshot.Source);
        var desktop = snapshot.Source == ClaudeDesktopUsage.Source && ClaudeDesktopUsage.Matches(snapshot.MetricId);
        var daily = snapshot.Source == OpenRouterDaily.Source && snapshot.MetricId == OpenRouterDaily.Remaining;
        string valueText;
        string? valueDetails = null;
        if (spec.Style == MetricPresentationStyle.QuotaReset && descriptor?.ValueKind == MetricValueKind.DateTimeOffset &&
            snapshot.Value is { Kind: MetricValueKind.DateTimeOffset } reset)
        {
            timeZone ??= TimeZoneInfo.Local;
            culture ??= CultureInfo.CurrentCulture;
            var local = TimeZoneInfo.ConvertTime(reset.AsDateTimeOffset(), timeZone);
            var observed = TimeZoneInfo.ConvertTime(snapshot.ObservedAt, timeZone);
            var date = local.Year == observed.Year ? "d MMM" : "d MMM yyyy";
            var time = local.Second == 0 ? "HH:mm" : "HH:mm:ss";
            var offset = timeZone.IsAmbiguousTime(local.DateTime) ? " zzz" : "";
            valueText = local.ToString($"{date}, {time}{offset}", culture);
            valueDetails = local.ToString("d MMMM yyyy HH:mm:ss.FFFFFFF 'UTC'zzz", culture);
        }
        else
        {
            valueText = snapshot.State switch
            {
                MetricState.Fresh or MetricState.Stale => FormatValue(snapshot.Value!.Value, spec, descriptor, imported || desktop, daily),
                MetricState.Unlimited => "Unlimited",
                _ => "—"
            };
        }
        var stateText = snapshot.State == MetricState.Error && snapshot.ErrorCode is not null
            ? snapshot.ErrorCode switch
            {
                "route_unsupported" => "Error · Unsupported connection",
                "rate_limited" => "Error · Rate limit reached",
                "history_disabled" => "Error · Could not open history",
                _ => $"Error · {snapshot.ErrorCode}"
            }
            : snapshot.State.ToString();
        if (snapshot is
            {
                State: MetricState.Unavailable, Source: "PresentMon", ErrorCode: "display_average_superseded",
                MetricId.Value: "game.fps.display" or "game.frametime.display"
            })
            stateText = "Replaced · edit metrics";
        if (daily)
        {
            stateText = snapshot.ErrorCode switch
            {
                "openrouter_key_required" => "Missing Windows credential · See Sources",
                "openrouter_key_invalid" or "openrouter_key_denied" => "Check the regular API key in Windows Credentials",
                "openrouter_meter_missing" => "No daily counter reported",
                "openrouter_receipt_expired" => "Waiting for a current reading",
                "openrouter_response_invalid" => "Invalid daily counter",
                "openrouter_request_cancelled" or "openrouter_request_failed" => "OpenRouter unavailable",
                _ => stateText
            };
        }
        else if (snapshot is
            {
                Source: "Codex.Usage.ReadOnly.v1", State: MetricState.Unavailable, Value: null,
                MetricId.Value: "ai.codex.quota.primary.remaining" or "ai.codex.quota.secondary.remaining"
                    or "ai.codex.quota.primary.reset" or "ai.codex.quota.secondary.reset"
            })
        {
            stateText = snapshot.ErrorCode switch
            {
                "cache_expired" => "Cached reading expired",
                "reset_elapsed" => "Reported reset time passed",
                _ => stateText
            };
        }
        else if (ManualQuota.IsCallback(snapshot.MetricId, snapshot.Source))
        {
            stateText = snapshot.State == MetricState.Stale
                ? $"CLI · Stale · Received {snapshot.ObservedAt.UtcDateTime:HH:mm:ss} UTC"
                : snapshot.ErrorCode switch
                {
                    "callback_revoked" => "CLI · Disabled",
                    "callback_expired" => "CLI · Expired",
                    "callback_invalid" => "CLI · Invalid update",
                    _ => "CLI · Waiting for a meter"
                };
        }
        else if (desktop)
        {
            stateText = snapshot.State == MetricState.Stale
                ? $"Desktop cache · Stale · {snapshot.ObservedAt.UtcDateTime:HH:mm:ss} UTC"
                : snapshot.ErrorCode switch
                {
                    "desktop_revoked" => "Desktop cache · Disabled",
                    "desktop_missing" => "Desktop cache · Nothing saved yet",
                    "desktop_expired" => "Desktop cache · Expired",
                    "desktop_missing_meter" => "Desktop cache · No current meter",
                    "desktop_invalid_meter" => "Desktop cache · Invalid percentage",
                    "desktop_ambiguous" => "Desktop cache · Multiple files",
                    "desktop_unreadable" => "Desktop cache · Cannot read file",
                    _ => "Desktop cache · Invalid file"
                };
        }
        else if (imported)
        {
            stateText = snapshot.State == MetricState.Stale
                ? $"Import · Stale · {snapshot.ObservedAt.UtcDateTime:HH:mm:ss} UTC"
                : snapshot.ErrorCode switch
                {
                    "import_missing" => "Import · No file",
                    "import_expired" => "Import · Expired",
                    "import_missing_meter" => "Import · No current meter",
                    "import_unreadable" => "Import · Cannot read file",
                    _ => "Import · Invalid file"
                };
        }
        // The glance names the window beside the meter, not in its state.
        if (spec.Style != MetricPresentationStyle.Glance && snapshot.WindowDuration is { Ticks: > 0 } window &&
            snapshot.Value?.Kind != MetricValueKind.TimeSpan)
            // No-break spaces keep "5 h window" on one line when the state text wraps.
            stateText += $" · {FormatWindow(window)}\u00a0window";

        var confidence = snapshot.State == MetricState.Stale && (imported || desktop)
            ? "Unverified" : snapshot.Confidence.ToString();
        return new MetricPresentationResult(valueText, stateText, confidence, snapshot.State, valueDetails);
    }

    // A bar only for an AI percentage the source actually reported; no value or an Error has none.
    // Past its own limit a source has a full bar, and the number says by how much.
    internal static double? ReportedPercent(MetricDescriptor? descriptor, MetricSnapshot? snapshot) =>
        descriptor is { Unit: "%" } && descriptor.Id.Value.StartsWith("ai.", StringComparison.Ordinal) &&
        snapshot is { State: MetricState.Fresh or MetricState.Stale } && Number(snapshot) is >= 0 and var percent
            ? Math.Min(percent, 100) : null;

    internal static double? Number(MetricSnapshot reading) => reading.Value switch
    {
        { Kind: MetricValueKind.Double } value => value.AsDouble(),
        { Kind: MetricValueKind.Decimal } value => (double)value.AsDecimal(),
        { Kind: MetricValueKind.Int64 } value => value.AsInt64(),
        _ => null
    };

    private static string FormatWindow(TimeSpan window)
    {
        if (window.Ticks % TimeSpan.TicksPerDay == 0) return $"{window.Days}\u00a0d";
        if (window.Ticks % TimeSpan.TicksPerHour == 0) return $"{window.Ticks / TimeSpan.TicksPerHour}\u00a0h";
        if (window.Ticks % TimeSpan.TicksPerMinute == 0) return $"{window.Ticks / TimeSpan.TicksPerMinute}\u00a0min";
        return Seconds(window) + "\u00a0s";
    }

    private static string Seconds(TimeSpan value) =>
        (value.Ticks / (decimal)TimeSpan.TicksPerSecond).ToString("0.#######", CultureInfo.InvariantCulture);

    private static string FormatValue(MetricValue value, MetricPresentationSpec spec, MetricDescriptor? descriptor,
        bool imported, bool daily)
    {
        var unit = descriptor?.Unit;
        var text = value.Kind switch
        {
            MetricValueKind.Double => value.AsDouble().ToString(spec.NumberFormat, CultureInfo.InvariantCulture),
            // Imported counts and monetary observations are exact, not rounded gauge readings.
            MetricValueKind.Int64 when imported || daily => value.AsInt64().ToString(CultureInfo.InvariantCulture),
            MetricValueKind.Decimal when imported && unit is "USD" or "CNY" => value.AsDecimal().ToString(CultureInfo.InvariantCulture),
            MetricValueKind.Int64 => value.AsInt64().ToString(spec.NumberFormat, CultureInfo.InvariantCulture),
            MetricValueKind.Decimal => value.AsDecimal().ToString(spec.NumberFormat, CultureInfo.InvariantCulture),
            MetricValueKind.Boolean => value.AsBoolean() ? "True" : "False",
            MetricValueKind.String => value.AsString(),
            MetricValueKind.DateTimeOffset => value.AsDateTimeOffset().ToLocalTime()
                .ToString("d MMM yyyy HH:mm:ss.FFFFFFF zzz", CultureInfo.CurrentCulture),
            MetricValueKind.TimeSpan when unit == "s" => Seconds(value.AsTimeSpan()),
            MetricValueKind.TimeSpan => value.AsTimeSpan().ToString("c", CultureInfo.InvariantCulture),
            _ => throw new InvalidDataException("Metric value kind cannot be presented.")
        };
        // Never show an empty or full allowance solely because of the chosen display precision.
        if (unit == "%" && (imported || descriptor?.SemanticType is
            "quota_remaining" or "quota_percent_remaining" or "quota_used" or "quota_used_percent") &&
            int.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rounded) &&
            rounded is 0 or 100)
        {
            if (value.Kind == MetricValueKind.Double && value.AsDouble() != rounded)
            {
                // Significant digits keep a tiny remainder without the subtraction tail of 100 - used.
                // Near 100 they could round up again, so keep round-trip precision there.
                text = value.AsDouble().ToString(!imported && rounded == 0 ? "G6" : "R", CultureInfo.InvariantCulture);
            }
            if (value.Kind == MetricValueKind.Decimal && value.AsDecimal() != rounded)
                text = value.AsDecimal().ToString(CultureInfo.InvariantCulture);
        }
        if (unit is "B" or "B/s" && value.Kind is MetricValueKind.Int64 or MetricValueKind.Double)
            return Bytes(value.Kind == MetricValueKind.Int64 ? value.AsInt64() : value.AsDouble(), unit, spec.NumberFormat);
        if (unit == "s" && descriptor!.SemanticType == "duration" && value.Kind == MetricValueKind.Int64)
            return GlanceCard.Duration(TimeSpan.FromSeconds(value.AsInt64()));
        return unit is null ? text : $"{text} {unit}";
    }

    // The same 1024-based steps and names Windows uses in Task Manager and Explorer.
    private static string Bytes(double amount, string unit, string format)
    {
        string[] steps = ["", "K", "M", "G", "T"];
        var step = 0;
        // Compare what will be shown: 1023.99 KB would otherwise read "1024.0 KB".
        for (; step < steps.Length - 1 && Math.Abs(Math.Round(amount, step == 0 ? 0 : Math.Max(0, format.Length - 2))) >= 1024; step++)
            amount /= 1024;
        return $"{amount.ToString(step == 0 ? "0" : format, CultureInfo.InvariantCulture)} {steps[step]}{unit}";
    }

    /// <summary>The number and its unit, so the unit can be drawn smaller. Text without its unit stays whole.</summary>
    internal static (string Number, string Unit) SplitUnit(string text, string? unit)
    {
        if (string.IsNullOrEmpty(unit) || !text.EndsWith(unit, StringComparison.Ordinal)) return (text, "");
        // A byte size puts its multiple before the unit, as in "7.9 GB".
        var space = text.EndsWith(" " + unit, StringComparison.Ordinal) ? text.Length - unit.Length - 1 : text.LastIndexOf(' ');
        return space > 0 ? (text[..space], text[space..]) : (text, "");
    }
}

internal sealed record MetricRangeSpec
{
    public MetricPresentationSpec Presentation { get; }
    public double Minimum { get; }
    public double Maximum { get; }

    public MetricRangeSpec(MetricPresentationSpec presentation, double minimum, double maximum)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || maximum <= minimum ||
            !double.IsFinite(maximum - minimum))
            throw new ArgumentOutOfRangeException(nameof(maximum), "Metric range must be finite and increasing.");
        Presentation = presentation;
        Minimum = minimum;
        Maximum = maximum;
    }
}

internal readonly record struct MetricRangeResult(double? FillFraction, string RangeState);

internal static class MetricRangePresentation
{
    public static string FormatRange(MetricRangeSpec spec, MetricDescriptor? descriptor, MetricRangeResult result)
    {
        var range = $"Range {spec.Minimum.ToString(CultureInfo.InvariantCulture)}–{spec.Maximum.ToString(CultureInfo.InvariantCulture)}";
        if (descriptor?.Unit is { } unit) range += $" {unit}";
        if (result.RangeState.Length > 0) range += $" · {result.RangeState}";
        return range;
    }

    public static MetricRangeResult Create(MetricRangeSpec spec, MetricDescriptor? descriptor, MetricSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (snapshot is null) return new(null, "");
        _ = MetricPresentation.Create(spec.Presentation, descriptor, snapshot);
        if (snapshot.Value is not { } value) return new(null, "");
        var number = value.Kind switch
        {
            MetricValueKind.Double => value.AsDouble(),
            MetricValueKind.Int64 => value.AsInt64(),
            MetricValueKind.Decimal => (double)value.AsDecimal(),
            _ => double.NaN
        };
        if (!double.IsFinite(number)) return new(null, "No finite numeric fill");
        if (number < spec.Minimum) return new(null, "Below range");
        if (number > spec.Maximum) return new(null, "Above range");
        return new((number - spec.Minimum) / (spec.Maximum - spec.Minimum), "");
    }
}
