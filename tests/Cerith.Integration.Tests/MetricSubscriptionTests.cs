#nullable enable

using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class MetricSubscriptionTests
{
    [TestMethod]
    public async Task AbsentServiceHasOneAttemptAndFailureReleasesFollowersForRecovery()
    {
        var gate = new MetricConnectionAttempt();
        var release = Signal();
        var calls = 0;
        Task Connect(CancellationToken token) { Interlocked.Increment(ref calls); return release.Task.WaitAsync(token); }
        var owner = gate.ConnectAsync(Connect, CancellationToken.None);
        var followers = Enumerable.Range(0, 12).Select(_ => gate.ConnectAsync(Connect, CancellationToken.None)).ToArray();
        Assert.AreEqual(1, calls);
        Assert.IsTrue(followers.All(task => !task.IsCompleted));
        release.SetException(new IOException("absent"));
        await Assert.ThrowsAsync<IOException>(() => owner);
        foreach (var follower in followers) await Assert.ThrowsAsync<IOException>(() => follower);
        Assert.AreEqual(1, calls);

        await gate.ConnectAsync(_ => { calls++; return Task.CompletedTask; }, CancellationToken.None);
        await gate.ConnectAsync(_ => { calls++; return Task.CompletedTask; }, CancellationToken.None);
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public async Task AcceptanceReleasesDistinctIdConnections()
    {
        var gate = new MetricConnectionAttempt();
        var release = Signal();
        var calls = 0;
        Task Connect(CancellationToken token) { Interlocked.Increment(ref calls); return release.Task.WaitAsync(token); }
        var owner = gate.ConnectAsync(Connect, CancellationToken.None);
        var follower = gate.ConnectAsync(Connect, CancellationToken.None);
        Assert.AreEqual(1, calls);
        release.SetResult();
        await Task.WhenAll(owner, follower).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task CancellingFollowerDoesNotCancelOwnerOrOtherFollowers()
    {
        var gate = new MetricConnectionAttempt();
        var release = Signal();
        var calls = 0;
        Task Connect(CancellationToken token) { Interlocked.Increment(ref calls); return release.Task.WaitAsync(token); }
        var owner = gate.ConnectAsync(Connect, CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var cancelled = gate.ConnectAsync(Connect, stop.Token);
        var live = gate.ConnectAsync(Connect, CancellationToken.None);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        Assert.IsFalse(owner.IsCompleted);
        release.SetResult();
        await Task.WhenAll(owner, live).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task CancellingOwnerReleasesFollowerAndAllowsNextAttempt()
    {
        var gate = new MetricConnectionAttempt();
        using var stop = new CancellationTokenSource();
        var release = Signal();
        var owner = gate.ConnectAsync(token => release.Task.WaitAsync(token), stop.Token);
        var follower = gate.ConnectAsync(_ => throw new AssertFailedException("Follower attempted connection."), CancellationToken.None);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => owner);
        await Assert.ThrowsAsync<IOException>(() => follower);
        await gate.ConnectAsync(_ => Task.CompletedTask, CancellationToken.None);
    }

    [TestMethod]
    public async Task OldSuccessCannotReleaseFollowersAfterConnectionLoss()
    {
        var gate = new MetricConnectionAttempt();
        var release = Signal();
        var owner = gate.ConnectAsync(_ => release.Task, CancellationToken.None);
        var follower = gate.ConnectAsync(_ => throw new AssertFailedException("Old success released a follower."), CancellationToken.None);
        gate.MarkUnavailable();
        release.SetResult();
        await owner;
        await Assert.ThrowsAsync<IOException>(() => follower);
        var newRelease = Signal();
        var newOwner = gate.ConnectAsync(_ => newRelease.Task, CancellationToken.None);
        var newFollower = gate.ConnectAsync(_ => Task.CompletedTask, CancellationToken.None);
        Assert.IsFalse(newFollower.IsCompleted);
        newRelease.SetResult();
        await Task.WhenAll(newOwner, newFollower).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task OldIndependentFailureCannotInvalidateNewAvailability()
    {
        var gate = new MetricConnectionAttempt();
        await gate.ConnectAsync(_ => Task.CompletedTask, CancellationToken.None);
        var oldRelease = Signal();
        var old = gate.ConnectAsync(_ => oldRelease.Task, CancellationToken.None);
        gate.MarkUnavailable();
        await gate.ConnectAsync(_ => Task.CompletedTask, CancellationToken.None);
        oldRelease.SetException(new IOException("old connection"));
        await Assert.ThrowsAsync<IOException>(() => old);
        var hold = Signal();
        var current = gate.ConnectAsync(_ => hold.Task, CancellationToken.None);
        var independentlyEntered = false;
        await gate.ConnectAsync(_ => { independentlyEntered = true; return Task.CompletedTask; }, CancellationToken.None);
        Assert.IsTrue(independentlyEntered);
        hold.SetResult();
        await current;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CancelledIndependentConnectionDoesNotInvalidateHealthyAvailability(bool cancelDuringConnect)
    {
        var gate = new MetricConnectionAttempt();
        await gate.ConnectAsync(_ => Task.CompletedTask, CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var pending = Signal();
        if (!cancelDuringConnect) stop.Cancel();
        var cancelled = gate.ConnectAsync(token => pending.Task.WaitAsync(token), stop.Token);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        var hold = Signal();
        var current = gate.ConnectAsync(_ => hold.Task, CancellationToken.None);
        var entered = false;
        var independent = gate.ConnectAsync(_ => { entered = true; return Task.CompletedTask; }, CancellationToken.None);
        Assert.IsTrue(entered);
        hold.SetResult();
        await Task.WhenAll(current, independent).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [TestMethod]
    public async Task TwoRenderersShareOneAcceptedPipeAndDifferentIdsKeepIndependentPipes()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var name = Name();
        using var peerA = Peer(name);
        using var peerB = Peer(name);
        var idA = new MetricId("example.percent");
        var idB = new MetricId("Example.percent");
        var descriptor = Descriptor(idA);
        var acceptedCount = 0;
        var acceptA = Accept(peerA, descriptor, stop.Token, () => Interlocked.Increment(ref acceptedCount));
        var acceptB = Accept(peerB, null, stop.Token, () => Interlocked.Increment(ref acceptedCount));
        var subscriptions = MetricSubscription.ForDistinctMetrics([idA, new(idA.Value), idB], new(), name);
        Assert.AreEqual(2, subscriptions.Length);
        var a = subscriptions.Single(item => item.MetricId == idA);
        var b = subscriptions.Single(item => item.MetricId == idB);
        var spec = new MetricPresentationSpec(idA, "0.0");
        var barSpec = new MetricRangeSpec(spec, 0, 100);
        var text = Signal();
        var bar = Signal();
        var ring = Signal();
        var independent = Signal();
        Action<MetricSubscription> renderText = state =>
        {
            if (state.Snapshot is null) return;
            Assert.AreEqual("42.0 %", MetricPresentation.Create(spec, state).ValueText);
            Assert.AreEqual("Example", state.Descriptor?.DisplayName);
            text.TrySetResult();
        };
        a.Updated += renderText;
        a.Updated += state =>
        {
            if (state.Snapshot is null) return;
            Assert.AreEqual(0.42, MetricRangePresentation.Create(barSpec, state.Descriptor, state.Snapshot).FillFraction);
            bar.TrySetResult();
        };
        a.Updated += state =>
        {
            if (state.Snapshot is null) return;
            Assert.AreEqual(0.42, MetricRangePresentation.Create(barSpec, state.Descriptor, state.Snapshot).FillFraction);
            ring.TrySetResult();
        };
        b.Updated += state => { if (state.Snapshot is not null) independent.TrySetResult(); };
        var run = Task.WhenAll(subscriptions.Select(item => item.RunAsync(stop.Token)));
        try
        {
            Assert.AreEqual(idA, await acceptA.WaitAsync(stop.Token));
            Assert.AreEqual(idB, await acceptB.WaitAsync(stop.Token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => a.RunAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peerA, Snapshot(idA, 42), stop.Token);
            await Task.WhenAll(text.Task, bar.Task, ring.Task).WaitAsync(stop.Token);
            Assert.IsFalse(independent.Task.IsCompleted);
            await MetricIpcProtocol.WriteSnapshotAsync(peerB, Snapshot(idB, 8), stop.Token);
            await independent.Task.WaitAsync(stop.Token);
            Assert.AreEqual(2, acceptedCount);
            Assert.AreEqual(42d, a.Snapshot!.Value!.Value.AsDouble());
            Assert.AreEqual(8d, b.Snapshot!.Value!.Value.AsDouble());
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
        Assert.IsNull(a.Snapshot);
        Assert.IsNull(a.Descriptor);
    }

    [TestMethod]
    public async Task ConsumerRemovalAndFailureDoNotReconnectOrBreakAnotherConsumer()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var name = Name();
        using var peer = Peer(name);
        var id = new MetricId("example.percent");
        var accepted = Accept(peer, Descriptor(id), stop.Token);
        var subscription = MetricSubscription.ForDistinctMetrics([id, id], new(), name).Single();
        var removedCalls = 0;
        Action<MetricSubscription> removed = state => { if (state.Snapshot is not null) removedCalls++; };
        subscription.Updated += removed;
        subscription.Updated += _ => throw new InvalidOperationException("renderer failure");
        var first = Signal();
        var second = Signal();
        subscription.Updated += state =>
        {
            if (state.Snapshot?.Value?.AsDouble() == 1) first.TrySetResult();
            if (state.Snapshot?.Value?.AsDouble() == 2) second.TrySetResult();
        };
        var run = subscription.RunAsync(stop.Token);
        try
        {
            await accepted.WaitAsync(stop.Token);
            await MetricIpcProtocol.WriteSnapshotAsync(peer, Snapshot(id, 1), stop.Token);
            await first.Task.WaitAsync(stop.Token);
            subscription.Updated -= removed;
            await MetricIpcProtocol.WriteSnapshotAsync(peer, Snapshot(id, 2), stop.Token);
            await second.Task.WaitAsync(stop.Token);
            Assert.AreEqual(1, removedCalls);
            Assert.AreEqual(MetricConnectionState.Connected, subscription.ConnectionState);
            Assert.IsFalse(run.IsCompleted);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    public async Task CleanEofRebindsBothConsumersThroughDescriptorFreeAndLateMetadata()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var name = Name();
        var id = new MetricId("example.percent");
        using var firstPeer = Peer(name);
        var accepted = Accept(firstPeer, Descriptor(id), stop.Token);
        var subscription = new MetricSubscription(id, new(), name);
        var firstValue = Signal();
        var unavailable = Signal();
        var fallback = Signal();
        var late = Signal();
        var barLate = Signal();
        var spec = new MetricPresentationSpec(id, "0.0");
        subscription.Updated += state =>
        {
            if (state.ConnectionState == MetricConnectionState.Unavailable) unavailable.TrySetResult();
            if (state.Snapshot is not { } snapshot) return;
            if (snapshot.Value?.AsDouble() == 1) firstValue.TrySetResult();
            if (snapshot.Value?.AsDouble() == 2)
            {
                Assert.IsNull(state.Descriptor);
                Assert.AreEqual("2.0", MetricPresentation.Create(spec, state).ValueText);
                fallback.TrySetResult();
            }
            if (snapshot.Value?.AsDouble() == 3)
            {
                Assert.AreEqual("Late", state.Descriptor?.DisplayName);
                Assert.AreEqual("3.0 units", MetricPresentation.Create(spec, state).ValueText);
                late.TrySetResult();
            }
        };
        subscription.Updated += state =>
        {
            if (state.Snapshot?.Value?.AsDouble() != 3) return;
            Assert.AreEqual("Late", state.Descriptor?.DisplayName);
            Assert.AreEqual(0.3, MetricRangePresentation.Create(new(spec, 0, 10), state.Descriptor, state.Snapshot).FillFraction);
            barLate.TrySetResult();
        };
        var run = subscription.RunAsync(stop.Token);
        try
        {
            await accepted.WaitAsync(stop.Token);
            await MetricIpcProtocol.WriteSnapshotAsync(firstPeer, Snapshot(id, 1), stop.Token);
            await firstValue.Task.WaitAsync(stop.Token);
            firstPeer.Dispose();
            await unavailable.Task.WaitAsync(stop.Token);
            Assert.IsNull(subscription.Snapshot);
            using var secondPeer = Peer(name);
            await Accept(secondPeer, null, stop.Token).WaitAsync(stop.Token);
            var waiting = Signal();
            Action<MetricSubscription> onWaiting = state =>
            {
                if (state.ConnectionState != MetricConnectionState.Waiting) return;
                Assert.IsNull(state.Descriptor);
                Assert.IsNull(state.Snapshot);
                waiting.TrySetResult();
            };
            // Acceptance can have reached the consumer before the server's write continuation resumes.
            subscription.Updated += onWaiting;
            onWaiting(subscription);
            await waiting.Task.WaitAsync(stop.Token);
            await MetricIpcProtocol.WriteSnapshotAsync(secondPeer, Snapshot(id, 2), stop.Token);
            await fallback.Task.WaitAsync(stop.Token);
            var descriptor = new MetricDescriptor(id, "Late", "count", MetricValueKind.Double, unit: "units");
            await MetricIpcProtocol.WriteSnapshotAsync(secondPeer, Snapshot(id, 3), descriptor, stop.Token);
            await Task.WhenAll(late.Task, barLate.Task).WaitAsync(stop.Token);
            subscription.Updated -= onWaiting;
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow("game.fps.display", "rate", "FPS")]
    [DataRow("game.frametime.display", "duration", "ms")]
    [DataRow("game.fps.display.p01", "rate", "FPS")]
    [DataRow("game.fps.display.interval", "rate", "FPS")]
    [DataRow("game.frametime.display.interval", "duration", "ms")]
    [DataRow("game.frametime.display.interval.max", "duration", "ms")]
    public async Task SilentMeasuredFrameClearsBothConsumersAndRecoversOnTheSamePipe(
        string metric, string semantic, string unit)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observedInterval = metric.Contains(".interval", StringComparison.Ordinal);
        var clock = new FrameClock(observedInterval);
        var id = new MetricId(metric);
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, new(id, "Frames", semantic, MetricValueKind.Double, unit: unit), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var spec = new MetricPresentationSpec(id, "0");
        var trend = new MetricSparklineSequence(new(spec, 0, 100));
        var updates = Channel.CreateUnbounded<MetricPresentationResult>();
        subscription.Updated += row =>
        {
            trend.Apply(row.Descriptor, row.Snapshot);
            // Time spent painting counts against the same budget.
            if (row.Snapshot?.Value?.AsDouble() == 42) clock.Advance(TimeSpan.FromMilliseconds(100));
        };
        subscription.Updated += row => updates.Writer.TryWrite(MetricPresentation.Create(spec, row));
        var run = subscription.RunAsync(stop.Token);
        Task Send(double amount) => MetricIpcProtocol.WriteSnapshotAsync(peer,
            new(id, MetricValue.From(amount), observedInterval ? clock.GetUtcNow() : DateTimeOffset.UnixEpoch, MetricState.Fresh,
                MetricConfidence.Measured, "PresentMon"), stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.AreEqual("Waiting", (await updates.Reader.ReadAsync(stop.Token)).StateText);
            Assert.IsFalse(clock.HasTimer);
            await Send(41);
            var first = await clock.Next(stop.Token);
            Assert.AreEqual(TimeSpan.FromSeconds(2), first.Due);
            Assert.AreEqual("41 " + unit, (await updates.Reader.ReadAsync(stop.Token)).ValueText);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            await Send(42);
            var next = await clock.Next(stop.Token);
            await first.Disposed.WaitAsync(stop.Token);
            Assert.AreEqual(TimeSpan.FromMilliseconds(1900), next.Due);
            Assert.AreEqual("42 " + unit, (await updates.Reader.ReadAsync(stop.Token)).ValueText);
            Assert.AreNotEqual(0, trend.Samples.Count);
            clock.Advance(next.Due);
            next.Fire();
            var cleared = await updates.Reader.ReadAsync(stop.Token);
            Assert.AreEqual("Waiting", cleared.StateText);
            Assert.AreEqual(MetricState.Unavailable, cleared.State);
            Assert.AreEqual("—", cleared.ValueText);
            Assert.AreEqual(0, trend.Samples.Count);
            Assert.IsNull(subscription.Snapshot);
            Assert.AreEqual(id, subscription.Descriptor?.Id);
            Assert.IsFalse(clock.HasTimer);

            await Send(43);
            var recovered = await clock.Next(stop.Token);
            Assert.AreEqual("43 " + unit, (await updates.Reader.ReadAsync(stop.Token)).ValueText);
            Assert.AreEqual(1, trend.Samples.Count);

            // A suspended dispatcher can resume with data before the timer callback runs.
            clock.Advance(TimeSpan.FromSeconds(3));
            await Send(44);
            var resumed = await clock.Next(stop.Token);
            await recovered.Disposed.WaitAsync(stop.Token);
            Assert.AreEqual("Waiting", (await updates.Reader.ReadAsync(stop.Token)).StateText);
            Assert.AreEqual("44 " + unit, (await updates.Reader.ReadAsync(stop.Token)).ValueText);
            Assert.AreEqual(1, trend.Samples.Count);
            stop.Cancel();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            await resumed.Disposed.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(updates.Reader.TryRead(out _));
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1", MetricState.Fresh, MetricConfidence.Measured)]
    [DataRow("game.fps.display.extra", "PresentMon", MetricState.Fresh, MetricConfidence.Measured)]
    [DataRow("game.fps.display", "example", MetricState.Fresh, MetricConfidence.Measured)]
    [DataRow("game.fps.display", "PresentMon", MetricState.Stale, MetricConfidence.Measured)]
    [DataRow("game.fps.display", "PresentMon", MetricState.Fresh, MetricConfidence.Estimated)]
    public void FrameDeadlineDoesNotApplyToOtherMetricsOrStates(
        string id, string source, MetricState state, MetricConfidence confidence)
    {
        Assert.IsFalse(MetricSubscription.IsMeasuredFrame(new(new(id), MetricValue.From(50d),
            DateTimeOffset.UnixEpoch, state, confidence, source)));
    }

    [TestMethod]
    [DataRow("game.fps.display.interval", "rate", "FPS")]
    [DataRow("game.frametime.display.interval.max", "duration", "ms")]
    public async Task IntervalSourceAgeConsumesTheDisplayBudgetAndExpiredRowsNeverFlash(string metric, string semantic, string unit)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        var id = new MetricId(metric);
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, new(id, "Frames", semantic, MetricValueKind.Double, unit: unit), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        Task Send(double amount, double ageMs) => MetricIpcProtocol.WriteSnapshotAsync(peer,
            new(id, MetricValue.From(amount), clock.GetUtcNow() - TimeSpan.FromMilliseconds(ageMs),
                MetricState.Fresh, MetricConfidence.Measured, "PresentMon") { WindowDuration = TimeSpan.FromSeconds(1) }, stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));

            await Send(88, 2100);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);
            await Send(89, -2);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);

            await Send(90, 600);
            Assert.AreEqual(90d, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsDouble());
            var composition = new MetricComposition([new(CompositionKind.Text, metric, "0.0")]);
            var row = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Game).Overview.Single();
            Assert.IsTrue(WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Ai).Details.IsEmpty);
            var rendered = MetricPresentation.Create(new MetricPresentationSpec(new MetricId(row.Id), row.Format), subscription);
            Assert.AreEqual("90.0 " + unit, rendered.ValueText);
            StringAssert.Contains(rendered.StateText, "1\u00a0s\u00a0window");
            var deadline = await clock.Next(stop.Token);
            Assert.AreEqual(TimeSpan.FromMilliseconds(1400), deadline.Due);
            clock.Advance(deadline.Due);
            deadline.Fire();
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.AreEqual(MetricConnectionState.Waiting, subscription.ConnectionState);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow("game.fps.display", "PresentMon", "Replaced · edit metrics")]
    [DataRow("game.frametime.display", "PresentMon", "Replaced · edit metrics")]
    [DataRow("game.fps.display.interval", "PresentMon", "Unavailable")]
    [DataRow("game.fps.display", "example", "Unavailable")]
    public void UpgradeHintIsOnlyForKnownLegacyMetrics(string name, string source, string status)
    {
        var id = new MetricId(name);
        var sample = new MetricSnapshot(id, null, DateTimeOffset.UnixEpoch, MetricState.Unavailable,
            MetricConfidence.Unknown, source, "display_average_superseded");
        var result = MetricPresentation.Create(new MetricPresentationSpec(id, "0"), null, sample);
        Assert.AreEqual(status, result.StateText);
        Assert.AreEqual("—", result.ValueText);
    }

    [TestMethod]
    public async Task RepeatedDailyReceiptCannotExtendFreshnessOrFlashAfterExpiry()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromSeconds(2));
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, new(id, "Free tier", "quota_remaining_count", MetricValueKind.Int64, unit: "requests"), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        Task Send(DateTimeOffset observed) => MetricIpcProtocol.WriteSnapshotAsync(peer,
            new(id, MetricValue.From(0L), observed, MetricState.Fresh, MetricConfidence.Measured, OpenRouterDaily.Source)
            { WindowDuration = TimeSpan.FromDays(1) }, stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await Send(clock.GetUtcNow().AddSeconds(-3)); // Three seconds old, but yesterday in UTC.
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            clock.Advance(TimeSpan.FromHours(20));
            var receipt = clock.GetUtcNow();
            await Send(receipt.AddSeconds(-120));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await Send(receipt.AddSeconds(1));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);

            await Send(receipt);
            var first = await clock.Next(stop.Token);
            Assert.AreEqual(TimeSpan.FromSeconds(10), first.Due);
            Assert.AreEqual(0L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            clock.Advance(TimeSpan.FromSeconds(110));
            clock.AdjustUtc(TimeSpan.FromSeconds(-1));
            await Send(receipt);
            var replay = await clock.Next(stop.Token);
            await first.Disposed.WaitAsync(stop.Token);
            Assert.AreEqual(TimeSpan.FromSeconds(10), replay.Due);
            Assert.AreEqual(0L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            clock.Advance(replay.Due);
            replay.Fire();
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await Send(receipt);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow(3600)]
    [DataRow(-3600)]
    [DataRow(150)]
    public async Task SilentDailyPipeWithdrawsInvalidUtcReceiptAndKeepsTheRead(int jumpSeconds)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(57));
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(OpenRouterDaily.Remaining, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        var observed = clock.GetUtcNow();
        try
        {
            await accepted.WaitAsync(stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(observed, 38L), stop.Token);
            Assert.AreEqual(38L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            var check = await clock.Next(stop.Token);
            Assert.IsTrue(check.Due > TimeSpan.Zero && check.Due <= TimeSpan.FromSeconds(10));
            clock.Advance(check.Due);
            check.Fire();
            var again = await clock.Next(stop.Token);
            Assert.IsFalse(updates.Reader.TryRead(out _));
            clock.AdjustUtc(TimeSpan.FromSeconds(jumpSeconds));
            clock.Advance(again.Due);
            again.Fire();
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.AreEqual(MetricConnectionState.Waiting, subscription.ConnectionState);
            clock.AdjustUtc(TimeSpan.FromSeconds(-jumpSeconds));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(observed, 38L), stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            clock.Advance(TimeSpan.FromSeconds(1));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 37L), stop.Token);
            Assert.AreEqual(37L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    // Assert what a subscriber actually displays after the clock jumps, not the timer it schedules.
    [TestMethod]
    [DataRow(3600)]
    [DataRow(-3600)]
    [DataRow(150)]
    public async Task IndependentUserOutcomeAfterTenSecondsOfPipeSilence(int correction)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(57));
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(OpenRouterDaily.Remaining, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try {
            await accepted.WaitAsync(stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 38L), stop.Token);
            Assert.AreEqual(38L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            var timer = await clock.Next(stop.Token);
            clock.AdjustUtc(TimeSpan.FromSeconds(correction));
            var ten = TimeSpan.FromSeconds(10);
            clock.Advance(ten);
            if(timer.Due <= ten) { timer.Fire(); await updates.Reader.ReadAsync(stop.Token); }
            Assert.IsNull(subscription.Snapshot, "A real widget consumer still sees synthetic value 38 after 10s; original due " + timer.Due);
            Assert.AreEqual(MetricConnectionState.Waiting, subscription.ConnectionState);
        } finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }
    [TestMethod]
    public async Task CancellingDuringSecondDailyClockWaitClosesSilentPipe()
    {
        using var stop = new CancellationTokenSource();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), watchdog.Token);
        var subscription = new MetricSubscription(OpenRouterDaily.Remaining, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.AreEqual(OpenRouterDaily.Remaining, await accepted);
            Assert.IsNull(await updates.Reader.ReadAsync(watchdog.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 38), watchdog.Token);
            Assert.AreEqual(38L, (await updates.Reader.ReadAsync(watchdog.Token))!.Value!.Value.AsInt64());

            var first = await clock.Next(watchdog.Token);
            clock.Advance(first.Due);
            first.Fire();
            var second = await clock.Next(watchdog.Token);
            Assert.IsFalse(second.Disposed.IsCompleted);

            // Neither the clock nor the server unblocks the pending read.
            stop.Cancel();
            await run.WaitAsync(watchdog.Token);
            await second.Disposed.WaitAsync(watchdog.Token);
            Assert.AreEqual(0, await peer.ReadAsync(new byte[1], watchdog.Token));
            Assert.IsNull(subscription.Snapshot);
            Assert.IsNull(subscription.Descriptor);
            Assert.AreEqual(MetricConnectionState.Unavailable, subscription.ConnectionState);
            Assert.IsFalse(subscription.IsReading(OpenRouterDaily.Remaining, name));
            second.Fire();
            Assert.IsFalse(updates.Reader.TryRead(out _));
            Assert.IsFalse(clock.HasTimer);
        }
        finally
        {
            stop.Cancel();
            peer.Dispose();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task AGenericIdWithTheDailySourceIsUnaffected()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock();
        var id = new MetricId("ai.other.quota.free_utc_day.requests.remaining");
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, new(id, "Other", "quota_remaining_count", MetricValueKind.Int64, unit: "requests"), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var connected = Signal();
        subscription.Updated += row => { if (row.Snapshot is not null) connected.TrySetResult(); };
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer,
                new(id, MetricValue.From(7L), DateTimeOffset.UnixEpoch, MetricState.Fresh, MetricConfidence.Measured, OpenRouterDaily.Source)
                { WindowDuration = TimeSpan.FromDays(1) }, stop.Token);
            await connected.Task.WaitAsync(stop.Token);
            Assert.AreEqual(7L, subscription.Snapshot!.Value!.Value.AsInt64());
            Assert.IsFalse(clock.HasTimer);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow("source")]
    [DataRow("stale")]
    [DataRow("estimated")]
    [DataRow("window")]
    [DataRow("no window")]
    [DataRow("negative")]
    [DataRow("unlimited")]
    [DataRow("counterfeit zero")]
    [DataRow("unknown error")]
    public async Task InvalidDailyReceiptClearsCountWithoutRenewingItOrDisconnecting(string scenario)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromHours(20));
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        var observation = clock.GetUtcNow();
        var previous = DailySnapshot(observation, 38L);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, previous, stop.Token);
            Assert.AreEqual(38L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            var first = await clock.Next(stop.Token);
            Assert.AreEqual(TimeSpan.FromSeconds(10), first.Due);

            clock.Advance(TimeSpan.FromSeconds(110));
            clock.AdjustUtc(TimeSpan.FromSeconds(-3));
            var malformed = scenario switch
            {
                "source" => DailySnapshot(clock.GetUtcNow(), 0, source: "unrelated"),
                "stale" => DailySnapshot(clock.GetUtcNow(), 0, state: MetricState.Stale),
                "estimated" => DailySnapshot(clock.GetUtcNow(), 0, confidence: MetricConfidence.Estimated),
                "window" => DailySnapshot(clock.GetUtcNow(), 0, windowMinutes: 60),
                "no window" => DailySnapshot(clock.GetUtcNow(), 0, windowMinutes: null),
                "negative" => DailySnapshot(clock.GetUtcNow(), -1),
                "unlimited" => DailySnapshot(clock.GetUtcNow(), null, MetricState.Unlimited, MetricConfidence.Unknown),
                "counterfeit zero" => DailySnapshot(observation, 0),
                "unknown error" => DailySnapshot(clock.GetUtcNow(), null, MetricState.Error,
                    MetricConfidence.Unknown, code: "fixture_unclassified"),
                _ => throw new AssertFailedException("Expected a declared case.")
            };
            await MetricIpcProtocol.WriteSnapshotAsync(peer, malformed, stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await first.Disposed.WaitAsync(stop.Token);
            Assert.IsFalse(clock.HasTimer);
            Assert.AreEqual(MetricConnectionState.Waiting, subscription.ConnectionState);
            Assert.AreEqual(id, subscription.Descriptor?.Id);

            await MetricIpcProtocol.WriteSnapshotAsync(peer, previous, stop.Token);
            Assert.AreEqual(38L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            var replay = await clock.Next(stop.Token);
            Assert.AreEqual(TimeSpan.FromSeconds(10), replay.Due);
            clock.Advance(replay.Due);
            replay.Fire();
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, previous, stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsFalse(clock.HasTimer);

            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 0L), stop.Token);
            Assert.AreEqual(0L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            var next = await clock.Next(stop.Token);
            clock.Advance(TimeSpan.FromSeconds(1));
            clock.AdjustUtc(TimeSpan.FromSeconds(-10));
            // The old timestamp still looks under 120 seconds old, but must not replace the newer receipt.
            await MetricIpcProtocol.WriteSnapshotAsync(peer, previous, stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await next.Disposed.WaitAsync(stop.Token);
            Assert.IsFalse(clock.HasTimer);
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow(-3600, false)]
    [DataRow(-3600, true)]
    [DataRow(-86400, true)]
    public async Task ClockCorrectionRequiresProviderWithdrawalToResetOrdering(
        int correctionSeconds, bool sendWithdrawal)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromHours(36));
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            var old = DailySnapshot(clock.GetUtcNow(), 3L);
            await MetricIpcProtocol.WriteSnapshotAsync(peer, old, stop.Token);
            Assert.AreEqual(3L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            clock.Advance(TimeSpan.FromMinutes(1));
            clock.AdjustUtc(TimeSpan.FromSeconds(correctionSeconds));
            if (sendWithdrawal)
            {
                await MetricIpcProtocol.WriteSnapshotAsync(peer,
                    DailySnapshot(clock.GetUtcNow(), null, MetricState.Unavailable, MetricConfidence.Unknown,
                        code: "openrouter_receipt_expired"), stop.Token);
                Assert.AreEqual("openrouter_receipt_expired", (await updates.Reader.ReadAsync(stop.Token))!.ErrorCode);
            }

            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 4L), stop.Token);
            var corrected = await updates.Reader.ReadAsync(stop.Token);
            if (sendWithdrawal) Assert.AreEqual(4L, corrected!.Value!.Value.AsInt64());
            else Assert.IsNull(corrected);
            // Return to the original UTC era; the old sample looks valid by wall time alone.
            clock.AdjustUtc(TimeSpan.FromSeconds(-correctionSeconds));
            if (sendWithdrawal)
            {
                await MetricIpcProtocol.WriteSnapshotAsync(peer, old, stop.Token);
                Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            }
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 5L), stop.Token);
            Assert.AreEqual(5L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow(145, true)] // back past the previous era's last receipt
    [DataRow(130, true)] // partial catch-up, between the two receipts
    [DataRow(79, true)] // exactly the first receipt's old timestamp
    [DataRow(79, false)] // ordinary passage of time, without a second clock adjustment
    public async Task WallClockCatchUpDoesNotReviveAnOlderDailyReceipt(int catchUpSeconds, bool jump)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        clock.Advance(TimeSpan.FromHours(12));
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        async Task<MetricSnapshot?> Send(MetricSnapshot sample)
        {
            await MetricIpcProtocol.WriteSnapshotAsync(peer, sample, stop.Token);
            return await updates.Reader.ReadAsync(stop.Token);
        }
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            var a = DailySnapshot(clock.GetUtcNow(), 100L);
            Assert.AreEqual(100L, (await Send(a))!.Value!.Value.AsInt64());
            clock.Advance(TimeSpan.FromSeconds(60));
            var b = DailySnapshot(clock.GetUtcNow(), 90L);
            Assert.AreEqual(90L, (await Send(b))!.Value!.Value.AsInt64());
            clock.AdjustUtc(TimeSpan.FromSeconds(-200));
            var withdrawal = DailySnapshot(clock.GetUtcNow(), null, MetricState.Unavailable, MetricConfidence.Unknown,
                code: "openrouter_receipt_expired");
            Assert.AreEqual(withdrawal.ErrorCode, (await Send(withdrawal))!.ErrorCode);
            clock.Advance(TimeSpan.FromSeconds(61));
            Assert.AreEqual(80L, (await Send(DailySnapshot(clock.GetUtcNow(), 80L)))!.Value!.Value.AsInt64());
            if (jump) clock.AdjustUtc(TimeSpan.FromSeconds(catchUpSeconds));
            else clock.Advance(TimeSpan.FromSeconds(catchUpSeconds));
            Assert.IsNull(await Send(b));
            // A looks recent by wall time, but the widget saw it 121 monotonic seconds ago.
            Assert.IsNull(await Send(a));
            // A just-delivered observation that predates the detected clock jump is ambiguous.
            if (jump) Assert.IsNull(await Send(DailySnapshot(clock.GetUtcNow().AddSeconds(-1), 78L)));
            // The wire has no receipt epoch; even a new count at a reused time is ambiguous.
            if (clock.GetUtcNow() <= b.ObservedAt)
            {
                Assert.IsNull(await Send(DailySnapshot(clock.GetUtcNow(), 76L)));
                clock.Advance(b.ObservedAt - clock.GetUtcNow() + TimeSpan.FromSeconds(1));
            }
            Assert.AreEqual(77L, (await Send(DailySnapshot(clock.GetUtcNow(), 77L)))!.Value!.Value.AsInt64());
            clock.Advance(TimeSpan.FromSeconds(60));
            Assert.AreEqual(75L, (await Send(DailySnapshot(clock.GetUtcNow().AddSeconds(-1), 75L)))!.Value!.Value.AsInt64());
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("kind")]
    [DataRow("semantic")]
    [DataRow("unit")]
    public async Task DailyMetricRequiresCanonicalDescriptorEvenInAConfiguredRow(string scenario)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var descriptor = scenario switch
        {
            "missing" => null,
            "kind" => DailyDescriptor(MetricValueKind.Double),
            "semantic" => DailyDescriptor(semantic: "quota_used"),
            "unit" => DailyDescriptor(unit: "credits"),
            _ => throw new AssertFailedException("Expected a declared case.")
        };
        var accepted = Accept(peer, descriptor, stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            var at = clock.GetUtcNow();
            await MetricIpcProtocol.WriteSnapshotAsync(peer, scenario == "kind"
                ? new(id, MetricValue.From(1.0), at, MetricState.Fresh, MetricConfidence.Measured, OpenRouterDaily.Source)
                    { WindowDuration = TimeSpan.FromDays(1) }
                : DailySnapshot(at, 0), stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            Assert.IsNull(subscription.Descriptor);
            Assert.IsFalse(clock.HasTimer);
            if (scenario == "missing")
            {
                await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(at, 0), DailyDescriptor(), stop.Token);
                Assert.AreEqual(0L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
                Assert.AreEqual(id, subscription.Descriptor?.Id);
            }
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [TestMethod]
    [DataRow(MetricState.Error, "openrouter_key_invalid")]
    [DataRow(MetricState.Unavailable, "openrouter_key_required")]
    [DataRow(MetricState.Stopped, null)]
    public async Task DailyStatusWithdrawsTheOldReceiptWithoutInventingAValue(MetricState status, string? code)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var clock = new FrameClock(allowUtc: true);
        var id = OpenRouterDaily.Remaining;
        var name = Name();
        using var peer = Peer(name);
        var accepted = Accept(peer, DailyDescriptor(), stop.Token);
        var subscription = new MetricSubscription(id, new(), name, clock);
        var updates = Channel.CreateUnbounded<MetricSnapshot?>();
        subscription.Updated += row => updates.Writer.TryWrite(row.Snapshot);
        var run = subscription.RunAsync(stop.Token);
        try
        {
            Assert.AreEqual(id, await accepted.WaitAsync(stop.Token));
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            var prior = DailySnapshot(clock.GetUtcNow(), 3L);
            await MetricIpcProtocol.WriteSnapshotAsync(peer, prior, stop.Token);
            Assert.AreEqual(3L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
            clock.Advance(TimeSpan.FromSeconds(1));
            await MetricIpcProtocol.WriteSnapshotAsync(peer,
                DailySnapshot(clock.GetUtcNow(), null, status, MetricConfidence.Unknown, code: code), stop.Token);
            var displayed = await updates.Reader.ReadAsync(stop.Token);
            Assert.AreEqual(status, displayed!.State);
            Assert.AreEqual(code, displayed.ErrorCode);
            Assert.IsNull(displayed.Value);
            await MetricIpcProtocol.WriteSnapshotAsync(peer, prior, stop.Token);
            Assert.IsNull(await updates.Reader.ReadAsync(stop.Token));
            await MetricIpcProtocol.WriteSnapshotAsync(peer, DailySnapshot(clock.GetUtcNow(), 7L), stop.Token);
            Assert.AreEqual(7L, (await updates.Reader.ReadAsync(stop.Token))!.Value!.Value.AsInt64());
        }
        finally { stop.Cancel(); await run.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private static MetricDescriptor DailyDescriptor(MetricValueKind kind = MetricValueKind.Int64,
        string semantic = "quota_remaining_count", string unit = "requests") =>
        new(OpenRouterDaily.Remaining, "Free tier", semantic, kind, unit: unit);

    private static MetricSnapshot DailySnapshot(DateTimeOffset observed, long? count,
        MetricState state = MetricState.Fresh, MetricConfidence confidence = MetricConfidence.Measured,
        string source = OpenRouterDaily.Source, int? windowMinutes = 1440, string? code = null) =>
        new(OpenRouterDaily.Remaining, count is long value ? MetricValue.From(value) : null, observed,
            state, confidence, source, code)
        { WindowDuration = windowMinutes is int minutes ? TimeSpan.FromMinutes(minutes) : null };

    internal sealed class FrameClock(bool allowUtc = false) : TimeProvider
    {
        private readonly Channel<Deadline> _timers = Channel.CreateUnbounded<Deadline>();
        private long _ticks;
        private long _utcAdjustment;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => allowUtc
            ? DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp() + Interlocked.Read(ref _utcAdjustment))
            : throw new InvalidOperationException("Use monotonic time only.");
        public void Advance(TimeSpan amount) => Interlocked.Add(ref _ticks, amount.Ticks);
        public void AdjustUtc(TimeSpan amount) => Interlocked.Add(ref _utcAdjustment, amount.Ticks);
        public bool HasTimer => _timers.Reader.TryPeek(out _);
        public ValueTask<Deadline> Next(CancellationToken token) => _timers.Reader.ReadAsync(token);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan) throw new InvalidOperationException("Expected a one-shot deadline.");
            var timer = new Deadline(callback, state, dueTime);
            _timers.Writer.TryWrite(timer);
            return timer;
        }

        internal sealed class Deadline(TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            private TimerCallback? _callback = callback;
            public TimeSpan Due { get; } = due;
            private readonly TaskCompletionSource _disposed = Signal();
            public Task Disposed => _disposed.Task;
            public void Fire() => Interlocked.Exchange(ref _callback, null)?.Invoke(state);
            public void Dispose()
            {
                Interlocked.Exchange(ref _callback, null);
                _disposed.TrySetResult();
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        }
    }

    [TestMethod]
    public async Task CancellationDuringAbsentServiceAttemptEndsAllLoops()
    {
        using var stop = new CancellationTokenSource();
        var subscriptions = MetricSubscription.ForDistinctMetrics(
            [new("a"), new("a"), new("b"), new("c")], new(), Name());
        var run = Task.WhenAll(subscriptions.Select(item => item.RunAsync(stop.Token)));
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(subscriptions.All(item => item.Snapshot is null && item.Descriptor is null));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    [TestMethod]
    public async Task StalledAcceptanceUsesExistingDeadlineAndReleasesFollowers()
    {
        var name = Name();
        var gate = new MetricConnectionAttempt();
        var owner = new MetricSubscription(new MetricId("deadline.owner"), gate, name);
        var follower = new MetricSubscription(new MetricId("deadline.follower"), gate, name);
        var ownerUnavailable = Signal();
        var followerUnavailable = Signal();
        owner.Updated += state => { if (state.ConnectionState == MetricConnectionState.Unavailable) ownerUnavailable.TrySetResult(); };
        follower.Updated += state => { if (state.ConnectionState == MetricConnectionState.Unavailable) followerUnavailable.TrySetResult(); };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ownerRun = owner.RunAsync(stop.Token);
        Task? followerRun = null;
        try
        {
            await Task.Delay(350, stop.Token);
            await using var peer = Peer(name);
            await peer.WaitForConnectionAsync(stop.Token);
            Assert.AreEqual(owner.MetricId, await MetricIpcProtocol.ReadSubscribeAsync(peer, stop.Token));
            followerRun = follower.RunAsync(stop.Token);
            await Task.WhenAll(ownerUnavailable.Task, followerUnavailable.Task).WaitAsync(TimeSpan.FromSeconds(7));
            Assert.IsFalse(stop.IsCancellationRequested);
            Assert.IsNull(owner.Snapshot);
            Assert.IsNull(follower.Snapshot);
        }
        finally
        {
            stop.Cancel();
            await ownerRun;
            if (followerRun is not null) await followerRun;
        }
    }
    private static string Name() => "Cerith.Binding.Test." + Guid.NewGuid().ToString("N");
    private static NamedPipeServerStream Peer(string name) => new(name, PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    private static MetricDescriptor Descriptor(MetricId id) => new(id, "Example", "percentage", MetricValueKind.Double, unit: "%");
    private static MetricSnapshot Snapshot(MetricId id, double value) =>
        new(id, MetricValue.From(value), DateTimeOffset.UtcNow, MetricState.Fresh, MetricConfidence.Measured);

    private static async Task<MetricId> Accept(NamedPipeServerStream pipe, MetricDescriptor? descriptor,
        CancellationToken token, Action? onAccepted = null)
    {
        await pipe.WaitForConnectionAsync(token);
        var id = (await MetricIpcProtocol.ReadSubscribeAsync(pipe, token))!;
        await MetricIpcProtocol.WriteAcceptedAsync(pipe, descriptor, token);
        onAccepted?.Invoke();
        return id;
    }
}
