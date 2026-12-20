#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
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
public sealed class GameDetectionTests
{
    private static readonly MonitorCoverage Display = new(1018, -1920, 0, 0, 1080);
    private static readonly ForegroundSample Game = new(new(11, 12, 100, Display), "SomeGame", 101);
    private static readonly ForegroundSample OtherGame = new(new(21, 22, 200, Display), "OtherGame", 201);
    private static readonly ForegroundSample Desktop = new(new(31, 32, 300, default), "SomeEditor", 301);

    private static TimeSpan Seconds(double value) => TimeSpan.FromSeconds(value);

    private static ForegroundSample ChangedMonitor(ForegroundSample sample, bool handleOnly) =>
        sample with
        {
            Window = sample.Window with
            {
                Monitor = handleOnly ? Display with { Handle = 1019 }
                    : Display with { Left = 0, Top = -1080, Right = 1920, Bottom = 0 }
            }
        };

    private static ForegroundSample CurrentGame()
    {
        using var self = Process.GetCurrentProcess();
        return new(new(1, 2, self.Id, Display), "SomeGame", self.StartTime.ToFileTimeUtc());
    }

    [TestMethod]
    public void LimitedQueryAndTrackedHandleAgreeForTheTestProcessWithoutFormattingIdentity()
    {
        var sample = CurrentGame();
        using var target = GameProcess.OpenTarget(sample.ProcessId);
        Assert.IsTrue(sample.CreatedAt > 0 && GameProcess.CreatedAt(sample.ProcessId) == sample.CreatedAt);
        Assert.IsTrue(GameProcess.CreatedAt(target) == sample.CreatedAt);
        Assert.AreEqual(nameof(MonitorCoverage), sample.Window.Monitor.ToString());
        Assert.AreEqual(nameof(ForegroundWindow), sample.Window.ToString());
        Assert.AreEqual(nameof(ForegroundSample), sample.ToString());
        Assert.AreEqual(nameof(GameTarget), new GameTarget(sample.ProcessId, false, sample.CreatedAt).ToString());
    }

    [TestMethod]
    public void ProbeRejectsChangesDuringTheReadAndRefreshesTheNameOnPidReuse()
    {
        var probe = new ForegroundProbe();
        var first = Game.Window;
        foreach (var changed in new ForegroundWindow?[] { null, OtherGame.Window,
            first with { Handle = 13 }, first with { ThreadId = 14 }, first with { Monitor = default } })
        {
            var calls = 0;
            Assert.IsNull(probe.ReadStable(() => ++calls == 1 ? first : changed, _ => 1, _ => "Game"));
        }
        var generation = 0;
        Assert.IsNull(probe.ReadStable(() => first, _ => ++generation, _ => "Game"));
        Assert.IsNull(probe.ReadStable(() => first, _ => 0, _ => "Game"));
        Assert.IsNull(probe.ReadStable(() => first, _ => throw new Win32Exception(5), _ => "Game"));
        Assert.AreEqual("Game", probe.ReadStable(() => first, _ => 1, _ => "Game")?.ProcessName);
        var cached = probe.ReadStable(() => first, _ => 1, _ => throw new AssertFailedException("Unchanged owner."));
        Assert.AreEqual("Game", cached?.ProcessName);
        var reused = probe.ReadStable(() => first, _ => 2, _ => "MSEdge");
        Assert.AreEqual("MSEdge", reused?.ProcessName);
        var selector = new GameTargetSelector();
        selector.Next(reused, true, Seconds(0));
        Assert.IsNull(selector.Next(reused, true, Seconds(2)).ProcessId);
    }

