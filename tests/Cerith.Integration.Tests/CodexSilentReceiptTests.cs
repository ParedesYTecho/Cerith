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
            var stale = await session.Updates.Reader.ReadAsync(session.Token);
            Assert.AreEqual(MetricState.Stale, stale!.State);
            Assert.AreEqual(observed, stale.ObservedAt);
            Assert.AreEqual(0d, stale.Value!.Value.AsDouble());
            Assert.AreEqual(TimeSpan.FromHours(5), stale.WindowDuration);

            var last = await session.Timer();
            Assert.AreEqual(TimeSpan.FromMinutes(13), last.Due);
            session.Clock.Advance(last.Due);
            last.Fire();
            Assert.IsNull(await session.Updates.Reader.ReadAsync(session.Token));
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

    private sealed class ReceiptPipe(string slot) : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenSource _watch = new(TimeSpan.FromSeconds(6));
        private readonly string _name = "Cerith.Codex.Test." + Guid.NewGuid().ToString("N");
        private readonly MetricId _id = new($"ai.codex.quota.{slot}.remaining");
        private NamedPipeServerStream? _server;
        private Task? _loop;
        public MetricSubscriptionTests.FrameClock Clock { get; } = new(allowUtc: true);
        public Channel<MetricSnapshot?> Updates { get; } = Channel.CreateUnbounded<MetricSnapshot?>();
        public MetricSubscription Reading { get; private set; } = null!;
        public CancellationToken Token => _watch.Token;
        public async Task Open()
        {
            _server = new(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            Reading = new(_id, new(), _name, Clock);
            Reading.Updated += row => Updates.Writer.TryWrite(row.Snapshot);
            _loop = Reading.RunAsync(_stop.Token);
            await _server.WaitForConnectionAsync(Token);
            Assert.AreEqual(_id, await MetricIpcProtocol.ReadSubscribeAsync(_server, Token));
            await MetricIpcProtocol.WriteAcceptedAsync(_server,
                new(_id, "Ordinary remaining", "quota_remaining", MetricValueKind.Double, unit: "%"), Token);
            Assert.IsNull(await Updates.Reader.ReadAsync(Token));
        }
        public async Task<MetricSnapshot?> Send(DateTimeOffset observed, double value, MetricState state = MetricState.Fresh)
        {
            await MetricIpcProtocol.WriteSnapshotAsync(_server!, new MetricSnapshot(_id, MetricValue.From(value),
                observed, state, MetricConfidence.Measured, "Codex.Usage.ReadOnly.v1")
                { WindowDuration = TimeSpan.FromHours(5) }, Token);
            return await Updates.Reader.ReadAsync(Token);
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
