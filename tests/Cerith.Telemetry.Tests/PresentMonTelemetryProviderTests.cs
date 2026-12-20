#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class PresentMonTelemetryProviderTests
{
    private static readonly MetricId FpsId = new("game.fps.display.interval");
    private static readonly MetricId FrameTimeId = new("game.frametime.display.interval");
    private static readonly MetricId MaximumId = new("game.frametime.display.interval.max");
    private static readonly MetricId P1Id = new("game.fps.display.p01");
    private static readonly MetricId ApplicationId = new("game.session.application");

    [TestMethod]
    public async Task RegistersAndPublishesTheMeasuredDisplayMetrics()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        using var capture = FakeCapture.InSession(new PresentMonReading(MetricState.Fresh, 144.5, 6.92,
            P1State: MetricState.Fresh, P1Fps: 35.25, IntervalObservedAt: now, MaximumIntervalMilliseconds: 48.5));
        using var provider = new PresentMonTelemetryProvider(registry, bus, Environment.ProcessId,
            process => { Assert.AreEqual(Environment.ProcessId, process.Id); return capture; }, receiptClock: () => now, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();
        Assert.IsTrue(registry.TryGet(MaximumId, out var maximumDescriptor));
        StringAssert.Contains(maximumDescriptor!.Description!, "Overlapping windows");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var maximumTask = ReadNextAsync(bus, MaximumId, cancellation.Token);

        var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);
        var maximum = await maximumTask;

        AssertSnapshot(registry, fps, FpsId, 144.5, "Display interval rate", "FPS", "rate");
        AssertSnapshot(registry, frameTime, FrameTimeId, 6.92, "Display interval mean", "ms", "duration");
        AssertSnapshot(registry, maximum, MaximumId, 48.5, "Longest display interval", "ms", "duration");
        Assert.AreEqual(frameTime.ObservedAt, maximum.ObservedAt);
        Assert.AreEqual(TimeSpan.FromSeconds(1), maximum.WindowDuration!.Value);
        AssertSnapshot(registry, p1, P1Id, 35.25, "Displayed FPS P1 (10 s)", "FPS", "rate");
        Assert.IsTrue(registry.TryGet(P1Id, out var descriptor));
        StringAssert.Contains(descriptor!.Description!, "linearly interpolated 99th percentile");
        StringAssert.Contains(descriptor.Description!, "4096 frame samples");
        Assert.AreEqual("PresentMon", fps.Source);
        AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        Assert.IsTrue(registry.TryGet(ApplicationId, out var applicationDescriptor));
        Assert.AreEqual("Selected Game", applicationDescriptor!.DisplayName);
        Assert.AreEqual("text", applicationDescriptor.SemanticType);
        Assert.AreEqual(MetricValueKind.String, applicationDescriptor.ValueKind);
        Assert.IsNull(applicationDescriptor.Unit);
        Assert.AreEqual(2, capture.PollCount);

        provider.Dispose();
        Assert.IsTrue(capture.IsDisposed);
    }

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(0d)]
    [DataRow(2001d)]
    public async Task InvalidMaximumNeverInvalidatesOtherReadings(double invalid)
    {
        using var bus = new MetricBus(1);
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        using var capture = FakeCapture.InSession(new PresentMonReading(MetricState.Fresh, 50, 20,
            P1State: MetricState.Fresh, P1Fps: 25, IntervalObservedAt: now, MaximumIntervalMilliseconds: invalid));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => capture, receiptClock: () => now, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var maximumTask = ReadNextAsync(bus, MaximumId, cancellation.Token);

        var (fps, mean, p1, _) = await PublishAndReadAsync(provider, bus);
        var maximum = await maximumTask;

        AssertValueless(maximum, MaximumId, MetricState.Error);
        Assert.AreEqual("invalid_reading", maximum.ErrorCode);
        Assert.AreEqual(MetricState.Fresh, fps.State);
        Assert.AreEqual(MetricState.Fresh, mean.State);
        Assert.AreEqual(MetricState.Fresh, p1.State);
    }

    [TestMethod]
    public async Task P1WarmupDoesNotInvalidateFreshAverageMetrics()
    {
        using var bus = new MetricBus(1);
        using var capture = FakeCapture.InSession(new PresentMonReading(MetricState.Fresh, 144, 6.94));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();

        var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);

        Assert.AreEqual(MetricState.Fresh, fps.State);
        Assert.AreEqual(MetricState.Fresh, frameTime.State);
        AssertValueless(p1, P1Id, MetricState.Unavailable);
        AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
    }

    [TestMethod]
    public async Task UnverifiedIntervalsDoNotInvalidateP1OrRepublishLegacyValues()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        using var capture = new FakeCapture(new PresentMonReading(MetricState.Unavailable,
            ErrorCode: PresentMonIntervalWindow.Unverified, P1State: MetricState.Fresh, P1Fps: 25,
            HasRecentDisplayEvidence: true));
        using var provider = new PresentMonTelemetryProvider(registry, bus, Environment.ProcessId, _ => capture);
        var oldFpsId = new MetricId("game.fps.display");
        var oldFrameTimeId = new MetricId("game.frametime.display");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var oldFps = ReadNextAsync(bus, oldFpsId, cancellation.Token);
        var oldFrameTime = ReadNextAsync(bus, oldFrameTimeId, cancellation.Token);

        var (rate, mean, p1, application) = await PublishAndReadAsync(provider, bus);

        AssertValueless(rate, FpsId, MetricState.Unavailable);
        AssertValueless(mean, FrameTimeId, MetricState.Unavailable);
        Assert.AreEqual(PresentMonIntervalWindow.Unverified, rate.ErrorCode);
        Assert.AreEqual(MetricState.Fresh, p1.State);
        Assert.AreEqual(25d, p1.Value!.Value.AsDouble());
        AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        AssertValueless(await oldFps, oldFpsId, MetricState.Unavailable);
        AssertValueless(await oldFrameTime, oldFrameTimeId, MetricState.Unavailable);
        Assert.AreEqual(PresentMonTelemetryProvider.LegacyAverageSuperseded, (await oldFps).ErrorCode);
        Assert.AreEqual(PresentMonTelemetryProvider.LegacyAverageSuperseded, (await oldFrameTime).ErrorCode);
        Assert.IsTrue(registry.TryGet(oldFpsId, out var legacyDescriptor));
        StringAssert.Contains(legacyDescriptor!.Description!, "Display interval rate");
    }

    [TestMethod]
    public async Task APreConfirmationIntervalCannotBecomeAHiddenSessionStatistic()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var receipt = start;
        var qpc = 2000L;
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        using var capture = new FakeCapture(
            new(MetricState.Fresh, 99, 10.1, P1State: MetricState.Fresh, P1Fps: 25,
                IntervalObservedAt: start.AddMilliseconds(-250), MaximumIntervalMilliseconds: 200, IntervalBounds: new(750, 1750)),
            new(MetricState.Fresh, 60, 16.67, IntervalObservedAt: start.AddMilliseconds(1000), MaximumIntervalMilliseconds: 42, IntervalBounds: new(2000, 3000)));
        using var provider = new PresentMonTelemetryProvider(registry, bus, Environment.ProcessId, _ => capture,
            _ => "ExampleGame", receiptClock: () => receipt, qpcClock: () => qpc);
        var directory = Directory.CreateTempSubdirectory("cerith-display-confirmation-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.db");
            using (var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path, registry),
                HistoryRetention.Default, TimeSpan.FromSeconds(30), 32))
            {
                var (before, mean, p1, app) = await PublishAndReadAsync(provider, bus);
                AssertValueless(before, FpsId, MetricState.Unavailable);
                AssertValueless(mean, FrameTimeId, MetricState.Unavailable);
                Assert.AreEqual(MetricState.Fresh, p1.State);
                Assert.AreEqual(start, app.ObservedAt);
                receipt = start.AddMilliseconds(1250);
                qpc = 3250;
                var (after, _, _, _) = await PublishAndReadAsync(provider, bus);
                Assert.AreEqual(start.AddMilliseconds(1000), after.ObservedAt);
                recorder.Flush();
            }
            using var store = HistoryStore.OpenReader(path);
            var end = start.AddSeconds(2);
            var session = store.ReadRecentSessions(start, end, 2).Single();
            var totals = store.ReadSessions(start, end).Single().Stats.Single(s => s.MetricId == FpsId);
            Assert.AreEqual(1L, totals.Count);
            Assert.AreEqual(60d, totals.Average);
            var peaks = store.ReadSessions(start, end).Single().Stats.Single(s => s.MetricId == MaximumId);
            Assert.AreEqual(1L, peaks.Count);
            Assert.AreEqual(42d, peaks.Max);
            var metric = store.ReadCatalog(numericOnly: true).Single(m => m.MetricId == FpsId);
            var timeline = store.ReadSessionSeries(session, metric, start, end);
            Assert.IsNotNull(timeline);
            Assert.AreEqual(start.AddMilliseconds(1000), timeline.Series.Points.Single().At);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow(1040, 0)]
    [DataRow(1040, 40)]
    [DataRow(1040, 1000)]
    [DataRow(1080, -40)]
    public async Task SessionExcludesWholeCrossingWindowAndRecoversWhenContained(int confirmed, int utcStep)
    {
        // QPC frequency 1000. One 80 ms hitch starts at 1000; confirmation is midway through it or at its end.
        // At screen 2060 the nominal left boundary is 1060, but the oldest interval is 1000..1080.
        // At screen 2080 it has expired; all 50 intervals are now in-session and exactly 20 ms.
        var epoch = DateTimeOffset.UnixEpoch.AddDays(1);
        var receipt = epoch.AddMilliseconds(confirmed);
        var qpc = confirmed;
        var window = new PresentMonIntervalWindow(1000, 4096);
        window.BeginPoll(2060, overflow: false);
        window.Observe(1, 990, 0, 10, 20);
        window.Observe(1, 1070, 0, 10, 80);
        for (var screen = 1100; screen <= 2060; screen += 20)
            window.Observe(1, (ulong)(screen - 10), 0, 10, 20);

        PresentMonReading Read(int completed)
        {
            var r = window.Read(completed);
            Assert.AreEqual(MetricState.Fresh, r.State);
            var utc = epoch.AddMilliseconds(completed + utcStep);
            return new(r.State, r.Rate, r.Mean, P1State: MetricState.Fresh, P1Fps: 31,
                IntervalObservedAt: utc - r.Age, MaximumIntervalMilliseconds: r.Maximum,
                IntervalBounds: r.Bounds);
        }

        var crossing = Read(2065);
        Assert.AreEqual(80d, crossing.MaximumIntervalMilliseconds);
        window.BeginPoll(2080, overflow: false);
        window.Observe(1, 2070, 0, 10, 20);
        var contained = Read(2085);
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new(MetricState.Unavailable), crossing, contained);
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => capture, _ => "ExampleGame", receiptClock: () => receipt, qpcClock: () => qpc);
        await PublishAndReadAsync(provider, bus); // Confirm this session before the two windows arrive.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        qpc = 2065;
        receipt = epoch.AddMilliseconds(qpc + utcStep);
        var maxTask = ReadNextAsync(bus, MaximumId, timeout.Token);
        var first = await PublishAndReadAsync(provider, bus);
        AssertValueless(first.Fps, FpsId, MetricState.Unavailable);
        AssertValueless(first.FrameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(await maxTask, MaximumId, MetricState.Unavailable);
        Assert.AreEqual(31d, first.P1.Value!.Value.AsDouble());

        qpc = 2085;
        receipt = epoch.AddMilliseconds(qpc + utcStep);
        maxTask = ReadNextAsync(bus, MaximumId, timeout.Token);
        var second = await PublishAndReadAsync(provider, bus);
        Assert.AreEqual(50d, second.Fps.Value!.Value.AsDouble());
        Assert.AreEqual(20d, second.FrameTime.Value!.Value.AsDouble());
        Assert.AreEqual(20d, (await maxTask).Value!.Value.AsDouble());
        Assert.AreEqual(epoch.AddMilliseconds(2080 + utcStep), second.Fps.ObservedAt);
    }

    [TestMethod]
    [DataRow(false, 1000, 2000)] // UTC claims it is current, but QPC endpoints are missing.
    [DataRow(true, -1, 2000)]
    [DataRow(true, 2000, 2000)]
    [DataRow(true, 1000, 2501)]
    public async Task MissingOrInvalidMonotonicBoundsNeverPublishAnInterval(bool hasBounds, int start, int end)
    {
        var utc = DateTimeOffset.UnixEpoch.AddDays(1);
        var qpc = 1000L;
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new(MetricState.Unavailable),
            new(MetricState.Fresh, 50, 20, P1State: MetricState.Fresh, P1Fps: 31,
                IntervalObservedAt: utc.AddSeconds(1), MaximumIntervalMilliseconds: 20,
                IntervalBounds: hasBounds ? new(start, end) : null));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => capture, _ => "ExampleGame", receiptClock: () => utc, qpcClock: () => qpc);
        await provider.PublishNextAsync();
        qpc = 2500;
        utc = utc.AddSeconds(2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var maxTask = ReadNextAsync(bus, MaximumId, timeout.Token);
        var reading = await PublishAndReadAsync(provider, bus);
        AssertValueless(reading.Fps, FpsId, MetricState.Unavailable);
        AssertValueless(reading.FrameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(await maxTask, MaximumId, MetricState.Unavailable);
        Assert.AreEqual(PresentMonIntervalWindow.Unverified, reading.Fps.ErrorCode);
        Assert.AreEqual(31d, reading.P1.Value!.Value.AsDouble());
    }

    [TestMethod]
    public async Task UnavailableIntervalLeavesAnExplicitBreakInTheSameHistorySeries()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var receipt = start;
        var qpc = 1000L;
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        using var capture = new FakeCapture(
            new(MetricState.Unavailable),
            new(MetricState.Fresh, 60, 16.67, IntervalObservedAt: start.AddMilliseconds(1000),
                MaximumIntervalMilliseconds: 80, IntervalBounds: new(1000, 2000)),
            new(MetricState.Unavailable, ErrorCode: PresentMonIntervalWindow.Unverified),
            new(MetricState.Fresh, 55, 18.18, IntervalObservedAt: start.AddMilliseconds(1900),
                MaximumIntervalMilliseconds: 22, IntervalBounds: new(1900, 2900)));
        using var provider = new PresentMonTelemetryProvider(registry, bus, Environment.ProcessId, _ => capture,
            _ => "ExampleGame", receiptClock: () => receipt, qpcClock: () => qpc);
        var directory = Directory.CreateTempSubdirectory("cerith-display-gap-");
        try
        {
            var path = Path.Combine(directory.FullName, "history.db");
            await provider.PublishNextAsync(); // Confirm before recording the intentional gap.
            using (var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path, registry),
                HistoryRetention.Default, TimeSpan.FromSeconds(30), 32))
            {
                for (var poll = 0; poll < 3; poll++)
                {
                    receipt = start.AddMilliseconds(1000 + 500 * poll);
                    qpc = 2000 + 500 * poll;
                    var sample = await PublishAndReadAsync(provider, bus);
                    Assert.AreEqual(TimeSpan.FromSeconds(1), sample.Fps.WindowDuration!.Value);
                    Assert.AreEqual(TimeSpan.FromSeconds(1), sample.FrameTime.WindowDuration!.Value);
                    Assert.IsNull(sample.P1.WindowDuration);
                }
                recorder.Flush();
            }
            using var store = HistoryStore.OpenReader(path);
            var peak = store.ReadCatalog(numericOnly: true).Single(m => m.MetricId == MaximumId);
            Assert.AreEqual("PresentMon", peak.Source);
            Assert.AreEqual("ms", peak.Unit);
            Assert.AreEqual(TimeSpan.FromSeconds(1), peak.WindowDuration!.Value);
            foreach (var id in new[] { FpsId, FrameTimeId, MaximumId })
            {
                Assert.AreEqual(1, store.ReadCatalog(numericOnly: true).Count(m => m.MetricId == id));
                var series = store.ReadSeries(id, start, start.AddSeconds(2));
                Assert.AreEqual(2, series.Points.Count);
                Assert.IsFalse(series.Points[0].BreakBefore);
                Assert.IsTrue(series.Points[1].BreakBefore);
                Assert.AreEqual(start.AddMilliseconds(1900), series.Points[1].At);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task P1InvalidValuesDoNotInvalidateTheAverageMetrics()
    {
        using var bus = new MetricBus(1);
        using var capture = FakeCapture.InSession(
            new PresentMonReading(MetricState.Fresh, 144, 6.94, P1State: MetricState.Fresh, P1Fps: double.NaN),
            new PresentMonReading(MetricState.Fresh, 144, 6.94, P1State: MetricState.Fresh, P1Fps: double.PositiveInfinity),
            new PresentMonReading(MetricState.Fresh, 144, 6.94, P1State: MetricState.Fresh, P1Fps: 0));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();

        for (var i = 0; i < 3; i++)
        {
            var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);
            Assert.AreEqual(MetricState.Fresh, fps.State);
            Assert.AreEqual(MetricState.Fresh, frameTime.State);
            AssertValueless(p1, P1Id, MetricState.Error);
            Assert.AreEqual("invalid_reading", p1.ErrorCode);
            AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        }
    }

    [TestMethod]
    public async Task P1QueryErrorsAreScopedToP1()
    {
        using var bus = new MetricBus(1);
        using var capture = FakeCapture.InSession(
            new PresentMonReading(MetricState.Fresh, 144, 6.94,
                P1State: MetricState.Error, P1ErrorCode: "presentmon_api_failure"),
            new PresentMonReading(MetricState.Fresh, 144, 6.94,
                P1State: MetricState.Error, P1ErrorCode: "multiple_swap_chains"));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();

        foreach (var errorCode in new[] { "presentmon_api_failure", "multiple_swap_chains" })
        {
            var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);
            Assert.AreEqual(MetricState.Fresh, fps.State);
            Assert.AreEqual(MetricState.Fresh, frameTime.State);
            AssertValueless(p1, P1Id, MetricState.Error);
            Assert.AreEqual(errorCode, p1.ErrorCode);
            AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        }
    }

    [TestMethod]
    public async Task MissingTargetPublishesStoppedWithoutOpeningCapture()
    {
        using var bus = new MetricBus(1);
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, null,
            _ => throw new AssertFailedException("A missing target must not open PresentMon."));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var maximum = ReadNextAsync(bus, MaximumId, cancellation.Token);

        var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);

        AssertValueless(fps, FpsId, MetricState.Stopped);
        AssertValueless(frameTime, FrameTimeId, MetricState.Stopped);
        AssertValueless(await maximum, MaximumId, MetricState.Stopped);
        AssertValueless(p1, P1Id, MetricState.Stopped);
        AssertValueless(application, ApplicationId, MetricState.Stopped);
    }

    [TestMethod]
    public async Task UnavailableAndApiFailureNeverPublishValues()
    {
        using var unavailableBus = new MetricBus(1);
        using var unavailableCapture = new FakeCapture(new PresentMonReading(MetricState.Unavailable));
        using var unavailableProvider = new PresentMonTelemetryProvider(new MetricRegistry(), unavailableBus, Environment.ProcessId,
            _ => unavailableCapture);
        var unavailable = await PublishAndReadAsync(unavailableProvider, unavailableBus);
        AssertValueless(unavailable.Fps, FpsId, MetricState.Unavailable);
        AssertValueless(unavailable.FrameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(unavailable.P1, P1Id, MetricState.Unavailable);
        AssertApplication(unavailable.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);

        using var errorBus = new MetricBus(1);
        using var errorCapture = new FakeCapture(new PresentMonReading(MetricState.Error,
            ErrorCode: "presentmon_api_failure", P1State: MetricState.Error,
            P1ErrorCode: "presentmon_api_failure"));
        using var errorProvider = new PresentMonTelemetryProvider(new MetricRegistry(), errorBus, Environment.ProcessId,
            _ => errorCapture);
        var error = await PublishAndReadAsync(errorProvider, errorBus);
        AssertValueless(error.Fps, FpsId, MetricState.Error);
        AssertValueless(error.FrameTime, FrameTimeId, MetricState.Error);
        AssertValueless(error.P1, P1Id, MetricState.Error);
        Assert.AreEqual("presentmon_api_failure", error.Fps.ErrorCode);
        Assert.AreEqual("presentmon_api_failure", error.P1.ErrorCode);
        AssertApplication(error.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        Assert.IsTrue(errorCapture.IsDisposed);
    }

    [TestMethod]
    public async Task UnavailableApiFailureDisposesCaptureBeforeRetry()
    {
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new PresentMonReading(MetricState.Fresh, 60, 16.6))
        {
            PollError = new PresentMonCaptureException(MetricState.Unavailable, "presentmon_unavailable")
        };
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture);

        var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);

        AssertValueless(fps, FpsId, MetricState.Unavailable);
        AssertValueless(frameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(p1, P1Id, MetricState.Unavailable);
        Assert.IsTrue(capture.IsDisposed);
        AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
    }

    [TestMethod]
    public async Task NonFiniteOrZeroFreshAverageValuesBecomeErrorWithoutPublishingThem()
    {
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(
            new PresentMonReading(MetricState.Fresh, double.NaN, 10),
            new PresentMonReading(MetricState.Fresh, 60, double.PositiveInfinity),
            new PresentMonReading(MetricState.Fresh, 0, 16.6));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture);

        for (var i = 0; i < 3; i++)
        {
            var (fps, frameTime, p1, application) = await PublishAndReadAsync(provider, bus);
            AssertValueless(fps, FpsId, MetricState.Error);
            AssertValueless(frameTime, FrameTimeId, MetricState.Error);
            Assert.AreEqual("invalid_reading", fps.ErrorCode);
            AssertValueless(p1, P1Id, MetricState.Unavailable);
            AssertApplication(application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        }
    }

    [TestMethod]
    public async Task CancellationPreventsCaptureAndBusWork()
    {
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new PresentMonReading(MetricState.Fresh, 60, 16.6));
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ => capture);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        try
        {
            await provider.PublishNextAsync(cancellation.Token);
            Assert.Fail("A canceled provider poll must stop before touching the capture.");
        }
        catch (OperationCanceledException) { }
        Assert.AreEqual(0, capture.PollCount);
    }

    [TestMethod]
    public async Task StoppedCaptureClearsAllFreshValuesAndIsNotReopened()
    {
        using var bus = new MetricBus(1);
        using var capture = FakeCapture.InSession(
            new PresentMonReading(MetricState.Fresh, 60, 16.6, P1State: MetricState.Fresh, P1Fps: 25),
            new PresentMonReading(MetricState.Stopped, P1State: MetricState.Stopped));
        var openCount = 0;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId, _ =>
        {
            openCount++;
            return capture;
        }, qpcClock: capture.ReceiptQpc);
        await provider.PublishNextAsync();

        var fresh = await PublishAndReadAsync(provider, bus);
        Assert.AreEqual(MetricState.Fresh, fresh.Fps.State);
        Assert.AreEqual(MetricState.Fresh, fresh.FrameTime.State);
        Assert.AreEqual(MetricState.Fresh, fresh.P1.State);

        var pmStopped = await PublishAndReadAsync(provider, bus);
        AssertValueless(pmStopped.Fps, FpsId, MetricState.Unavailable);
        AssertValueless(pmStopped.FrameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(pmStopped.P1, P1Id, MetricState.Unavailable);
        AssertApplication(pmStopped.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        Assert.IsTrue(capture.IsDisposed);

        var stoppedAgain = await PublishAndReadAsync(provider, bus);
        AssertValueless(stoppedAgain.Fps, FpsId, MetricState.Unavailable);
        AssertValueless(stoppedAgain.FrameTime, FrameTimeId, MetricState.Unavailable);
        AssertValueless(stoppedAgain.P1, P1Id, MetricState.Unavailable);
        AssertApplication(stoppedAgain.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        Assert.AreEqual(1, openCount);
    }

    [TestMethod]
    public async Task ApplicationMetadataFailuresDoNotInvalidateFrameMetrics()
    {
        foreach (var (readName, expectedState, expectedCode) in new (Func<Process, string?>, MetricState, string?)[]
        {
            (_ => throw new System.ComponentModel.Win32Exception(), MetricState.Unavailable, null),
            (_ => "C:\\private\\game.exe", MetricState.Error, "invalid_application_name"),
            (_ => throw new InvalidOperationException(), MetricState.Error, "application_metadata_failure")
        })
        {
            using var bus = new MetricBus(1);
            using var capture = new FakeCapture(new PresentMonReading(MetricState.Fresh, 60, 16.6, IntervalBounds: new(1000, 2000)));
            using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
                _ => capture, readName, qpcClock: () => 2500);

            var result = await PublishAndReadAsync(provider, bus);

            Assert.AreEqual(MetricState.Fresh, result.Fps.State);
            Assert.AreEqual(MetricState.Fresh, result.FrameTime.State);
            Assert.AreEqual(expectedState, result.Application.State);
            Assert.IsNull(result.Application.Value);
            Assert.AreEqual(expectedCode, result.Application.ErrorCode);
        }
    }

    [TestMethod]
    public async Task PresentMonCaptureRetriesReuseTheSelectedProcessHandle()
    {
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new PresentMonReading(MetricState.Fresh, 60, 16.6, IntervalBounds: new(1000, 2000)));
        Process? firstProcess = null;
        var openCount = 0;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            process =>
            {
                openCount++;
                if (firstProcess is null)
                {
                    firstProcess = process;
                    throw new PresentMonCaptureException(MetricState.Unavailable, "presentmon_unavailable");
                }
                Assert.AreSame(firstProcess, process);
                return capture;
            }, qpcClock: () => openCount > 1 ? 2500 : 1000);

        var unavailable = await PublishAndReadAsync(provider, bus);
        AssertValueless(unavailable.Fps, FpsId, MetricState.Unavailable);
        AssertApplication(unavailable.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);

        await Task.Delay(TimeSpan.FromMilliseconds(5200));
        var recovered = await PublishAndReadAsync(provider, bus);
        Assert.AreEqual(MetricState.Fresh, recovered.Fps.State);
        AssertApplication(recovered.Application, MetricState.Fresh, Process.GetCurrentProcess().ProcessName);
        Assert.AreEqual(2, openCount);
    }

    [TestMethod]
    public async Task FailedInitialIdentityAcquisitionNeverReopensTheSelectedPid()
    {
        using var bus = new MetricBus(1);
        var processLookups = 0;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => throw new AssertFailedException("Capture must not open without a retained process identity."),
            getProcessById: processId =>
            {
                Assert.AreEqual(Environment.ProcessId, processId);
                processLookups++;
                var process = Process.GetProcessById(processId);
                if (processLookups == 1) process.Dispose();
                return process;
            });

        var failed = await PublishAndReadAsync(provider, bus);
        AssertValueless(failed.Fps, FpsId, MetricState.Error);
        Assert.AreEqual("target_identity_failed", failed.Fps.ErrorCode);
        AssertValueless(failed.Application, ApplicationId, MetricState.Error);
        Assert.AreEqual("target_identity_failed", failed.Application.ErrorCode);

        await Task.Delay(TimeSpan.FromMilliseconds(5200));
        var afterRetryWindow = await PublishAndReadAsync(provider, bus);
        AssertValueless(afterRetryWindow.Fps, FpsId, MetricState.Error);
        Assert.AreEqual("target_identity_failed", afterRetryWindow.Fps.ErrorCode);
        AssertValueless(afterRetryWindow.Application, ApplicationId, MetricState.Error);
        Assert.AreEqual("target_identity_failed", afterRetryWindow.Application.ErrorCode);
        Assert.AreEqual(1, processLookups);
    }

    [TestMethod]
    public async Task ExitedTargetStopsSessionAndIsNeverReopenedByPid()
    {
        using var target = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c timeout /t 60 /nobreak >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        }) ?? throw new AssertFailedException("Could not start the controlled target process.");
        using var bus = new MetricBus(1);
        using var capture = new FakeCapture(new PresentMonReading(MetricState.Fresh, 60, 16.6));
        var openCount = 0;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, target.Id, process =>
        {
            Assert.AreEqual(target.Id, process.Id);
            openCount++;
            return capture;
        });

        var fresh = await PublishAndReadAsync(provider, bus);
        Assert.AreEqual(MetricState.Fresh, fresh.Application.State);
        Assert.AreEqual("cmd", fresh.Application.Value!.Value.AsString(), true);

        target.Kill(entireProcessTree: true);
        await target.WaitForExitAsync();

        var stopped = await PublishAndReadAsync(provider, bus);
        AssertValueless(stopped.Fps, FpsId, MetricState.Stopped);
        AssertValueless(stopped.FrameTime, FrameTimeId, MetricState.Stopped);
        AssertValueless(stopped.P1, P1Id, MetricState.Stopped);
        AssertValueless(stopped.Application, ApplicationId, MetricState.Stopped);
        Assert.AreEqual(1, openCount);
        Assert.IsTrue(capture.IsDisposed);
        var stoppedAgain = await PublishAndReadAsync(provider, bus);
        AssertValueless(stoppedAgain.Application, ApplicationId, MetricState.Stopped);
        Assert.AreEqual(1, openCount);
    }

    [TestMethod]
    public void P1WarmupRequiresTenSecondsAndRecentDisplayEvidence()
    {
        var first = 10_000L;
        var tenSeconds = Stopwatch.Frequency * 10L;
        var twoSeconds = Stopwatch.Frequency * 2L;

        Assert.IsFalse(PresentMonCapture.HasP1Window(first, first + tenSeconds - 1, first + tenSeconds - 1));
        Assert.IsTrue(PresentMonCapture.HasP1Window(first, first + tenSeconds, first + tenSeconds));
        Assert.IsTrue(PresentMonCapture.HasP1Window(first, first + tenSeconds - twoSeconds,
            first + tenSeconds));
        Assert.IsFalse(PresentMonCapture.HasP1Window(first, first + tenSeconds - twoSeconds - 1,
            first + tenSeconds));
        Assert.IsFalse(PresentMonCapture.HasP1Window(0, first, first + tenSeconds));
    }

    [TestMethod]
    public void P1QueryThatOutlivesItsDisplayEvidenceCannotDeliverAFreshNumber()
    {
        long started = Stopwatch.Frequency * 20;
        long deadline = started + Stopwatch.Frequency * 2;
        (MetricState State, double? Fps, string? Code) fresh = (MetricState.Fresh, 80d, null);
        Assert.IsTrue(PresentMonCapture.HasP1Window(started / 2, started, started));
        Assert.AreEqual(fresh, PresentMonCapture.CompleteP1(fresh, started, deadline));
        var delayed = PresentMonCapture.CompleteP1(fresh, started, deadline + 1);
        Assert.AreEqual(MetricState.Unavailable, delayed.State);
        Assert.IsNull(delayed.Fps);
        Assert.IsNull(delayed.Code);
        (MetricState State, double? Fps, string? Code) failed = (MetricState.Error, null, "multiple_swap_chains");
        Assert.AreEqual(failed, PresentMonCapture.CompleteP1(failed, started, deadline + 1));
    }

    [TestMethod]
    public void DynamicQueryRowsUsePresentMonSixteenByteStride()
    {
        Assert.AreEqual(16UL, PresentMonCapture.GetDynamicQueryRowStride(sizeof(double)));
        Assert.AreEqual(16UL, PresentMonCapture.GetDynamicQueryRowStride(16));
        Assert.AreEqual(32UL, PresentMonCapture.GetDynamicQueryRowStride(17));
    }

    [TestMethod]
    public void P1RegistrationRetryWaitsForDelayAndOnlyRetriesTransientFailures()
    {
        Assert.IsTrue(PresentMonCapture.IsP1RegistrationRetryable(MetricState.Error, "presentmon_api_failure"));
        Assert.IsTrue(PresentMonCapture.IsP1RegistrationRetryable(MetricState.Unavailable, "presentmon_unavailable"));
        Assert.IsFalse(PresentMonCapture.IsP1RegistrationRetryable(MetricState.Error, "presentmon_query_layout"));
        Assert.IsFalse(PresentMonCapture.IsP1RegistrationRetryable(MetricState.Unavailable, null));
        Assert.IsFalse(PresentMonCapture.IsP1RegistrationRetryDue(99, 100));
        Assert.IsTrue(PresentMonCapture.IsP1RegistrationRetryDue(100, 100));
    }

    private static async Task<(MetricSnapshot Fps, MetricSnapshot FrameTime, MetricSnapshot P1, MetricSnapshot Application)> PublishAndReadAsync(
        PresentMonTelemetryProvider provider, MetricBus bus)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var fps = ReadNextAsync(bus, FpsId, cancellation.Token);
        var frameTime = ReadNextAsync(bus, FrameTimeId, cancellation.Token);
        var p1 = ReadNextAsync(bus, P1Id, cancellation.Token);
        var application = ReadNextAsync(bus, ApplicationId, cancellation.Token);
        await provider.PublishNextAsync(cancellation.Token);
        return (await fps, await frameTime, await p1, await application);
    }

    private static async Task<MetricSnapshot> ReadNextAsync(
        MetricBus bus, MetricId id, CancellationToken cancellationToken)
    {
        await foreach (var snapshot in bus.Subscribe(id, cancellationToken)) return snapshot;
        throw new AssertFailedException("Metric subscription ended before a snapshot arrived.");
    }

    private static void AssertSnapshot(MetricRegistry registry, MetricSnapshot snapshot, MetricId id,
        double value, string name, string unit, string semanticType)
    {
        Assert.AreEqual(id, snapshot.MetricId);
        Assert.IsTrue(registry.TryGet(id, out var descriptor));
        Assert.AreEqual(name, descriptor!.DisplayName);
        Assert.AreEqual(semanticType, descriptor.SemanticType);
        Assert.AreEqual(MetricValueKind.Double, descriptor.ValueKind);
        Assert.AreEqual(unit, descriptor.Unit);
        Assert.AreEqual(MetricState.Fresh, snapshot.State);
        Assert.AreEqual(MetricConfidence.Measured, snapshot.Confidence);
        Assert.AreEqual(value, snapshot.Value!.Value.AsDouble(), 0.000001);
        Assert.IsNull(snapshot.ErrorCode);
    }

    private static void AssertValueless(MetricSnapshot snapshot, MetricId id, MetricState state)
    {
        Assert.AreEqual(id, snapshot.MetricId);
        Assert.AreEqual(state, snapshot.State);
        Assert.IsNull(snapshot.Value);
        Assert.AreEqual(MetricConfidence.Unknown, snapshot.Confidence);
    }

    private static void AssertApplication(MetricSnapshot snapshot, MetricState state, string? name = null)
    {
        Assert.AreEqual(ApplicationId, snapshot.MetricId);
        Assert.AreEqual(state, snapshot.State);
        Assert.AreEqual("Windows", snapshot.Source);
        if (state == MetricState.Fresh)
        {
            Assert.AreEqual(MetricConfidence.Measured, snapshot.Confidence);
            Assert.AreEqual(name, snapshot.Value!.Value.AsString());
            Assert.IsNull(snapshot.ErrorCode);
        }
        else
        {
            Assert.IsNull(snapshot.Value);
            Assert.AreEqual(MetricConfidence.Unknown, snapshot.Confidence);
        }
    }

    private sealed class FakeCapture(params PresentMonReading[] readings) : IPresentMonCapture
    {
        private readonly Queue<PresentMonReading> _readings = new(readings);

        public static FakeCapture InSession(params PresentMonReading[] readings) => new(
            new[] { new PresentMonReading(MetricState.Unavailable) }.Concat(readings.Select(r =>
                r.State == MetricState.Fresh ? r with { IntervalBounds = new(1000, 2000) } : r)).ToArray());

        public long ReceiptQpc() => PollCount > 1 ? 2500 : 1000;

        public Exception? PollError { get; init; }
        public int PollCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public PresentMonReading Poll()
        {
            PollCount++;
            if (PollError is not null) throw PollError;
            return _readings.Dequeue();
        }

        public void Dispose() => IsDisposed = true;
    }

    internal static async Task PublishSyntheticReadingAsync(MetricRegistry registry, MetricBus bus)
    {
        using var provider = CreateSyntheticProvider(registry, bus);
        await provider.PublishNextAsync();
    }

    internal static PresentMonTelemetryProvider CreateSyntheticProvider(MetricRegistry registry, MetricBus bus)
    {
        var capture = new FakeCapture(
            new PresentMonReading(MetricState.Fresh, 60, 16.6, IntervalBounds: new(1000, 2000)),
            new PresentMonReading(MetricState.Fresh, 60, 16.6, IntervalBounds: new(2000, 3000)));
        // These coexistence checks exercise metric publication, without a recorded application session.
        return new PresentMonTelemetryProvider(registry, bus, Environment.ProcessId,
            _ => capture, static _ => null, qpcClock: () => 1000L * (capture.PollCount + 1));
    }
}
