#nullable enable
using System;
using System.Collections.Generic;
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
        var expiredAt = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var candidates = new MetricSnapshot?[page.Composition.Rows.Length];
        bool invalid = false, disabled = false;
        for (int i = 0; i < candidates.Length; i++)
        {
            var d = descriptor(i);
            var s = snapshot(i);
            if (s is null || d is null || !page.CanDisplay(i, d) || d.Id != s.MetricId ||
                !ManualQuota.IsCallback(d.Id, s.Source)) continue;

            if (s is { State: MetricState.Unavailable, ErrorCode: "callback_expired" })
            {
                var group = Group(s.MetricId.Value);
                if (!expiredAt.TryGetValue(group, out var previous) || previous < s.ObservedAt)
                    expiredAt[group] = s.ObservedAt;
            }
            invalid |= s.ErrorCode == "callback_invalid";
            disabled |= s.ErrorCode == "callback_revoked";
            if (s.State == MetricState.Stale && s.Value is { } v && v.Kind == d.ValueKind)
                candidates[i] = s;
        }

        // Separate pipes can disagree for a tick. The relay stamps expiry at withdrawal,
        // so an older or equal observation cannot prove recovery, even when it reports zero.
        var recovered = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < candidates.Length; i++)
        {
            if (candidates[i] is not { } sample) continue;
            var group = Group(sample.MetricId.Value);
            if (!expiredAt.TryGetValue(group, out var retired)) continue;
            if (sample.ObservedAt <= retired) candidates[i] = null;
            else recovered.Add(group);
        }

        // Count-only and reset-only windows are both legitimate.
        var rows = page.VisibleRows(i => candidates[i] is not null).Where(i => candidates[i] is not null).ToImmutableArray();
        var expired = expiredAt.Keys.Any(group => !recovered.Contains(group));
        string? notice = disabled ? "Status line disabled. No quota reading is available."
            : invalid ? "The CLI sent an invalid quota update."
            : expired ? "An earlier CLI quota reading expired."
            : rows.Length == 0 ? Waiting : null;
        // Invalid/revoked frames apply to the whole callback. Its individual pipes can
        // arrive a render tick apart; never mix the notice with an older balance.
        return new(disabled || invalid ? [] : rows, notice);
    }

    private static string Group(string id) => id[..id.LastIndexOf('.')];
}
