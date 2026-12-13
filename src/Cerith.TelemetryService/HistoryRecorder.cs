#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;

namespace Cerith.TelemetryService;

/// <summary>
/// Records bus snapshots except live-only sources and its own diagnostics. A bounded queue drops and counts on overflow,
/// so a slow disk can never slow or block publishers. A crash can lose queued and in-flight writes.
/// </summary>
internal sealed class HistoryRecorder : IDisposable
{
    private static readonly MetricId DroppedId = new("cerith.history.dropped");
    private static readonly MetricId RejectedId = new("cerith.history.rejected");
    private static readonly MetricId LastCommitId = new("cerith.history.last_commit");
    private static readonly MetricId MaintenanceFailedId = new("cerith.history.maintenance_failed");
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaintenanceRetry = TimeSpan.FromMinutes(1);
    private const int BatchLimit = 1024;

    private readonly HistoryStore _store;
    private readonly TimeProvider _clock;
    private long _maintenanceTimestamp;
    private readonly HistoryRetention _retention;
    private readonly TimeSpan _flushInterval;
    private readonly Channel<MetricSnapshot> _queue;
    private readonly IDisposable _tap;
    private long _dropped;
    private long _rejected;
    private long _lastCommitTicks;
    private volatile int _maintenanceFailed = -1; // No completed attempt yet.

    internal HistoryRecorder(MetricBus bus, HistoryStore store, HistoryRetention retention, TimeSpan flushInterval, int capacity,
        TimeProvider? clock = null)
    {
        _store = store;
        _clock = clock ?? TimeProvider.System;
        _retention = retention;
        _flushInterval = flushInterval;
        _queue = Channel.CreateBounded<MetricSnapshot>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
        _tap = bus.Tap(snapshot =>
        {
            // Diagnostics must not fill their own queue or count their own publication.
            if (snapshot.MetricId == DroppedId || snapshot.MetricId == RejectedId ||
                snapshot.MetricId == LastCommitId || snapshot.MetricId == MaintenanceFailedId) return;
            // A Desktop organization is not an account. Even unavailable rows must not create a series.
            if (ClaudeDesktopUsage.Matches(snapshot.MetricId)) return;
            if (!_queue.Writer.TryWrite(snapshot)) Interlocked.Increment(ref _dropped);
        });
    }

    /// <summary>Snapshots lost because the queue was full or a batch failed to write.</summary>
    internal long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Snapshots the store refused (non-finite, oversized, or a value kind that changed).</summary>
    internal long Rejected => Interlocked.Read(ref _rejected);

    // A slow diagnostics subscriber must never hold up a database flush.
    internal static async Task ReportLossAsync(HistoryRecorder? recorder, MetricRegistry registry, MetricBus bus,
        CancellationToken cancellationToken)
    {
        if (!registry.TryRegister(new(DroppedId, "History drops", "counter", MetricValueKind.Int64, unit: "samples")) ||
            !registry.TryRegister(new(RejectedId, "History rejections", "counter", MetricValueKind.Int64, unit: "samples")) ||
            !registry.TryRegister(new(LastCommitId, "History last commit", "timestamp", MetricValueKind.DateTimeOffset)) ||
            !registry.TryRegister(new(MaintenanceFailedId, "History maintenance failed", "flag", MetricValueKind.Boolean)))
            throw new InvalidOperationException("History diagnostics already registered.");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            await Publish(DroppedId, recorder is null ? null : MetricValue.From(recorder.Dropped));
            await Publish(RejectedId, recorder is null ? null : MetricValue.From(recorder.Rejected));
            var ticks = recorder is null ? 0 : Interlocked.Read(ref recorder._lastCommitTicks);
            await Publish(LastCommitId, ticks == 0 ? null : MetricValue.From(new DateTimeOffset(ticks, TimeSpan.Zero)));
            var failed = recorder?._maintenanceFailed ?? -1;
            await Publish(MaintenanceFailedId, failed < 0 ? null : MetricValue.From(failed != 0));
        } while (await timer.WaitForNextTickAsync(cancellationToken));

        ValueTask Publish(MetricId id, MetricValue? value) => bus.PublishAsync(value.HasValue
            ? new MetricSnapshot(id, value, DateTimeOffset.UtcNow, MetricState.Fresh,
                MetricConfidence.Measured, "HistoryRecorder")
            : new MetricSnapshot(id, null, DateTimeOffset.UtcNow,
                recorder is null ? MetricState.Error : MetricState.Unavailable, MetricConfidence.Unknown,
                "HistoryRecorder", recorder is null ? "history_disabled" : null), cancellationToken);
    }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var reportedDropped = 0L;
        try
        {
            while (true)
            {
                MaintainIfDue();

                await Task.Delay(_flushInterval, cancellationToken).ConfigureAwait(false);
                Flush();
                var dropped = Dropped;
                if (dropped != reportedDropped)
                {
                    Console.Error.WriteLine($"History: {dropped} snapshots dropped so far.");
                    reportedDropped = dropped;
                }
            }
        }
        finally
        {
            Flush();
        }
    }

    internal void Flush()
    {
        // Take a finite budget before reading: producers can refill a bounded channel indefinitely.
        var remaining = _queue.Reader.Count;
        if (remaining == 0) return;
        var batch = new List<MetricSnapshot>(Math.Min(remaining, BatchLimit));
        while (remaining > 0)
        {
            batch.Clear();
            var size = Math.Min(remaining, BatchLimit);
            while (batch.Count < size && _queue.Reader.TryRead(out var snapshot)) batch.Add(snapshot);
            if (batch.Count == 0) return;
            remaining -= batch.Count;

            try
            {
                var result = _store.Append(batch);
                if (result.Written > 0) Interlocked.Exchange(ref _lastCommitTicks, _clock.GetUtcNow().UtcTicks);
                if (result.Rejected > 0) Interlocked.Add(ref _rejected, result.Rejected);
            }
            catch (Exception)
            {
                Interlocked.Add(ref _dropped, batch.Count);
                Console.Error.WriteLine("History: batch write failed; batch dropped.");
                return; // Do not multiply a busy timeout by the number of queued batches.
            }
        }
    }

    internal void MaintainIfDue()
    {
        // UTC determines retention, not whether a retry is due after a wall-clock correction.
        var interval = _maintenanceFailed == 1 ? MaintenanceRetry : MaintenanceInterval;
        if (_maintenanceFailed >= 0 && _clock.GetElapsedTime(_maintenanceTimestamp) < interval) return;

        try
        {
            _store.Maintain(_clock.GetUtcNow(), _retention);
            _maintenanceFailed = 0;
        }
        catch (Exception)
        {
            _maintenanceFailed = 1;
            Console.Error.WriteLine("History: maintenance failed; will retry.");
        }
        _maintenanceTimestamp = _clock.GetTimestamp();
    }

    public void Dispose()
    {
        _tap.Dispose();
        _queue.Writer.TryComplete();
        Flush();
        // A failed final batch can leave unattempted entries in the now closed channel.
        while (_queue.Reader.TryRead(out _)) Interlocked.Increment(ref _dropped);
        _store.Dispose();
    }
}
