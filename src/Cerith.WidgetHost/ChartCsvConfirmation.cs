#nullable enable

using System;
using System.Linq;
using System.Threading;

namespace Cerith.WidgetHost;

internal enum ChartCsvResult { Cancelled, Unavailable, NotFixedNtfs, Exists, Failed, Saved }

internal sealed class ChartCsvConfirmation
{
    private readonly HistoryChart _original;
    private readonly HistoryChart _snapshot;
    private readonly DateTimeOffset _from;
    private readonly DateTimeOffset _to;
    private string? _approvedPath;

    private ChartCsvConfirmation(HistoryChart chart, DateTimeOffset from, DateTimeOffset to, string path)
    {
        _original = chart;
        _snapshot = new HistoryChart(new(chart.Series.Resolution, chart.Series.Points.ToArray()));
        _from = from;
        _to = to;
        _approvedPath = path;
    }

    internal static ChartCsvConfirmation? Review(HistoryChart chart, DateTimeOffset from, DateTimeOffset to,
        string path, string preview)
    {
        if (!ChartCsvFile.IsLocalCsvName(path) || chart.PreviewCsv(from, to) is not { } expected ||
            expected.Csv != preview) return null;
        return new(chart, from, to, path);
    }

    internal void Cancel() => Interlocked.Exchange(ref _approvedPath, null);

    internal ChartCsvResult Save(HistoryChart current, DateTimeOffset from, DateTimeOffset to, string path,
        CancellationToken stop = default)
    {
        var approved = Interlocked.Exchange(ref _approvedPath, null);
        if (approved is null || approved != path || !ReferenceEquals(current, _original) ||
            _from != from || _to != to) return ChartCsvResult.Cancelled;
        return ChartCsvFile.Save(_snapshot, _from, _to, approved, candidate => candidate == approved, stop);
    }
}
