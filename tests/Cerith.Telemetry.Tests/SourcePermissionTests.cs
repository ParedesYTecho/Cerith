#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class SourcePermissionTests
{
    private static readonly string[] Ai =
    [
        "codex", "cursor", "antigravity", "ark-coding-plan", "ark-agent-plan", "zcode",
        "github-copilot", "opencode-go", "kiro", "command-code", "qoder-cn", "opencode-activity", "mistral-billing", "openrouter-daily",
        "claude-desktop", "claude-callback", "antigravity-callback", "antigravity-cli", "claude-statusline", "muse-import", "kimi-snapshot",
        "antigravity-statusline", "claude-usage-report", "deepseek-balance-import"
    ];

    private string _local = "";
    private string SettingsPath => Path.Combine(_local, "Cerith", "sources.json");

    [TestInitialize]
    public void Init() => _local = Directory.CreateTempSubdirectory("cerith-permissions-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_local, recursive: true);

    [TestMethod]
    public async Task MissingSettingsDoNotStartAnySourceEvenWithAnExplicitPid()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
        Assert.IsFalse(Directory.Exists(Path.Combine(_local, "Cerith")));
    }

    [TestMethod]
    public async Task EachGrantStartsOnlyItsOwnSourceAndRevocationAppliesOnRestart()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        foreach (var id in Ai.Append("gaming").Append("hardware").Append("history"))
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { version = 1, enabled = new[] { id } }));
            CollectionAssert.AreEqual(new[] { id }, await Start(), id);
        }

        File.WriteAllText(SettingsPath, """{"version":1,"enabled":[]}""");
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
    }

    [TestMethod]
    public async Task RecordingDoesNotImplyGameOrAiCollection()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{"version":1,"enabled":["hardware","history"]}""", Encoding.UTF8);
        CollectionAssert.AreEquivalent(new[] { "hardware", "history" }, await Start());
    }

    [TestMethod]
    [DataRow("""{"version":1,"enabled":["codex","unknown"]}""")]
    [DataRow("""{"version":1,"enabled":["codex","codex"]}""")]
    [DataRow("""{"version":1,"enabled":[],"enabled":["codex"]}""")]
    [DataRow("""{"version":1,"enabled":["codex",null]}""")]
    [DataRow("""{"version":1,"enabled":["history","Gaming"]}""")]
    [DataRow("""{"version":1,"enabled":["codex"],"extra":true}""")]
    [DataRow("""{"version":2,"enabled":["codex"]}""")]
    [DataRow("""{"enabled":["codex"]}""")]
    [DataRow("""{"version":1,"enabled":["codex"]""")]
    public async Task InvalidPolicyStartsNoCollectors(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, json);
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
        Assert.AreEqual(json, File.ReadAllText(SettingsPath));
    }

    [TestMethod]
    public async Task OversizeAndUnreadableFilesCannotGrantConsent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        const string grant = """{"version":1,"enabled":["history","codex"]}""";
        File.WriteAllText(SettingsPath, grant.PadRight(4097));
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
        File.WriteAllText(SettingsPath, grant);
        using var locked = File.Open(SettingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
    }

    [TestMethod]
    public async Task CorruptSettingsNeverReactivatePreviouslyDisabledHardware()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{"version":1,"enabled":["cursor"]}""");
        CollectionAssert.AreEqual(new[] { "cursor" }, await Start());

        File.WriteAllText(SettingsPath, """{"version":1,"enabled":["hardware","codex"]""");
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
    }

    [TestMethod]
    public void WidgetAndServiceRequireTheConsentAwareStartupProtocol()
    {
        Assert.IsFalse(Program.TryParseTarget(["--ipc-version=1"], out _));
        Assert.IsFalse(Program.TryParseTarget(["--ipc-version=1", "--explicit-sources"], out _));
        Assert.IsFalse(Program.TryParseTarget([MetricIpcProtocol.LaunchArgument], out _));
        Assert.IsTrue(Program.TryParseTarget([MetricIpcProtocol.LaunchArgument, MetricIpcProtocol.ConsentArgument], out _));
        Assert.IsTrue(Program.TryParseTarget(["--pid", "123"], out var target));
        Assert.AreEqual(123, target);
    }

    [TestMethod]
    public async Task SelectorAndServiceAgreeOnEveryGrantAndOnTurningEverythingOff()
    {
        var current = SourcePermissions.Load(_local);
        Assert.AreEqual(SourcePolicyState.Missing, current.State);
        CollectionAssert.AreEquivalent(Ai.Concat(["hardware", "gaming", "history"]).ToArray(),
            SourcePermissions.Supported.ToArray());
        foreach (var grant in SourcePermissions.Supported)
        {
            current = current.Save([grant]);
            CollectionAssert.AreEqual(new[] { grant }, await Start());
        }
        current.Save([]);
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
        Assert.AreEqual(SourcePolicyState.Valid, SourcePermissions.Load(_local).State);
    }

    [TestMethod]
    public async Task ASecondEditorCannotRestoreRevokedAccessOrOverwriteUnexpectedContent()
    {
        var first = SourcePermissions.Load(_local);
        var second = SourcePermissions.Load(_local);
        var granted = first.Save(["codex", "history"]);
        Assert.ThrowsExactly<IOException>(() => second.Save(["hardware"]));
        var stale = SourcePermissions.Load(_local);
        var denied = granted.Save([]);
        Assert.ThrowsExactly<IOException>(() => stale.Save(["codex"]));
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());

        const string future = """{"version":2,"enabled":["hardware"]}""";
        File.WriteAllText(SettingsPath, future);
        Assert.ThrowsExactly<IOException>(() => denied.Save(["hardware"]));
        var invalid = SourcePermissions.Load(_local);
        Assert.AreEqual(SourcePolicyState.Invalid, invalid.State);
        Assert.ThrowsExactly<InvalidOperationException>(() => invalid.Save([]));
        Assert.AreEqual(future, File.ReadAllText(SettingsPath));
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
    }

    [TestMethod]
    public async Task AFailedSaveCannotPublishAPartialGrant()
    {
        var current = SourcePermissions.Load(_local).Save(["hardware"]);
        Assert.ThrowsExactly<InvalidDataException>(() => current.Save(["history", "History"]));
        Assert.ThrowsExactly<InvalidDataException>(() => current.Save(["gaming", "gaming"]));
        using (File.Open(SettingsPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsExactly<IOException>(() => current.Save(["history"]));
        CollectionAssert.AreEqual(new[] { "hardware" }, await Start());
        Assert.AreEqual(SourcePolicyState.Invalid, SourcePermissions.Load("").State);
    }

    [TestMethod]
    public async Task DeniedReplacementLeavesNeitherAnEnabledSourceNorATemporaryGrant()
    {
        var current = SourcePermissions.Load(_local).Save([]);
        using (File.Open(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => current.Save(["codex"]));
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(SettingsPath)!, "*.tmp").Length);
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start());
    }

    [TestMethod]
    public async Task RevokedDuringStartupDoesNotStartLaterSources()
    {
        SourcePermissions.Load(_local).Save(SourcePermissions.Supported);
        CollectionAssert.AreEqual(Array.Empty<string>(), await Start(stopBeforeLaunch: true));
        CollectionAssert.AreEqual(new[] { "history" }, await Start(stopDuringHistory: true));
        CollectionAssert.AreEqual(new[] { "history", "hardware", "gaming" }, await Start(stopDuringIpc: true));
    }

    [TestMethod]
    public async Task InitialHardwareDiscoveryFailureStillStartsWindowsCountersAndOtherGrantedSources()
    {
        var policy = SourcePermissions.Load(_local).Save(["hardware", "opencode-activity"]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var samples = new Dictionary<string, MetricSnapshot>();
        using var tap = bus.Tap(s => samples[s.MetricId.Value] = s);
        var discoveryAttempts = 0;
        var ipcStarted = false;
        var activityStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
        var sources = new ServiceSources(
            History: () => throw new AssertFailedException("History was not granted."),
            Hardware: () => new HardwareTelemetryProvider(registry, bus, () =>
            {
                discoveryAttempts++;
                throw new UnauthorizedAccessException("synthetic inventory error");
            }, readCpu: () => null, readMemory: () => (4096UL, 1024UL), readUptimeMs: () => 60000,
                readCpuFrequencyLimit: () => (2800d, null), readBattery: () => (0, 37)),
            Gaming: () => throw new AssertFailedException("Unexpected grant."),
            Server: () => { ipcStarted = true; return pending; },
            Ai: new Dictionary<string, Func<Task>>
            {
                ["opencode-activity"] = () => { activityStarted.TrySetResult(); return pending; }
            });

        var running = Program.RunSourcesAsync(sources, policy, registry, bus, stop);
        var started = await Task.WhenAny(running, activityStarted.Task);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreSame(activityStarted.Task, started);
        Assert.IsTrue(ipcStarted);
        Assert.AreEqual(1, discoveryAttempts);
        Assert.AreEqual(75d, samples["ram.usage"].Value!.Value.AsDouble());
        Assert.AreEqual(60L, samples["system.uptime.seconds"].Value!.Value.AsInt64());
        Assert.AreEqual(2800d, samples["cpu.clock.limit.windows.min"].Value!.Value.AsDouble());
        Assert.AreEqual(37d, samples["system.battery.charge"].Value!.Value.AsDouble());
        Assert.IsFalse(registry.GetSnapshot().Any(d => d.Id.Value.StartsWith("gpu.", StringComparison.Ordinal) ||
            d.Id.Value.StartsWith("storage.", StringComparison.Ordinal) || d.Id.Value.StartsWith("network.", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WindowsFrequencyAndBatteryRespectTheHardwareGrant(bool granted)
    {
        var policy = SourcePermissions.Load(_local).Save(granted ? ["hardware"] : []);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        const string id = "cpu.clock.limit.windows.min";
        var calls = 0;
        var batteryCalls = 0;
        var battery = new MetricId("system.battery.charge");
        var batterySample = new TaskCompletionSource<MetricSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var batteryTap = bus.Tap(s => { if (s.MetricId == battery) batterySample.TrySetResult(s); });
        var published = new TaskCompletionSource<MetricSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tap = bus.Tap(s => { if (s.MetricId.Value == id) published.TrySetResult(s); });
        var sources = new ServiceSources(
            History: () => throw new AssertFailedException("History was not granted."),
            Hardware: () => new HardwareTelemetryProvider(registry, bus, () => [],
                readCpu: () => null, readInterfaces: () => [], readMemory: () => (1024UL, 512UL),
                readUptimeMs: () => 60000,
                readCpuFrequencyLimit: () =>
                {
                    Interlocked.Increment(ref calls);
                    return (2800d, null);
                },
                readBattery: () =>
                {
                    Interlocked.Increment(ref batteryCalls);
                    return (0, 0);
                }),
            Gaming: () => throw new AssertFailedException("Gaming was not granted."),
            Server: () => Task.Delay(Timeout.InfiniteTimeSpan, stop.Token),
            Ai: new Dictionary<string, Func<Task>>());
        var running = Program.RunSourcesAsync(sources, policy, registry, bus, stop);
        try
        {
            if (granted)
            {
                var sample = await published.Task.WaitAsync(stop.Token);
                Assert.AreEqual(2800d, sample.Value!.Value.AsDouble());
                Assert.IsTrue(Volatile.Read(ref calls) > 0);
                Assert.AreEqual(0d, (await batterySample.Task.WaitAsync(stop.Token)).Value!.Value.AsDouble());
                Assert.IsTrue(Volatile.Read(ref batteryCalls) > 0);
                Assert.IsTrue(registry.TryGet(battery, out _));
                Assert.IsTrue(registry.TryGet(new MetricId(id), out _));
            }
            else
            {
                Assert.AreEqual(0, Volatile.Read(ref calls));
                Assert.AreEqual(0, Volatile.Read(ref batteryCalls));
                Assert.IsFalse(batterySample.Task.IsCompleted);
                Assert.IsFalse(registry.TryGet(battery, out _));
                Assert.IsFalse(published.Task.IsCompleted);
                Assert.IsFalse(registry.TryGet(new MetricId(id), out _));
            }
        }
        finally { await stop.CancelAsync(); await running.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    private async Task<string[]> Start(bool stopBeforeLaunch = false, bool stopDuringHistory = false, bool stopDuringIpc = false)
    {
        using var stop = new CancellationTokenSource();
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var sources = Program.CreateSources(registry, bus, 123, stop);
        CollectionAssert.AreEquivalent(Ai, sources.Ai.Keys.ToArray());
        var opened = new List<string>();
        var pending = Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
        var serverStarted = false;

        // Replace every side effect before running the production startup path. The
        // device probes return no instance, so this test never touches real sensors.
        sources = sources with
        {
            Hardware = () => { opened.Add("hardware"); return null!; },
            Gaming = () => { opened.Add("gaming"); return null!; },
            History = () => { opened.Add("history"); if (stopDuringHistory) stop.Cancel(); throw new UnauthorizedAccessException(); },
            Server = () =>
            {
                serverStarted = true;
                if (!stopDuringIpc) return pending;
                stop.Cancel();
                return Task.CompletedTask;
            },
            Ai = sources.Ai.Keys.ToDictionary(id => id, id => new Func<Task>(() =>
            {
                opened.Add(id);
                return pending;
            }), StringComparer.Ordinal)
        };
        if (stopBeforeLaunch) await stop.CancelAsync();
        var running = Program.RunSourcesAsync(sources, SourcePermissions.Load(_local), registry, bus, stop);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(!stopBeforeLaunch && !stopDuringHistory, serverStarted, "Only shutdown can prevent IPC startup.");
        Assert.AreEqual(serverStarted && !stopDuringIpc && opened.Contains("history"),
            registry.TryGet(new MetricId("cerith.history.dropped"), out _),
            "A failed history open reports recording health; an absent grant does not.");
        return opened.ToArray();
    }
}
