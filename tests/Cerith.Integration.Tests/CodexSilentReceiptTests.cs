#nullable enable
using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class CodexSilentReceiptTests
{
    [TestMethod]
    [DataRow("primary")]
    [DataRow("secondary")]
    public async Task SilentPercentKeepsItsObservationThenDisappearsAndRecovers(string slot)
    {
        using var session = new ReceiptPipe(slot);
        try
        {
            await session.Open();
            var observed = session.Clock.GetUtcNow();
            var fresh = await session.Send(observed, 0);
            Assert.AreEqual(MetricState.Fresh, fresh!.State);
            var first = await session.Timer();
            Assert.AreEqual(TimeSpan.FromMinutes(2), first.Due);
            session.Clock.Advance(first.Due);
            first.Fire();
            var stale = await session.ReadSnapshot();
            Assert.AreEqual(MetricState.Stale, stale!.State);
            Assert.AreEqual(observed, stale.ObservedAt);
            Assert.AreEqual(0d, stale.Value!.Value.AsDouble());
            Assert.AreEqual(TimeSpan.FromHours(5), stale.WindowDuration);

            var last = await session.Timer();
            Assert.AreEqual(TimeSpan.FromMinutes(13), last.Due);
            session.Clock.Advance(last.Due);
            last.Fire();
            Assert.IsNull(await session.ReadSnapshot());
            Assert.IsNull(await session.Send(observed, 0));
            Assert.AreEqual(MetricState.Fresh, (await session.Send(session.Clock.GetUtcNow(), 62))!.State);
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task RepeatedReceiptAndProviderStaleCannotRenewFreshness()
    {
        using var session = new ReceiptPipe("primary");
        try
        {
            await session.Open();
            session.Clock.Advance(TimeSpan.FromHours(1));
            var observed = session.Clock.GetUtcNow().AddSeconds(-119);
            Assert.AreEqual(MetricState.Fresh, (await session.Send(observed, 72))!.State);
            var first = await session.Timer();
            Assert.AreEqual(TimeSpan.FromSeconds(1), first.Due);
            session.Clock.Advance(first.Due);
            session.Clock.AdjustUtc(TimeSpan.FromSeconds(-50));
            var stale = await session.Send(observed, 72);
            Assert.AreEqual(MetricState.Stale, stale!.State);
            Assert.AreEqual(observed, stale.ObservedAt);
            var next = session.Clock.GetUtcNow();
            Assert.AreEqual(MetricState.Stale, (await session.Send(next, 53, MetricState.Stale))!.State);
            Assert.AreEqual(MetricState.Stale, (await session.Send(next, 53))!.State);
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task ExpiredOrFutureInputsDoNotFlashAndCancelReleasesTheTimer()
    {
        using var session = new ReceiptPipe("secondary");
        try
        {
            await session.Open();
            var now = session.Clock.GetUtcNow();
            Assert.IsNull(await session.Send(now.AddMinutes(-15), 95));
            Assert.IsNull(await session.Send(now.AddDays(1), 95));
            var stale = await session.Send(now.AddMinutes(-3), 34);
            Assert.AreEqual(MetricState.Stale, stale!.State);
            var timer = await session.Timer();
            Assert.AreEqual(TimeSpan.FromMinutes(12), timer.Due);
            await session.Stop();
            await timer.Disposed.WaitAsync(session.Token);
            timer.Fire();
            Assert.IsNull(session.Reading.Snapshot);
            Assert.IsFalse(session.Updates.Reader.TryRead(out _));
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task EarlierOrInvalidPercentageCannotReplaceTheLatestObservation()
    {
        using var session = new ReceiptPipe("primary");
        try
        {
            await session.Open();
            var now = session.Clock.GetUtcNow();
            Assert.AreEqual(72d, (await session.Send(now, 72))!.Value!.Value.AsDouble());
            Assert.IsNull(await session.Send(now.AddSeconds(-1), 93));
            Assert.IsNull(await session.Send(now, 101));
            Assert.IsNull(await session.Send(now, -1));
            session.Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.AreEqual(0d, (await session.Send(session.Clock.GetUtcNow(), 0))!.Value!.Value.AsDouble());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task ConflictingPercentageForOneObservationIsWithdrawnUntilALaterOne()
    {
        using var session = new ReceiptPipe("primary");
        try
        {
            await session.Open();
            var observed = session.Clock.GetUtcNow();
            Assert.AreEqual(72d, (await session.Send(observed, 72))!.Value!.Value.AsDouble());
            Assert.AreEqual(72d, (await session.Send(observed, 72))!.Value!.Value.AsDouble());
            Assert.IsNull(await session.Send(observed, 93));
            session.Clock.Advance(TimeSpan.FromSeconds(1));
            Assert.AreEqual(93d, (await session.Send(session.Clock.GetUtcNow(), 93))!.Value!.Value.AsDouble());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    [DataRow(MetricState.Unavailable, "reset_elapsed")]
    [DataRow(MetricState.Error, "response_invalid")]
    [DataRow(MetricState.Stopped, null)]
    public async Task WithdrawnReceiptCannotReappearInTheSamePipe(MetricState state, string? code)
    {
        using var session = new ReceiptPipe("primary");
        try
        {
            await session.Open();
            var observed = session.Clock.GetUtcNow();
            Assert.AreEqual(34d, (await session.Send(observed, 34))!.Value!.Value.AsDouble());
            var activeTimer = await session.Timer();
            session.Clock.Advance(TimeSpan.FromMinutes(1));
            var withdrawnAt = session.Clock.GetUtcNow();
            var withdrawn = await session.Send(withdrawnAt, null, state, code);
            Assert.AreEqual(state, withdrawn!.State);
            Assert.IsNull(withdrawn.Value);
            await activeTimer.Disposed.WaitAsync(session.Token);
            Assert.IsNull(await session.Send(observed, 34));
            Assert.IsNull(await session.Send(observed.AddSeconds(1), 92));
            Assert.IsNull(await session.Send(withdrawnAt, 87));
            session.Clock.Advance(TimeSpan.FromSeconds(1));
            var fresh = await session.Send(session.Clock.GetUtcNow(), 0);
            Assert.AreEqual(MetricState.Fresh, fresh!.State);
            Assert.AreEqual(0d, fresh.Value!.Value.AsDouble());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task WithdrawalAfterClockRollbackCannotRenewAnOlderTimestamp()
    {
        using var session = new ReceiptPipe("secondary");
        try
        {
            await session.Open();
            session.Clock.Advance(TimeSpan.FromMinutes(6));
            var observed = session.Clock.GetUtcNow();
            Assert.AreEqual(20d, (await session.Send(observed, 20))!.Value!.Value.AsDouble());
            _ = await session.Timer(); // Complete the timer setup before changing UTC.
            session.Clock.AdjustUtc(TimeSpan.FromMinutes(-2));
            Assert.AreEqual(MetricState.Unavailable,
                (await session.Send(session.Clock.GetUtcNow(), null, MetricState.Unavailable))!.State);
            Assert.IsNull(await session.Send(session.Clock.GetUtcNow(), 34));
            session.Clock.Advance(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
            Assert.IsNull(await session.Send(observed, 20));
            Assert.AreEqual(19d, (await session.Send(session.Clock.GetUtcNow(), 19))!.Value!.Value.AsDouble());

            // Leave a genuine display-clear notification queued while the first pipe is still open.
            var activeTimer = await session.Timer();
            session.Clock.AdjustUtc(-activeTimer.Due - TimeSpan.FromMinutes(1));
            session.Clock.Advance(activeTimer.Due);
            activeTimer.Fire();
            Assert.IsTrue(await session.Updates.Reader.WaitToReadAsync(session.Token));
            Assert.IsTrue(session.Updates.Reader.TryPeek(out var waiting));
            Assert.AreEqual(MetricConnectionState.Waiting, waiting.State);
            Assert.IsNull(waiting.Snapshot);

            // The same subscriber can reconnect and accept the first current receipt despite a lower UTC.
            await session.Reconnect();
            var fresh = await session.Send(session.Clock.GetUtcNow(), 51);
            Assert.AreEqual(MetricState.Fresh, fresh!.State);
            Assert.AreEqual(51d, fresh.Value!.Value.AsDouble());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task QueuedWithdrawalAfterClockRollbackClearsWithoutFencingOffNewReading()
    {
        using var session = new ReceiptPipe("primary");
        try
        {
            await session.Open();
            session.Clock.Advance(TimeSpan.FromHours(1));
            var observed = session.Clock.GetUtcNow();
            Assert.AreEqual(72d, (await session.Send(observed, 72))!.Value!.Value.AsDouble());
            var activeTimer = await session.Timer();

            session.Clock.Advance(TimeSpan.FromMinutes(1));
            var queuedAt = session.Clock.GetUtcNow();
            // Deliver the queued withdrawal after UTC rolls back, before the original value goes stale.
            session.Clock.AdjustUtc(TimeSpan.FromSeconds(-90));
            var withdrawn = await session.Send(queuedAt, null, MetricState.Unavailable, "reset_elapsed");
            Assert.AreEqual(MetricState.Unavailable, withdrawn!.State);
            Assert.IsNull(withdrawn.Value);
            await activeTimer.Disposed.WaitAsync(session.Token);

            session.Clock.Advance(TimeSpan.FromMinutes(1));
            var reacquiredAt = session.Clock.GetUtcNow();
            Assert.IsTrue(observed < reacquiredAt && reacquiredAt < queuedAt);
            Assert.IsNull(await session.Send(observed, 72)); // No longer future-dated, but still retired.
            var fresh = await session.Send(reacquiredAt, 19);
            Assert.AreEqual(MetricState.Fresh, fresh!.State);
            Assert.AreEqual(reacquiredAt, fresh.ObservedAt);
            Assert.AreEqual(19d, fresh.Value!.Value.AsDouble());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    [DataRow("primary", 5)]
    [DataRow("secondary", 168)]
    public async Task SilentResetExpiresAtReportedBoundaryWithoutRefillAndRecovers(string slot, int windowHours)
    {
        using var session = new ReceiptPipe(slot, reset: true);
        try
        {
            await session.Open();
            var observed = session.Clock.GetUtcNow();
            var boundary = observed.AddSeconds(3);
            var fresh = await session.SendReset(observed, boundary, windowHours);
            Assert.AreEqual(boundary, fresh!.Value!.Value.AsDateTimeOffset());
            Assert.AreEqual(TimeSpan.FromHours(windowHours), fresh.WindowDuration);
            var timer = await session.Timer();
            Assert.AreEqual(TimeSpan.FromSeconds(3), timer.Due);
            session.Clock.Advance(timer.Due);
            session.Clock.AdjustUtc(TimeSpan.FromSeconds(-1));
            timer.Fire();
            Assert.IsNull(await session.ReadSnapshot());
            Assert.IsNull(await session.SendReset(observed, boundary, windowHours));
            var later = session.Clock.GetUtcNow();
            var newBoundary = later.AddHours(windowHours);
            Assert.AreEqual(newBoundary, (await session.SendReset(later, newBoundary, windowHours))!.Value!.Value.AsDateTimeOffset());
        }
        finally { await session.Stop(); }
    }

    [TestMethod]
    public async Task OneWindowReachingItsBoundaryDoesNotClearTheOtherOrRenewItsReceipt()
    {
        using var primary = new ReceiptPipe("primary", reset: true);
        using var secondary = new ReceiptPipe("secondary", reset: true);
        try
        {
            await primary.Open();
            await secondary.Open();
            var first = primary.Clock.GetUtcNow();
            var second = secondary.Clock.GetUtcNow();
            var weekly = second.AddDays(7);
            await primary.SendReset(first, first.AddSeconds(3), 5);
            await secondary.SendReset(second, weekly, 168);
            var early = await primary.Timer();
            var later = await secondary.Timer();
            primary.Clock.Advance(early.Due);
            secondary.Clock.Advance(early.Due);
            early.Fire();
            Assert.IsNull(await primary.ReadSnapshot());
            Assert.AreEqual(weekly, secondary.Reading.Snapshot!.Value!.Value.AsDateTimeOffset());
            Assert.AreEqual(MetricState.Fresh, secondary.Reading.Snapshot.State);
            Assert.AreEqual(TimeSpan.FromMinutes(2), later.Due);
            secondary.Clock.Advance(later.Due - early.Due);
            later.Fire();
            var stale = await secondary.ReadSnapshot();
            Assert.AreEqual(MetricState.Stale, stale!.State);
            Assert.AreEqual(second, stale.ObservedAt);
            var expires = await secondary.Timer();
            Assert.AreEqual(TimeSpan.FromMinutes(13), expires.Due);
            secondary.Clock.Advance(expires.Due);
            expires.Fire();
            Assert.IsNull(await secondary.ReadSnapshot());
            Assert.IsNull(await secondary.SendReset(second, weekly, 168));
        }
        finally { await primary.Stop(); await secondary.Stop(); }
    }

    [TestMethod]
    public async Task AlreadyPastOrWithdrawnResetCannotBecomeFreshOnDuplicate()
    {
        using var session = new ReceiptPipe("primary", reset: true);
        try
        {
            await session.Open();
            var now = session.Clock.GetUtcNow();
            Assert.IsNull(await session.SendReset(now.AddSeconds(-5), now, 5));
            session.Clock.Advance(TimeSpan.FromSeconds(1));
            var updated = session.Clock.GetUtcNow();
            var future = updated.AddHours(5);
            Assert.AreEqual(future, (await session.SendReset(updated, future, 5))!.Value!.Value.AsDateTimeOffset());
            var withdrawn = await session.SendReset(updated, null, 5);
            Assert.AreEqual(MetricState.Unavailable, withdrawn!.State);
            Assert.IsNull(await session.SendReset(updated, future, 5));
        }
        finally { await session.Stop(); }
    }

    private sealed class ReceiptPipe(string slot, bool reset = false) : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _watch = new(TimeSpan.FromSeconds(6));
        private readonly string _name = "Cerith.Codex.Test." + Guid.NewGuid().ToString("N");
        private readonly MetricId _id = new($"ai.codex.quota.{slot}.{(reset ? "reset" : "remaining")}");
        private NamedPipeServerStream? _server;
        private Task? _loop;
        public MetricSubscriptionTests.FrameClock Clock { get; } = new(allowUtc: true);
        public Channel<(MetricConnectionState State, MetricSnapshot? Snapshot)> Updates { get; } =
            Channel.CreateUnbounded<(MetricConnectionState, MetricSnapshot?)>();
        public MetricSubscription Reading { get; private set; } = null!;
        public CancellationToken Token => _watch.Token;
        private NamedPipeServerStream Peer() => new(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        public async Task Open()
        {
            _server = Peer();
            Reading = new(_id, new(), _name, Clock);
            Reading.Updated += row => Updates.Writer.TryWrite((row.ConnectionState, row.Snapshot));
            _loop = Reading.RunAsync(_stop.Token);
            await Accept();
        }
        public async Task Reconnect()
        {
            _server!.Dispose();
            // A valueless Waiting notification can belong to the still-connected pipe.
            while (true)
            {
                var update = await Updates.Reader.ReadAsync(Token);
                Assert.IsNull(update.Snapshot);
                if (update.State == MetricConnectionState.Unavailable) break;
                Assert.AreEqual(MetricConnectionState.Waiting, update.State);
            }
            _server = Peer();
            await Accept();
        }
        private async Task Accept()
        {
            await _server!.WaitForConnectionAsync(Token);
            Assert.AreEqual(_id, await MetricIpcProtocol.ReadSubscribeAsync(_server, Token));
            await MetricIpcProtocol.WriteAcceptedAsync(_server,
                reset ? new(_id, "Ordinary reset", "timestamp", MetricValueKind.DateTimeOffset) :
                new(_id, "Ordinary remaining", "quota_remaining", MetricValueKind.Double, unit: "%"), Token);
            var update = await Updates.Reader.ReadAsync(Token);
            Assert.AreEqual(MetricConnectionState.Waiting, update.State);
            Assert.IsNull(update.Snapshot);
        }
        public async Task<MetricSnapshot?> Send(DateTimeOffset observed, double? value,
            MetricState state = MetricState.Fresh, string? errorCode = null)
        {
            await MetricIpcProtocol.WriteSnapshotAsync(_server!, new MetricSnapshot(_id,
                value is double percentage ? MetricValue.From(percentage) : null,
                observed, state, value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
                "Codex.Usage.ReadOnly.v1", errorCode)
                { WindowDuration = TimeSpan.FromHours(5) }, Token);
            return await ReadSnapshot();
        }
        public async Task<MetricSnapshot?> SendReset(DateTimeOffset observed, DateTimeOffset? boundary, int windowHours)
        {
            await MetricIpcProtocol.WriteSnapshotAsync(_server!, new MetricSnapshot(_id,
                boundary is { } time ? MetricValue.From(time) : null, observed,
                boundary.HasValue ? MetricState.Fresh : MetricState.Unavailable,
                boundary.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown, CodexReceiptLifetime.Source)
                { WindowDuration = TimeSpan.FromHours(windowHours) }, Token);
            return await ReadSnapshot();
        }
        public async Task<MetricSnapshot?> ReadSnapshot()
        {
            var update = await Updates.Reader.ReadAsync(Token);
            Assert.AreEqual(update.Snapshot is null ? MetricConnectionState.Waiting : MetricConnectionState.Connected,
                update.State);
            return update.Snapshot;
        }
        public async Task<MetricSubscriptionTests.FrameClock.Deadline> Timer() => await Clock.Next(Token);
        public async Task Stop()
        {
            _stop.Cancel();
            if (_loop is not null) await _loop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        public void Dispose() { _server?.Dispose(); _watch.Dispose(); _stop.Dispose(); }
    }
}
