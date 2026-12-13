#nullable enable

using System;
using System.Collections.Generic;

namespace Cerith.Core.History;

public sealed record HistorySessionHeader(long Id, string Label, DateTimeOffset Start, DateTimeOffset Boundary, bool IsOpen);

public sealed record HistorySessionSeries(HistorySessionHeader Session, DateTimeOffset From,
    DateTimeOffset ToExclusive, HistorySeries Series);

public sealed partial class HistoryStore
{
    // An open row is not evidence that the game is still running. Stop at the recorder's last observation.
    private const string SessionHeaders = """
        SELECT id, label, start, COALESCE("end", (SELECT value FROM meta WHERE key='last_seen'), start) AS boundary,
               "end" IS NULL FROM session
        """;

    /// <summary>Newest overlapping sessions without loading per-session statistics or session history into memory.</summary>
    public IReadOnlyList<HistorySessionHeader> ReadRecentSessions(DateTimeOffset from, DateTimeOffset to, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (from >= to) return [];
        using var rows = _db.Prepare(SessionHeaders +
            " WHERE start<?2 AND boundary>=?1 ORDER BY start DESC, id DESC LIMIT ?3");
        rows.Bind(1, from.ToUnixTimeMilliseconds());
        rows.Bind(2, to.ToUnixTimeMilliseconds());
        rows.Bind(3, (long)limit);
        var sessions = new List<HistorySessionHeader>();
        while (rows.Step()) sessions.Add(Header(rows));
        return sessions;
    }

    private static HistorySessionHeader Header(SqliteHandle.Statement row) =>
        new(row.Int64(0), row.Text(1)!, DateTimeOffset.FromUnixTimeMilliseconds(row.Int64(2)),
            DateTimeOffset.FromUnixTimeMilliseconds(row.Int64(3)), row.Int64(4) != 0);

    /// <summary>Recheck the selected identity and read only its intersection with [from, to), in one WAL snapshot.
    /// A vanished, ambiguous or nonoverlapping selection never falls back to another session or the full range.</summary>
    public HistorySessionSeries? ReadSessionSeries(HistorySessionHeader selected, HistoryMetric metric,
        DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(metric);
        _db.Execute("BEGIN");
        try
        {
            using var row = _db.Prepare(SessionHeaders + " WHERE id=?1");
            row.Bind(1, selected.Id);
            if (!row.Step()) return null;
            var current = Header(row);
            if (current.Start != selected.Start || current.Label != selected.Label || current.Boundary < current.Start)
                return null;

            var start = Math.Max(from.ToUnixTimeMilliseconds(), current.Start.ToUnixTimeMilliseconds());
            var boundary = current.Boundary.ToUnixTimeMilliseconds();
            // A recovered session ends at its final observation, but a target change shares its timestamp
            // with the next session's first frame. That millisecond belongs to the new target.
            using var next = _db.Prepare("SELECT 1 FROM session WHERE id<>?1 AND start=?2 LIMIT 1");
            next.Bind(1, current.Id);
            next.Bind(2, boundary);
            var end = Math.Min(to.ToUnixTimeMilliseconds(), next.Step() ? boundary : boundary + 1);
            if (end <= start) return null;

            // Samples have time stamps, not session foreign keys. A wall-clock correction can make two
            // recorded intervals overlap; don't attribute another session's readings to this selection.
            using var overlap = _db.Prepare("SELECT 1 FROM (" + SessionHeaders +
                ") WHERE id<>?1 AND start<?2 AND boundary>?3 LIMIT 1");
            overlap.Bind(1, current.Id);
            overlap.Bind(2, end);
            overlap.Bind(3, start);
            if (overlap.Step()) return null;

            var first = DateTimeOffset.FromUnixTimeMilliseconds(start);
            var until = DateTimeOffset.FromUnixTimeMilliseconds(end);
            return new(current, first, until, ReadSeriesSnapshot(metric.MetricId, first, until, metric.SeriesId));
        }
        finally { _db.Execute("ROLLBACK"); }
    }
}
