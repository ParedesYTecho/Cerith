#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.WidgetHost;

internal enum MetricConnectionState { Connecting, Waiting, Connected, Unavailable }

// State and consumer registration stay on the caller's context (the WinUI thread in production).
internal sealed class MetricSubscription(MetricId metricId, MetricConnectionAttempt connectionAttempt, string pipeName,
    TimeProvider? frameClock = null)
{
    private static readonly TimeSpan DailyClockCheck = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FrameSilence = TimeSpan.FromSeconds(2);
    private readonly TimeProvider _clock = frameClock ?? TimeProvider.System;
    private int _running;

    public MetricId MetricId { get; } = metricId ?? throw new ArgumentNullException(nameof(metricId));
    public MetricDescriptor? Descriptor { get; private set; }
    public MetricSnapshot? Snapshot { get; private set; }
    public MetricConnectionState ConnectionState { get; private set; } = MetricConnectionState.Connecting;
    public event Action<MetricSubscription>? Updated;

    public void DetachConsumers() => Updated = null;

    internal bool IsReading(MetricId id, string pipe) =>
        MetricId == id && pipeName == pipe && Volatile.Read(ref _running) != 0;

    public static MetricSubscription[] ForDistinctMetrics(IEnumerable<MetricId> ids,
        MetricConnectionAttempt connectionAttempt, string pipeName) =>
        ids.Distinct().Select(id => new MetricSubscription(id, connectionAttempt, pipeName)).ToArray();

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("Metric subscription is already running.");
        var daily = MetricId == OpenRouterDaily.Remaining;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var connected = false;
                try
                {
                    await using var client = new NamedPipeMetricClient(pipeName);
                    await connectionAttempt.ConnectAsync(async token =>
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        await client.ConnectAsync(MetricId, timeout.Token);
                    }, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    connected = true;
                    Descriptor = daily && !OpenRouterDaily.MatchesDescriptor(client.Descriptor) ? null : client.Descriptor;
                    Snapshot = null;
                    ConnectionState = MetricConnectionState.Waiting;
                    Notify();

                    await using var frames = client.ReadSnapshotsAsync(cancellationToken).GetAsyncEnumerator();
                    DisplayDeadline? deadline = null;
                    DailyReceiptState dailyReceipt = default;
                    CodexReceiptAge? codex = MetricId.Value switch
                    {
                        "ai.codex.quota.primary.remaining" or "ai.codex.quota.secondary.remaining" => new(_clock),
                        "ai.codex.quota.primary.reset" or "ai.codex.quota.secondary.reset" => new(_clock, reset: true),
                        _ => null
                    };
                    while (true)
                    {
                        var next = frames.MoveNextAsync();
                        bool received = codex is { HasReading: true }
                            ? await WaitForCodexAsync(next.AsTask(), codex, cancellationToken)
                            : deadline is { } active && active.Budget > TimeSpan.Zero
                            ? await WaitForUpdateAsync(next.AsTask(), active, cancellationToken)
                            : await next;
                        if (!received) break;
                        cancellationToken.ThrowIfCancellationRequested();
                        Descriptor = daily && !OpenRouterDaily.MatchesDescriptor(client.Descriptor) ? null : client.Descriptor;
                        MetricSnapshot? candidate = frames.Current;
                        var accepted = true;
                        if (daily)
                        {
                            // Expiry on a silent pipe retires this receipt even if UTC is corrected again.
                            if (Snapshot is null && deadline is { DailyReceipt: not null } expired)
                                dailyReceipt = dailyReceipt with { Last = expired with { Budget = TimeSpan.Zero } };
                            accepted = AcceptDaily(candidate, ref dailyReceipt, out deadline);
                        }
                        else if (codex is not null) candidate = codex.Receive(candidate);
                        else deadline = FrameDeadlineFor(candidate);
                        if (!accepted || candidate is null || deadline is { } current && current.Budget <= TimeSpan.Zero)
                        {
                            Snapshot = null;
                            ConnectionState = MetricConnectionState.Waiting;
                        }
                        else
                        {
                            Snapshot = candidate;
                            ConnectionState = MetricConnectionState.Connected;
                        }
                        Notify();
                    }
                    connectionAttempt.MarkUnavailable();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                catch (Exception)
                {
                    if (connected) connectionAttempt.MarkUnavailable();
                    Debug.WriteLine($"Metric subscription interrupted for {MetricId}; reconnecting.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                Snapshot = null;
                ConnectionState = MetricConnectionState.Unavailable;
                Notify();
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        finally
        {
            Snapshot = null;
            Descriptor = null;
            ConnectionState = MetricConnectionState.Unavailable;
            Volatile.Write(ref _running, 0);
        }
    }

    internal static bool IsMeasuredFrame(MetricSnapshot sample) => sample is
    {
        Source: "PresentMon", State: MetricState.Fresh, Confidence: MetricConfidence.Measured,
        Value: { Kind: MetricValueKind.Double }
    } && (IsObservedInterval(sample.MetricId) ||
        sample.MetricId.Value is "game.fps.display" or "game.frametime.display" or "game.fps.display.p01");

    private static bool IsObservedInterval(MetricId id) => id.Value is
        "game.fps.display.interval" or "game.frametime.display.interval" or "game.frametime.display.interval.max";

    private readonly record struct DisplayDeadline(long Start, TimeSpan Budget,
        DateTimeOffset? DailyReceipt = null, long DailyCount = 0);

    private readonly record struct DailyReceiptState(DisplayDeadline? Last, DateTimeOffset? First,
        (DateTimeOffset From, DateTimeOffset Through)? Retired, bool ClockWithdrawn,
        (DateTimeOffset Utc, long Tick)? Clock = null, DateTimeOffset? NotBefore = null);

    private DisplayDeadline? FrameDeadlineFor(MetricSnapshot sample)
    {
        if (!IsMeasuredFrame(sample)) return null;
        var arrival = _clock.GetTimestamp();
        var age = IsObservedInterval(sample.MetricId) ? _clock.GetUtcNow() - sample.ObservedAt : TimeSpan.Zero;
        return new(arrival, age < TimeSpan.Zero ? TimeSpan.Zero : FrameSilence - age);
    }

    private bool AcceptDaily(MetricSnapshot sample, ref DailyReceiptState receipt, out DisplayDeadline? active)
    {
        active = null;
        if (Descriptor is null || sample.Source != OpenRouterDaily.Source ||
            sample.WindowDuration != TimeSpan.FromDays(1)) return false;
        var now = _clock.GetUtcNow();
        var tick = _clock.GetTimestamp();
        if (receipt.Clock is { } priorClock)
        {
            var elapsed = _clock.GetElapsedTime(priorClock.Tick, tick);
            if (elapsed < TimeSpan.Zero || (now - priorClock.Utc - elapsed).Duration() > TimeSpan.FromSeconds(2))
                receipt = receipt with { NotBefore = now };
        }
        receipt = receipt with { Clock = (now, tick) };
        if (sample is { State: MetricState.Error or MetricState.Unavailable or MetricState.Stopped,
            Value: null, Confidence: MetricConfidence.Unknown })
        {
            if (!IsDailyStatusCode(sample)) return false;
            // A valueless provider update withdraws the previous receipt but keeps its time floor.
            if (receipt.Last is { } withdrawn)
                receipt = receipt with
                {
                    Last = withdrawn with { Budget = TimeSpan.Zero },
                    ClockWithdrawn = receipt.ClockWithdrawn || sample.ErrorCode == "openrouter_receipt_expired" &&
                        IsAheadOfClock(withdrawn.DailyReceipt!.Value, _clock.GetUtcNow())
                };
            return true;
        }
        if (sample is not { State: MetricState.Fresh, Confidence: MetricConfidence.Measured,
            Value: { Kind: MetricValueKind.Int64 } counter } || sample.ErrorCode is not null) return false;
        var observed = sample.ObservedAt;
        var count = counter.AsInt64();
        // Only the active receipt already has a trusted monotonic deadline across a clock jump.
        if (count < 0 || receipt.Retired is { } excluded && observed >= excluded.From && observed <= excluded.Through ||
            (receipt.NotBefore is { } floor && observed < floor && observed != receipt.Last?.DailyReceipt) ||
            receipt.Last is { } recent && recent.DailyReceipt == observed && recent.DailyCount != count)
            return false;

        var previous = receipt.Last?.DailyReceipt;
        var backward = previous is { } prior && observed < prior;
        // Reset the UTC ordering anchor only on confirmed invalidation and a real local clock correction.
        if (backward && (!receipt.ClockWithdrawn || !IsAheadOfClock(previous!.Value, now) || observed >= receipt.First))
            return false;
        var deadline = DailyDeadlineFor(observed, count, now, receipt.Last);
        if (deadline.Budget > TimeSpan.Zero)
        {
            // UTC alone cannot distinguish receipts from two passes through the same range.
            // A conservative envelope stays bounded even under repeated clock changes.
            var retired = receipt.Retired;
            if (backward)
            {
                var first = receipt.First!.Value;
                var last = previous!.Value;
                retired = (retired is { } older && older.From < first ? older.From : first,
                           retired is { } later && later.Through > last ? later.Through : last);
            }
            receipt = receipt with
            {
                Last = deadline, First = backward ? observed : receipt.First ?? observed,
                Retired = retired, ClockWithdrawn = false
            };
            active = deadline;
            return true;
        }
        // A future or otherwise invalid new timestamp must not block a subsequent legitimate receipt.
        if (previous == observed) receipt = receipt with { Last = deadline };
        return false;
    }

    private static bool IsAheadOfClock(DateTimeOffset observed, DateTimeOffset now) =>
        observed - now > TimeSpan.FromSeconds(2);

    private static bool IsDailyStatusCode(MetricSnapshot sample) => sample.State switch
    {
        MetricState.Stopped => sample.ErrorCode is null,
        MetricState.Unavailable => sample.ErrorCode is null or "openrouter_key_required" or
            "openrouter_meter_missing" or "openrouter_receipt_expired",
        MetricState.Error => sample.ErrorCode is "openrouter_key_invalid" or "openrouter_key_denied" or
            "openrouter_response_invalid" or "openrouter_request_cancelled" or "openrouter_request_failed" or "rate_limited",
        _ => false
    };

    private DisplayDeadline DailyDeadlineFor(DateTimeOffset observed, long count,
        DateTimeOffset now, DisplayDeadline? previous)
    {
        var start = _clock.GetTimestamp();
        var budget = now < observed || now.UtcDateTime.Date != observed.UtcDateTime.Date
            ? TimeSpan.Zero : OpenRouterDaily.MaxReceiptAge - (now - observed);
        var untilMidnight = TimeSpan.FromDays(1) - now.UtcDateTime.TimeOfDay;
        if (untilMidnight < budget) budget = untilMidnight;
        if (previous is { } prior && prior.DailyReceipt == observed)
        {
            // Republishing one receipt cannot renew it, even after a backward clock adjustment.
            var elapsed = _clock.GetElapsedTime(prior.Start, start);
            if (elapsed < TimeSpan.Zero || elapsed >= prior.Budget) budget = TimeSpan.Zero;
            else if (prior.Budget - elapsed < budget) return prior;
        }
        return new(start, budget, observed, count);
    }

    // Keep the pending read alive through both transitions; a genuine later observation can recover
    // without reconnecting, re-reading an account or changing the collector/history snapshot.
    private async ValueTask<bool> WaitForCodexAsync(Task<bool> next, CodexReceiptAge age, CancellationToken stop)
    {
        while (age.HasReading && !stop.IsCancellationRequested)
        {
            var wait = age.UntilTransition();
            if (wait > TimeSpan.Zero)
            {
                try { return await next.WaitAsync(wait, _clock, stop); }
                catch (TimeoutException) when (!next.IsFaulted) { }
            }
            if (stop.IsCancellationRequested) break;
            Snapshot = age.Project();
            ConnectionState = Snapshot is null ? MetricConnectionState.Waiting : MetricConnectionState.Connected;
            Notify();
        }
        return await next;
    }

    private async ValueTask<bool> WaitForUpdateAsync(
        Task<bool> next, DisplayDeadline deadline, CancellationToken stop)
    {
        // Keep the original monotonic budget and the single outstanding MoveNext.
        // UTC only shortens the budget for a daily counter, never for frame metrics.
        while (!stop.IsCancellationRequested)
        {
            var elapsed = _clock.GetElapsedTime(deadline.Start);
            if (elapsed < TimeSpan.Zero || elapsed >= deadline.Budget) break;
            var wait = deadline.Budget - elapsed;
            if (deadline.DailyReceipt is not null && wait > DailyClockCheck) wait = DailyClockCheck;
            try
            {
                var received = await next.WaitAsync(wait, _clock);
                // After a pause the pipe can win the race with a delayed timer callback.
                if (!received || _clock.GetElapsedTime(deadline.Start) < deadline.Budget) return received;
                break;
            }
            catch (TimeoutException) when (!next.IsFaulted)
            {
                if (deadline.DailyReceipt is not { } observed) break;
                var now = _clock.GetUtcNow();
                if (now < observed || now.UtcDateTime.Date != observed.UtcDateTime.Date ||
                    now - observed >= OpenRouterDaily.MaxReceiptAge) break;
            }
        }
        // Expire only the display. Keep the descriptor, the pipe and the pending read.
        // A subsequent frame can recover without a new subscription or a fabricated sample.
        if (!stop.IsCancellationRequested)
        {
            Snapshot = null;
            ConnectionState = MetricConnectionState.Waiting;
            Notify();
        }
        return await next;
    }

    private void Notify()
    {
        if (Updated is not { } updated) return;
        foreach (Action<MetricSubscription> consumer in updated.GetInvocationList())
        {
            try { consumer(this); }
            catch (Exception) { Debug.WriteLine($"Metric component update failed for {MetricId}."); }
        }
    }
}

internal sealed class MetricConnectionAttempt
{
    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _attempt;
    private bool _available;
    private long _generation;

    public async Task ConnectAsync(Func<CancellationToken, Task> connect, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TaskCompletionSource<bool>? attempt;
        bool owner = false;
        long generation;
        lock (_gate)
        {
            generation = _generation;
            attempt = _available ? null : _attempt;
            if (!_available && attempt is null)
            {
                attempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _attempt = attempt;
                owner = true;
            }
        }

        if (attempt is not null && !owner)
        {
            if (!await attempt.Task.WaitAsync(cancellationToken))
                throw new IOException("TelemetryService connection attempt failed.");
            lock (_gate)
            {
                if (!_available || generation != _generation)
                    throw new IOException("TelemetryService availability changed.");
            }
        }

        bool succeeded = false;
        bool callerCancelled = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await connect(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            succeeded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            callerCancelled = true;
            throw;
        }
        finally
        {
            if (owner)
            {
                bool release;
                lock (_gate)
                {
                    release = succeeded && generation == _generation;
                    if (ReferenceEquals(_attempt, attempt))
                    {
                        _attempt = null;
                        _available = release;
                    }
                }
                attempt!.TrySetResult(release);
            }
            else if (!succeeded && !callerCancelled)
            {
                lock (_gate)
                {
                    if (generation == _generation)
                    {
                        _available = false;
                        _generation++;
                    }
                }
            }
        }
    }

    public void MarkUnavailable()
    {
        lock (_gate)
        {
            _available = false;
            _generation++;
        }
    }
}
