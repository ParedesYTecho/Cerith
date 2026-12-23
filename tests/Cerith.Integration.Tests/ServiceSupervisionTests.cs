#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ServiceSupervisionTests
{
    [TestMethod]
    public void ServiceIsExpectedNextToTheApp() =>
        Assert.AreEqual(Path.Combine(@"C:\app", "Cerith.TelemetryService.exe"),
            ServiceSupervisor.ResolvePath(["--theme=dark"], @"C:\app"));

    [TestMethod]
    public void ServicePathOptionWins() =>
        Assert.AreEqual(@"D:\build\svc.exe",
            ServiceSupervisor.ResolvePath([@"--service-path=D:\build\svc.exe"], @"C:\app"));

    [TestMethod]
    public void RestartDelayDoublesUpToFiveMinutes()
    {
        Assert.AreEqual(TimeSpan.Zero, ServiceSupervisor.Delay(0));
        Assert.AreEqual(TimeSpan.FromSeconds(2), ServiceSupervisor.Delay(1));
        Assert.AreEqual(TimeSpan.FromSeconds(8), ServiceSupervisor.Delay(3));
        Assert.AreEqual(TimeSpan.FromMinutes(5), ServiceSupervisor.Delay(9));
        Assert.AreEqual(TimeSpan.FromMinutes(5), ServiceSupervisor.Delay(int.MaxValue));
    }

    [TestMethod]
    public void OnlyQuickExitsThatNobodyAskedForAccumulate()
    {
        Assert.AreEqual(3, ServiceSupervisor.NextFailures(2, TimeSpan.FromSeconds(5), asked: false));
        Assert.AreEqual(0, ServiceSupervisor.NextFailures(2, TimeSpan.FromMinutes(2), asked: false));
        Assert.AreEqual(0, ServiceSupervisor.NextFailures(2, TimeSpan.FromSeconds(5), asked: true));
    }

    [TestMethod]
    public void UnclaimedLiveChildNeverStartsAnotherChild()
    {
        using var live = Process.GetCurrentProcess();
        Assert.IsFalse(ServiceSupervisor.NeedsStart(live, claimed: false));
        Assert.IsFalse(ServiceSupervisor.NeedsStart(null, claimed: true));
        Assert.IsTrue(ServiceSupervisor.NeedsStart(null, claimed: false));
    }

    [TestMethod]
    public void OnlyAnOwnedChildThatNeverClaimsIsKilled()
    {
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            ArgumentList = { "/d", "/k" }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
        });
        Assert.IsNotNull(child);
        try
        {
            ServiceSupervisor.KillIfStalled(child, claimed: true, ServiceSupervisor.ClaimTimeout);
            ServiceSupervisor.KillIfStalled(child, claimed: false, ServiceSupervisor.ClaimTimeout - TimeSpan.FromSeconds(1));
            Assert.IsFalse(child.WaitForExit(500));
            ServiceSupervisor.KillIfStalled(child, claimed: false, ServiceSupervisor.ClaimTimeout);
            Assert.IsTrue(child.WaitForExit(5_000));
            Assert.IsTrue(ServiceSupervisor.NeedsStart(child, claimed: false));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    [TestMethod]
    public void ChildThatExitedBeforeClaimDoesNotDelayRecovery()
    {
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            ArgumentList = { "/d", "/c", "exit", "0" }, UseShellExecute = false, CreateNoWindow = true
        });
        Assert.IsNotNull(child);
        Assert.IsTrue(child.WaitForExit(5_000));
        Assert.IsTrue(ServiceSupervisor.NeedsStart(child, claimed: false));
    }

    [TestMethod]
    public async Task ExplicitQuitCanStopAnAdoptedMatchingServiceWithoutAChildPipe()
    {
        int signals = 0;
        await ServiceSupervisor.StopServiceAsync(null, () => signals++);
        Assert.AreEqual(1, signals);
    }

    [TestMethod]
    public async Task BufferedChildStopSurvivesWidgetExitBeforeTheServiceStarts()
    {
        using var stop = new CancellationTokenSource();
        using var input = new MemoryStream([MetricIpcProtocol.WidgetStopByte]);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stop.Token.Register(() => ended.TrySetResult());
        await Cerith.TelemetryService.Program.RunWithWidgetControlAsync(input, stop, () => ended.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(stop.IsCancellationRequested);
    }

    [TestMethod]
    public async Task WidgetCanCancelSynchronousStartupWithoutWaitingForItsFirstAwait()
    {
        using var stop = new CancellationTokenSource();
        using var input = new MemoryStream([MetricIpcProtocol.WidgetStopByte]);
        bool observed = false;
        await Cerith.TelemetryService.Program.RunWithWidgetControlAsync(input, stop, () =>
        {
            observed = stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(4));
            return Task.CompletedTask;
        });
        Assert.IsTrue(observed);
    }

    [TestMethod]
    public async Task OpenControlPipeDoesNotBlockServiceStartOrIndependentExit()
    {
        var name = "cerith-widget-test-" + Guid.NewGuid().ToString("N");
        using var input = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var widget = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(input.WaitForConnectionAsync(deadline.Token), widget.ConnectAsync(deadline.Token));
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Cerith.TelemetryService.Program.RunWithWidgetControlAsync(input, stop, () =>
        {
            started.SetResult();
            return finish.Task;
        });
        await started.Task.WaitAsync(deadline.Token);
        Assert.IsFalse(stop.IsCancellationRequested);
        finish.SetResult();
        await run.WaitAsync(deadline.Token);
        // Only now close the peer, releasing the optional read independently of service exit.
        widget.Close();
        Assert.IsFalse(stop.IsCancellationRequested);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    public void EofOrUnknownByteDoesNotRequestStop(int command)
    {
        using var input = new MemoryStream(command < 0 ? [] : [(byte)command]);
        Assert.IsFalse(Cerith.TelemetryService.Program.ReadWidgetStop(input));
    }

    [TestMethod]
    public void WidgetControlIsAnExplicitMatchedPairProtocol()
    {
        string v = MetricIpcProtocol.LaunchArgument, consent = MetricIpcProtocol.ConsentArgument,
            control = MetricIpcProtocol.WidgetControlArgument;
        Assert.IsTrue(Cerith.TelemetryService.Program.TryParseTarget([v, consent, control], out var pid));
        Assert.IsNull(pid);
        Assert.IsTrue(Cerith.TelemetryService.Program.TryParseTarget([v, consent], out _));
        Assert.IsFalse(Cerith.TelemetryService.Program.TryParseTarget([v, control], out _));
        Assert.IsFalse(Cerith.TelemetryService.Program.TryParseTarget([v, consent, control, control], out _));
        Assert.IsFalse(Cerith.TelemetryService.Program.TryParseTarget(["--ipc-version=1", consent, control], out _));
    }

    [TestMethod]
    public async Task ConcurrentLoginsAndVersionsHaveOneServiceOwnerUntilRelease()
    {
        var account = Guid.NewGuid().ToString("N");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = Enumerable.Range(1, 8).Select(async session =>
        {
            await start.Task;
            return SingleInstance.TryClaimService(new(account, session, session % 2 + 1),
                $@"Local\Cerith.Test.{account}.{session}");
        }).ToArray();
        start.SetResult();
        var leases = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.AreEqual(1, leases.Count(lease => lease is not null));
            using var other = SingleInstance.TryClaimService(new(account + "b", 9, 1),
                $@"Local\Cerith.Test.{account}.9");
            Assert.IsNotNull(other);
        }
        finally { foreach (var lease in leases) lease?.Dispose(); }
        using var replacement = SingleInstance.TryClaimService(new(account, 1, 1), $@"Local\Cerith.Test.{account}.1");
        Assert.IsNotNull(replacement);
    }

    [TestMethod]
    public void LegacyServiceIsExcludedInBothLaunchOrdersWithoutALegacyStopSignal()
    {
        var names = new InstanceNames(Guid.NewGuid().ToString("N"), 1, 1);
        var legacyName = $@"Local\Cerith.Test.{Guid.NewGuid():N}";
        using (var legacy = new Mutex(false, legacyName))
            Assert.IsNull(SingleInstance.TryClaimService(names, legacyName));

        using var current = SingleInstance.TryClaimService(names, legacyName);
        Assert.IsNotNull(current);
        using var late = new Mutex(false, legacyName, out var created);
        Assert.IsFalse(created);
        Assert.IsFalse(EventWaitHandle.TryOpenExisting(legacyName + ".Signal", out _));
    }

    [TestMethod]
    public async Task ActivationShutdownAndMetricsStayWithTheMatchingAccountSessionAndVersion()
    {
        var account = Guid.NewGuid().ToString("N");
        var names = new InstanceNames(account, 1, 1);
        using var activated = new ManualResetEventSlim();
        using var stopped = new ManualResetEventSlim();
        using var app = SingleInstance.TryAcquire(names.App, activated.Set);
        using var service = SingleInstance.TryAcquire(names.Service, stopped.Set);
        Assert.IsNotNull(app);
        Assert.IsNotNull(service);
        using var bus = new MetricBus(1);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new NamedPipeMetricServer(names.Pipe, bus, new MetricRegistry()).RunAsync(stop.Token);
        try
        {
            var id = new MetricId("test.metric");
            foreach (var other in new InstanceNames[] { new(account + "b", 1, 1), new(account, 2, 1), new(account, 1, 2) })
            {
                Assert.IsFalse(SingleInstance.Signal(other.App));
                Assert.IsFalse(SingleInstance.Signal(other.Service));
                await using var wrong = new NamedPipeMetricClient(other.Pipe);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                await Assert.ThrowsAsync<OperationCanceledException>(() => wrong.ConnectAsync(id, timeout.Token));
            }
            Assert.IsFalse(activated.IsSet);
            Assert.IsFalse(stopped.IsSet);
            var match = new InstanceNames(account, 1, 1);
            await using var client = new NamedPipeMetricClient(match.Pipe);
            await client.ConnectAsync(id, stop.Token);
            Assert.IsTrue(SingleInstance.Signal(match.App));
            Assert.IsTrue(activated.Wait(TimeSpan.FromSeconds(3)));
            Assert.IsFalse(stopped.IsSet);
            Assert.IsTrue(SingleInstance.Signal(match.Service));
            Assert.IsTrue(stopped.Wait(TimeSpan.FromSeconds(3)));
        }
        finally
        {
            await stop.CancelAsync();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public void ServiceConfirmationRequiresMatchingGrantsSessionAndVersion()
    {
        var directory = Directory.CreateTempSubdirectory("cerith-service-policy-");
        try
        {
            var account = Guid.NewGuid().ToString("N");
            var names = new InstanceNames(account, 2, 2);
            var original = SourcePermissions.Load(directory.FullName).Save(["hardware", "codex"]);
            var reordered = original.Save(["codex", "hardware"]);
            var revoked = reordered.Save(["hardware"]);
            var marker = names.Policy(original);
            using (var running = SingleInstance.TryAcquire(marker, () => { }))
            {
                Assert.IsNotNull(running);
                Assert.IsTrue(SingleInstance.IsRunning(names.Policy(reordered)));
                Assert.IsFalse(SingleInstance.IsRunning(names.Policy(revoked)));
                Assert.IsFalse(SingleInstance.IsRunning(new InstanceNames(account, 2, 1).Policy(original)));
                Assert.IsFalse(SingleInstance.IsRunning(new InstanceNames(account, 1, 2).Policy(original)));
                Assert.IsFalse(SingleInstance.IsRunning(new InstanceNames(account + "b", 2, 2).Policy(original)));
            }
            Assert.IsFalse(SingleInstance.IsRunning(marker));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void SecondInstanceIsRefusedUntilTheFirstEnds()
    {
        var name = $@"Local\Cerith.Test.{Guid.NewGuid():N}";
        Assert.IsFalse(SingleInstance.IsRunning(name));
        var first = SingleInstance.TryAcquire(name, () => { });
        Assert.IsNotNull(first);
        Assert.IsTrue(SingleInstance.IsRunning(name));
        Assert.IsNull(SingleInstance.TryAcquire(name, () => { }));
        first.Dispose();
        Assert.IsFalse(SingleInstance.IsRunning(name));
    }

    [TestMethod]
    public void SignalReachesTheRunningInstance()
    {
        var name = $@"Local\Cerith.Test.{Guid.NewGuid():N}";
        Assert.IsFalse(SingleInstance.Signal(name));
        using var received = new ManualResetEventSlim();
        using var instance = SingleInstance.TryAcquire(name, received.Set);
        Assert.IsTrue(SingleInstance.Signal(name));
        Assert.IsTrue(received.Wait(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public void DisposeWaitsForARunningSignalCallback()
    {
        var name = $@"Local\Cerith.Test.{Guid.NewGuid():N}";
        using var entered = new ManualResetEventSlim();
        var finished = false;
        var instance = SingleInstance.TryAcquire(name, () =>
        {
            entered.Set();
            Thread.Sleep(200);
            Volatile.Write(ref finished, true);
        })!;
        SingleInstance.Signal(name);
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
        instance.Dispose();
        Assert.IsTrue(Volatile.Read(ref finished));
    }
}
