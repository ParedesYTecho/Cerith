#nullable enable
using System;
using System.Collections.Immutable;
using System.Linq;
using Cerith.Core;

namespace Cerith.WidgetHost;

// A registered descriptor is a capability, not a reading from the user's CLI.
internal readonly record struct AntigravityPreview(ImmutableArray<int> Rows, string? Notice)
{
    internal const string Waiting = "No current CLI quota reading. Desktop alone does not send one.";
    internal const string Setup = "In an interactive Antigravity CLI (1.5.29 or later), configure the status line as shown in Sources. For Desktop, check Settings > Models.";

    internal static AntigravityPreview From(QuotaPreset page, Func<int, MetricDescriptor?> descriptor,
        Func<int, MetricSnapshot?> snapshot)
    {
        bool expired = false, invalid = false, disabled = false;
        bool Reported(int i)
        {
            var d = descriptor(i);
            var s = snapshot(i);
            if (s is null || d is null || !page.CanDisplay(i, d) || d.Id != s.MetricId ||
                !ManualQuota.IsCallback(d.Id, s.Source)) return false;
            expired |= s.ErrorCode == "callback_expired";
            invalid |= s.ErrorCode == "callback_invalid";
            disabled |= s.ErrorCode == "callback_revoked";
            return s.State == MetricState.Stale && s.Value is { } v && v.Kind == d.ValueKind;
        }

        // Inspect every field once: count-only and reset-only windows are both legitimate.
        var reported = Enumerable.Range(0, page.Composition.Rows.Length).Select(Reported).ToArray();
        var rows = page.VisibleRows(i => reported[i]).Where(i => reported[i]).ToImmutableArray();
        string? notice = disabled ? "Status line disabled. No quota reading is available."
            : invalid ? "The CLI sent an invalid quota update."
            : expired ? "An earlier CLI quota reading expired."
            : rows.Length == 0 ? Waiting : null;
        // Invalid/revoked frames apply to the whole callback. Its individual pipes can
        // arrive a render tick apart; never mix the notice with an older balance.
        return new(disabled || invalid ? [] : rows, notice);
    }
}