    [TestMethod]
    public void DwellRequiresTheSameWindowThreadAndProcessLifetime()
    {
        foreach (var changed in new[] { Game with { CreatedAt = 102 },
            Game with { Window = Game.Window with { Handle = 35 } },
            Game with { Window = Game.Window with { ThreadId = 36 } } })
        {
            var selector = new GameTargetSelector();
            selector.Next(Game, true, Seconds(0));
            Assert.IsNull(selector.Next(changed, true, Seconds(2)).ProcessId);
            Assert.AreEqual(changed.CreatedAt, selector.Next(changed, true, Seconds(4)).CreatedAt);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MonitorChangeDuringTheReadInvalidatesTheForegroundSample(bool handleOnly)
    {
        var probe = new ForegroundProbe();
        var moved = ChangedMonitor(Game, handleOnly);
        var calls = 0;
        Assert.IsNull(probe.ReadStable(() => ++calls == 1 ? Game.Window : moved.Window,
            _ => Game.CreatedAt, _ => Game.ProcessName));
        Assert.AreEqual(2, calls);
        Assert.AreEqual(moved, probe.ReadStable(() => moved.Window, _ => moved.CreatedAt, _ => moved.ProcessName));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MonitorChangeRestartsDwellForTheSameWindow(bool handleOnly)
    {
        var selector = new GameTargetSelector();
        var moved = ChangedMonitor(Game, handleOnly);
        Assert.IsNull(selector.Next(Game, true, Seconds(0)).ProcessId);
        Assert.IsNull(selector.Next(moved, true, Seconds(2)).ProcessId);
        Assert.AreEqual(new GameTarget(Game.ProcessId, true, Game.CreatedAt), selector.Next(moved, true, Seconds(4)));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(false, false)]
    public void MonitorChangeCannotCombineProofAcrossPollsOrWithinOnePoll(bool handleOnly, bool duringPoll)
    {
        var selector = Probing();
        var moved = ChangedMonitor(Game, handleOnly);
        Step(selector, Game, true, true, Seconds(3));
        Step(selector, Game, true, true, Seconds(5));

        var before = duringPoll ? Game : moved;
        selector.Next(before, true, Seconds(6));
        Assert.IsTrue(selector.Observe(before, moved, Seconds(6)).Probation);
        var restarted = duringPoll ? 7 : 6;
        if (duringPoll) Assert.IsTrue(Step(selector, moved, true, true, Seconds(restarted)).Probation);
        Assert.IsTrue(Step(selector, moved, true, true, Seconds(restarted + 2)).Probation);
        Assert.AreEqual(new GameTarget(Game.ProcessId, false, Game.CreatedAt),
            Step(selector, moved, true, true, Seconds(restarted + 3)));
    }

    [TestMethod]
    public void MissingOrInvalidMonitorCannotSupplyDwellOrProof()
    {
        foreach (var monitor in new[] { Display with { Handle = 0 }, Display with { Right = Display.Left },
            Display with { Bottom = Display.Top - 1 } })
        {
            var invalid = Game with { Window = Game.Window with { Monitor = monitor } };
            Assert.IsNull(new ForegroundProbe().ReadStable(() => invalid.Window, _ => invalid.CreatedAt, _ => invalid.ProcessName));
            var selector = new GameTargetSelector();
            Assert.IsNull(selector.Next(Game, true, Seconds(0)).ProcessId);
            Assert.IsNull(selector.Next(invalid, true, Seconds(2)).ProcessId);
            Assert.IsNull(selector.Next(invalid, true, Seconds(4)).ProcessId);
            Assert.IsNull(selector.Next(Game, true, Seconds(5)).ProcessId);
            Assert.AreEqual(new GameTarget(Game.ProcessId, true, Game.CreatedAt), selector.Next(Game, true, Seconds(7)));
            Step(selector, Game, true, true, Seconds(8));
            Step(selector, Game, true, true, Seconds(10));
            Assert.IsTrue(Step(selector, invalid, true, true, Seconds(11)).Probation);
            Assert.IsTrue(Step(selector, Game, true, true, Seconds(12)).Probation);
            Assert.IsTrue(Step(selector, Game, true, true, Seconds(14)).Probation);
            Assert.AreEqual(new GameTarget(Game.ProcessId, false, Game.CreatedAt),
                Step(selector, Game, true, true, Seconds(15)));
        }
    }

    [TestMethod]
    public void BackgroundFramesCannotCompleteProbationAndAProvenGameSurvivesAltTab()
    {
        var selector = Probing();
        Step(selector, Game, true, true, Seconds(3));
        Step(selector, Game, true, true, Seconds(4));
        foreach (var t in new[] { 5, 6, 7, 8 })
            Assert.IsTrue(Step(selector, Desktop, true, true, Seconds(t)).Probation);

        Assert.IsTrue(Step(selector, Game, true, true, Seconds(9)).Probation);
        Assert.IsTrue(Step(selector, Game, true, true, Seconds(11)).Probation);
        var confirmed = Step(selector, Game, true, true, Seconds(12));
        Assert.AreEqual(new GameTarget(Game.ProcessId, false, Game.CreatedAt), confirmed);
        Assert.AreEqual(confirmed, Step(selector, Desktop, true, true, Seconds(13)));
    }

    [TestMethod]
    public void ANewWindowOrThreadForTheSameProcessNeedsItsOwnFrameProof()
    {
        foreach (var changed in new[] { Game with { Window = Game.Window with { Handle = 35 } },
            Game with { Window = Game.Window with { ThreadId = 36 } } })
        {
            var selector = Probing();
            Step(selector, Game, true, true, Seconds(3));
            Step(selector, Game, true, true, Seconds(5));
            Assert.IsTrue(Step(selector, changed, true, true, Seconds(6)).Probation);
            Assert.IsTrue(Step(selector, changed, true, true, Seconds(8)).Probation);
            Assert.AreEqual(new GameTarget(Game.ProcessId, false, Game.CreatedAt),
                Step(selector, changed, true, true, Seconds(9)));
        }
    }

    [TestMethod]
    public void AChangeDuringTheQualifyingPollRevokesAllPriorFrameEvidence()
    {
        foreach (var after in new ForegroundSample?[] { null, OtherGame, Game with { CreatedAt = 102 },
            Game with { Window = Game.Window with { ProcessId = 999 } },
            Game with { Window = Game.Window with { Handle = 35 } },
            Game with { Window = Game.Window with { ThreadId = 36 } },
            Game with { Window = Game.Window with { Monitor = default } } })
        {
            var selector = Probing();
            Step(selector, Game, true, true, Seconds(3));
            Step(selector, Game, true, true, Seconds(5));
            selector.Next(Game, true, Seconds(6));
            Assert.IsTrue(selector.Observe(Game, after, Seconds(6)).Probation);
            Assert.IsTrue(Step(selector, Game, true, true, Seconds(7)).Probation);
            Assert.IsTrue(Step(selector, Game, true, true, Seconds(9)).Probation);
            Assert.AreEqual(new GameTarget(Game.ProcessId, false, Game.CreatedAt),
                Step(selector, Game, true, true, Seconds(10)));
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task OnlyFreshProbationFramesRecheckTheForegroundAfterPolling(bool loseFocusDuringPoll, bool changeMonitorDuringPoll)
    {
        using var bus = new MetricBus(1);
        var game = CurrentGame();
        ForegroundSample? foreground = game;
        var reads = 0;
        var tick = 0;
        var confirmation = loseFocusDuringPoll || changeMonitorDuringPoll ? 17 : 10;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, null,
            _ => new Capture(() =>
            {
                if (tick == 10)
                {
                    if (loseFocusDuringPoll) foreground = null;
                    if (changeMonitorDuringPoll) foreground = ChangedMonitor(game, handleOnly: true);
                }
                return true;
            }, () => new(tick * 500, tick * 500 + 1000)), _ => "SomeGame",
            readForeground: () => { reads++; return foreground; }, clock: () => Seconds(tick * 0.5),
            qpcClock: () => tick * 500 + 1000);

        // After confirmation the desktop takes focus; the session still reaches its first whole window.
        for (; tick <= confirmation + 2; tick++)
        {
            foreground = tick > confirmation ? null : game;
            var result = await PublishAsync(provider, bus);
            if (tick < confirmation)
            {
                Assert.IsNull(result.Application.Value);
                Assert.IsNull(result.Fps.Value);
            }
            else
            {
                Assert.AreEqual("SomeGame", result.Application.Value!.Value.AsString());
                if (tick < confirmation + 2) Assert.IsNull(result.Fps.Value);
                else Assert.AreEqual(60d, result.Fps.Value!.Value.AsDouble());
            }
        }
        const int firstProbationTick = 4;
        Assert.AreEqual(tick + (confirmation - firstProbationTick + 1), reads);
    }

    [TestMethod]
    public void WindowChangesDoNotDropAProvenGameButProcessReplacementRestartsDwell()
    {
        var selector = Probing();
        Step(selector, Game, true, true, Seconds(3));
        Step(selector, Game, true, true, Seconds(5));
        var confirmed = Step(selector, Game, true, true, Seconds(6));
        Assert.AreEqual(new GameTarget(100, false, Game.CreatedAt), confirmed);
        Assert.AreEqual(confirmed, Step(selector, ChangedMonitor(Game, handleOnly: true), true, true, Seconds(6.125)));
        Assert.AreEqual(confirmed, Step(selector, ChangedMonitor(Game, handleOnly: false), true, true, Seconds(6.25)));
        var reparented = Game with { Window = Game.Window with { Handle = 31 } };
        Assert.AreEqual(confirmed, Step(selector, reparented, true, true, Seconds(6.5)));
        var replacement = reparented with { CreatedAt = 102 };
        Assert.IsNull(selector.Next(replacement, true, Seconds(7)).ProcessId);
        Assert.AreEqual(new GameTarget(100, true, 102), selector.Next(replacement, true, Seconds(9)));
    }

    [TestMethod]
    public void RejectedLifetimeDoesNotBlockAnotherProcessWithTheSamePid()
    {
        var selector = Probing();
        Assert.IsNull(selector.Next(Game, true, Seconds(17)).ProcessId);
        var next = Game with { CreatedAt = 102 };
        Assert.IsNull(selector.Next(next, true, Seconds(18)).ProcessId);
        Assert.AreEqual(new GameTarget(100, true, 102), selector.Next(next, true, Seconds(20)));
    }

    [TestMethod]
    public async Task ReusedPidBetweenDwellAndCaptureCannotOpenPresentMon()
    {
        using var bus = new MetricBus(1);
        var clock = TimeSpan.Zero;
        var opens = 0;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, null,
            _ => { opens++; return new SteadyCapture(); }, _ => "SomeGame",
            readForeground: () => CurrentGame() with { CreatedAt = 1 }, clock: () => clock);
        await PublishAsync(provider, bus);
        clock = Seconds(2);
        var rejected = await PublishAsync(provider, bus);
        Assert.AreEqual(0, opens);
        Assert.IsNull(rejected.Fps.Value);
        Assert.IsNull(rejected.Application.Value);
    }

    [TestMethod]
    public void CaptureThatFinishesOnDeadlineCannotProveTheGame()
    {
        var selector = Probing();
        Step(selector, Game, true, true, Seconds(14));
        Step(selector, Game, true, true, Seconds(16));
        Assert.IsTrue(selector.Next(Game, true, Seconds(16.5)).Probation);
        Assert.IsNull(selector.Observe(Game, Game, Seconds(17)).ProcessId);
    }

    [TestMethod]
    [DataRow(6, false)]
    [DataRow(6, true)]
    [DataRow(17, true)]
    public async Task OldFramesCannotConfirmAGameAfterSilenceOrTimeout(int second, bool fresh)
    {
        using var bus = new MetricBus(1);
        var clock = TimeSpan.Zero;
        var reads = 0;
        var game = CurrentGame();
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, null,
            _ => new Capture(() => fresh || clock < Seconds(second)), _ => "SomeGame",
            readForeground: () => { reads++; return game; },
            clock: () => clock);

        foreach (var time in new[] { 0, 2, 2.5, (double)second })
        {
            clock = Seconds(time);
            var before = reads;
            var result = await PublishAsync(provider, bus);
            if (time == second && !fresh) Assert.AreEqual(before + 1, reads);
            Assert.IsNull(result.Application.Value);
            Assert.IsNull(result.Fps.Value);
        }
    }

    [TestMethod]
    public async Task FirstFullyContainedWindowBelongsToTheConfirmedSession()
    {
        using var bus = new MetricBus(1);
        var observed = DateTimeOffset.UnixEpoch.AddDays(1);
        var qpc = 2000L;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => new SteadyCapture(observedAt: () => observed, bounds: () => new(qpc - 1000, qpc)),
            _ => "Chosen", receiptClock: () => observed, qpcClock: () => qpc);
        var samples = new List<MetricSnapshot>();
        using var tap = bus.Tap(samples.Add);

        var dir = Directory.CreateTempSubdirectory("cerith-game-");
        try
        {
            var path = Path.Combine(dir.FullName, "history.db");
            using (var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path), HistoryRetention.Default,
                TimeSpan.FromSeconds(30), 16))
            {
                await provider.PublishNextAsync();
                observed = observed.AddSeconds(1);
                qpc += 1000;
                await provider.PublishNextAsync();
                recorder.Flush();
            }
            using var store = HistoryStore.OpenReader(path);
            var game = store.ReadSessions(DateTimeOffset.UnixEpoch, observed.AddSeconds(1)).Single();
            var stat = game.Stats.Single(s => s.MetricId.Value == "game.fps.display.interval");
            Assert.AreEqual((1L, 60d), (stat.Count, stat.Average));
            var maximum = game.Stats.Single(s => s.MetricId.Value == "game.frametime.display.interval.max");
            Assert.AreEqual((1L, 24d), (maximum.Count, maximum.Max));
            Assert.AreEqual(14, samples.Count);
            Assert.AreEqual(2, samples.Select(s => s.ObservedAt).Distinct().Count());
            var fps = samples.Where(s => s.MetricId.Value == "game.fps.display.interval").ToArray();
            Assert.AreEqual(MetricState.Unavailable, fps[0].State);
            Assert.AreEqual(observed, fps[1].ObservedAt);
        }
        finally { dir.Delete(recursive: true); }
    }

    private sealed class Capture(Func<bool> fresh, Func<PresentMonDisplayBounds>? bounds = null) : IPresentMonCapture
    {
        public PresentMonReading Poll() => fresh()
            ? new(MetricState.Fresh, 60, 16.6, HasRecentDisplayEvidence: true, IntervalBounds: bounds?.Invoke()) : new(MetricState.Unavailable);
        public void Dispose() { }
    }

    [TestMethod]
    public void BrowsersShellAndWindowedAppsNeverBecomeTargets()
    {
        var selector = new GameTargetSelector();
        foreach (var sample in new[] { Game with { ProcessName = "MSEdge" }, OtherGame with { ProcessName = "explorer" }, Desktop })
            for (var second = 0; second < 10; second++)
                Assert.IsNull(Step(selector, sample, true, true, Seconds(second)).ProcessId);
    }

    [TestMethod]
    public void FullscreenProcessIsProbedOnlyAfterTheDwell()
    {
        var selector = new GameTargetSelector();
        Assert.IsNull(Step(selector, Game, true, false, Seconds(0)).ProcessId);
        Assert.IsNull(Step(selector, Desktop, true, false, Seconds(1.5)).ProcessId);
        Assert.IsNull(Step(selector, Game, true, false, Seconds(2)).ProcessId);
        Assert.IsNull(Step(selector, Game, true, false, Seconds(3.5)).ProcessId);
        Assert.AreEqual(new GameTarget(100, true, Game.CreatedAt), Step(selector, Game, true, false, Seconds(4)));
    }

    [TestMethod]
    public void ThreeSecondsOfFramesProveTheGameAndAltTabKeepsIt()
    {
        var selector = Probing();
        Assert.IsTrue(Step(selector, Game, true, true, Seconds(3)).Probation);
        Assert.IsTrue(Step(selector, Game, true, false, Seconds(4)).Probation);
        Assert.IsTrue(Step(selector, Game, true, true, Seconds(5)).Probation);
        Assert.IsTrue(Step(selector, Game, true, true, Seconds(7)).Probation);
        Assert.AreEqual(new GameTarget(100, false, Game.CreatedAt), Step(selector, Game, true, true, Seconds(8)));
        Assert.AreEqual(new GameTarget(100, false, Game.CreatedAt), Step(selector, Desktop, true, false, Seconds(600)));
        Assert.AreEqual(new GameTarget(null, false, 0), Step(selector, Desktop, false, false, Seconds(601)));
    }

    [TestMethod]
    public void AnotherFullscreenGameReplacesTheTargetAfterTheDwell()
    {
        var selector = Probing();
        Step(selector, Game, true, true, Seconds(3));
        Step(selector, Game, true, true, Seconds(4));
        Step(selector, Game, true, true, Seconds(6));
        Assert.AreEqual(100, Step(selector, OtherGame, true, true, Seconds(7)).ProcessId);
        Assert.AreEqual(new GameTarget(200, true, OtherGame.CreatedAt), Step(selector, OtherGame, true, true, Seconds(9)));
    }

    [TestMethod]
    public void AProcessThatShowsNoFramesIsDroppedAndLeftAloneForAMinute()
    {
        var selector = Probing();
        Assert.AreEqual(100, Step(selector, Game, true, false, Seconds(16)).ProcessId);
        Assert.IsNull(Step(selector, Game, true, false, Seconds(17)).ProcessId);
        Assert.IsNull(Step(selector, Game, true, false, Seconds(70)).ProcessId);
        Assert.IsNull(Step(selector, Game, true, false, Seconds(77)).ProcessId);
        Assert.AreEqual(100, Step(selector, Game, true, false, Seconds(79)).ProcessId);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LabelAndValuesAreWithheldUntilTheDetectedGameIsProven(bool withholdIntervals)
    {
        using var bus = new MetricBus(1);
        var clock = TimeSpan.Zero;
        long Qpc() => 1000 + (long)clock.TotalMilliseconds;
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, null,
            _ => new SteadyCapture(withholdIntervals, bounds: () => new(Qpc() - 1000, Qpc())), _ => "SomeGame",
            readForeground: () => CurrentGame(),
            clock: () => clock, qpcClock: Qpc);

        var idle = await PublishAsync(provider, bus);
        Assert.AreEqual(MetricState.Stopped, idle.Fps.State);
        Assert.AreEqual(MetricState.Stopped, idle.Application.State);

        clock = Seconds(2);
        var probing = await PublishAsync(provider, bus);
        Assert.AreEqual(MetricState.Unavailable, probing.Fps.State);
        Assert.IsNull(probing.Fps.Value);
        Assert.AreEqual(MetricState.Unavailable, probing.Application.State);
        Assert.IsNull(probing.Application.Value);

        clock = Seconds(3);
        await PublishAsync(provider, bus);
        clock = Seconds(4);
        await PublishAsync(provider, bus);
        clock = Seconds(5);
        var proven = await PublishAsync(provider, bus);
        Assert.AreEqual(MetricState.Unavailable, proven.Fps.State);
        Assert.IsNull(proven.Fps.Value);
        Assert.AreEqual(PresentMonIntervalWindow.Unverified, proven.Fps.ErrorCode);
        Assert.AreEqual("SomeGame", proven.Application.Value!.Value.AsString());

        clock = Seconds(6);
        var next = await PublishAsync(provider, bus);
        Assert.AreEqual(withholdIntervals ? MetricState.Unavailable : MetricState.Fresh, next.Fps.State);
    }

    [TestMethod]
    public async Task AnExplicitPidIgnoresTheForeground()
    {
        using var bus = new MetricBus(1);
        using var provider = new PresentMonTelemetryProvider(new MetricRegistry(), bus, Environment.ProcessId,
            _ => new SteadyCapture(), _ => "Chosen",
            readForeground: () => throw new AssertFailedException("--pid must not probe the foreground."));

        var result = await PublishAsync(provider, bus);

        Assert.AreEqual("Chosen", result.Application.Value!.Value.AsString());
    }

    private static GameTarget Step(GameTargetSelector selector, ForegroundSample sample, bool alive, bool fresh, TimeSpan at)
    {
        selector.Next(sample, alive, at);
        return selector.Observe(sample, fresh ? sample : null, at);
    }

    private static GameTargetSelector Probing()
    {
        var selector = new GameTargetSelector();
        Step(selector, Game, true, false, Seconds(0));
        Assert.AreEqual(new GameTarget(100, true, Game.CreatedAt), Step(selector, Game, true, false, Seconds(2)));
        return selector;
    }

    private static async Task<(MetricSnapshot Fps, MetricSnapshot Application)> PublishAsync(
        PresentMonTelemetryProvider provider, MetricBus bus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var fps = ReadAsync(bus, new MetricId("game.fps.display.interval"), timeout.Token);
        var application = ReadAsync(bus, new MetricId("game.session.application"), timeout.Token);
        await provider.PublishNextAsync(timeout.Token);
        return (await fps, await application);
    }

    private static async Task<MetricSnapshot> ReadAsync(MetricBus bus, MetricId id, CancellationToken cancellationToken)
    {
        await foreach (var snapshot in bus.Subscribe(id, cancellationToken))
            return snapshot;
        throw new AssertFailedException("Metric subscription ended before a snapshot arrived.");
    }

    private sealed class SteadyCapture(bool withholdIntervals = false, Func<DateTimeOffset>? observedAt = null,
        Func<PresentMonDisplayBounds>? bounds = null) : IPresentMonCapture
    {
        public PresentMonReading Poll() => withholdIntervals
            ? new(MetricState.Unavailable, ErrorCode: PresentMonIntervalWindow.Unverified,
                HasRecentDisplayEvidence: true)
            : new(MetricState.Fresh, 60, 16.6, HasRecentDisplayEvidence: true,
                IntervalObservedAt: observedAt?.Invoke(), MaximumIntervalMilliseconds: 24, IntervalBounds: bounds?.Invoke());
        public void Dispose() { }
    }
}
