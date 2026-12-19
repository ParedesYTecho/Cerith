#nullable enable

using System;
using System.Diagnostics;
using System.IO;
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
    public void OnlyQuickExitsAccumulate()
    {
        Assert.AreEqual(3, ServiceSupervisor.NextFailures(2, TimeSpan.FromSeconds(5)));
        Assert.AreEqual(0, ServiceSupervisor.NextFailures(2, TimeSpan.FromMinutes(2)));
    }

    [TestMethod]
    public void LiveLaunchGetsTimeToClaimButCannotBlockOtherStartsForever()
    {
        using var live = Process.GetCurrentProcess();
        Assert.IsTrue(ServiceSupervisor.WaitingForClaim(live, TimeSpan.FromSeconds(7.6)));
        Assert.IsFalse(ServiceSupervisor.WaitingForClaim(live, TimeSpan.FromMinutes(1)));
        Assert.IsFalse(ServiceSupervisor.WaitingForClaim(null, TimeSpan.FromSeconds(1)));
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
        Assert.IsFalse(ServiceSupervisor.WaitingForClaim(child, TimeSpan.FromSeconds(1)));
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
