#nullable enable

using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Cerith.Core;

internal sealed class InstanceNames(string sid, int session, int version)
{
    private readonly string _account = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid)));
    private string Endpoint => FormattableString.Invariant($"{_account}.{session}.v{version}");

    // The account claim must outlive endpoint/version changes. Only the matching desktop can
    // activate a window, consume foreground telemetry or request shutdown.
    internal string Owner => $@"Global\Cerith.ServiceOwner.{_account}";
    internal string App => $@"Local\Cerith.App.{Endpoint}";
    internal string Service => $@"Local\Cerith.TelemetryService.{Endpoint}";
    internal string Pipe => $"Cerith.Metrics.{Endpoint}";

    // Match the exact set accepted at service start, not successful acquisition or
    // individual readings. No provider names or user-supplied text in object names.
    internal string Policy(SourcePermissions permissions)
    {
        var ids = string.Join(",", permissions.Enabled.Order(StringComparer.Ordinal));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids)));
        return $@"Local\Cerith.Sources.{Endpoint}.{digest}";
    }

    [SupportedOSPlatform("windows")]
    internal static InstanceNames Current { get; } = FromProcess();

    [SupportedOSPlatform("windows")]
    private static InstanceNames FromProcess()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return new(identity.User?.Value ?? throw new InvalidOperationException("Current user SID unavailable."),
            process.SessionId, MetricIpcProtocol.Version);
    }
}

/// <summary>
/// One process per user session for a name. The holder is told when someone signals that name:
/// the app brings its window forward, the service stops.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SingleInstance : IDisposable
{
    public static string AppName => InstanceNames.Current.App;
    public static string ServiceName => InstanceNames.Current.Service;

    private static readonly NamedWaitHandleOptions Local = new() { CurrentUserOnly = true, CurrentSessionOnly = true };
    private static readonly NamedWaitHandleOptions Account = new() { CurrentUserOnly = true, CurrentSessionOnly = false };

    private const string LegacyService = @"Local\Cerith.TelemetryService";

    public static bool ServiceClaimed => IsRunning(InstanceNames.Current.Owner, Account) || LegacyRunning(LegacyService);
    public static bool LegacyAppRunning => LegacyRunning(@"Local\Cerith.App");

    public static IDisposable MarkPolicy(SourcePermissions permissions) =>
        new Mutex(false, InstanceNames.Current.Policy(permissions), Local);

    public static bool HasLoadedPolicy(SourcePermissions permissions) =>
        IsRunning(ServiceName) && IsRunning(InstanceNames.Current.Policy(permissions));

    public static IDisposable? TryClaimService() => TryClaimService(InstanceNames.Current, LegacyService);

    internal static IDisposable? TryClaimService(InstanceNames names, string legacyName)
    {
        var owner = Claim(names.Owner, Account);
        if (owner is null) return null;
        // Reserve the legacy name atomically in *both* launch orders. No legacy stop event.
        try
        {
            var legacy = new Mutex(false, legacyName, out var created);
            if (created) return new ServiceLease(owner, legacy);
            legacy.Dispose();
        }
        catch (UnauthorizedAccessException) { owner.Dispose(); return null; }
        catch { owner.Dispose(); throw; }
        owner.Dispose();
        return null;
    }

    private sealed class ServiceLease(Mutex owner, Mutex legacy) : IDisposable
    {
        public void Dispose()
        {
            legacy.Dispose();
            owner.Dispose();
        }
    }

    private static bool LegacyRunning(string name)
    {
        // Never send the old unscoped stop event or join the old pipe.
        try
        {
            if (!Mutex.TryOpenExisting(name, out var legacy)) return false;
            legacy.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
    }

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _signal;
    private readonly RegisteredWaitHandle _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle signal, Action onSignal)
    {
        _mutex = mutex;
        _signal = signal;
        _wait = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => onSignal(), null, Timeout.Infinite, false);
    }

    /// <summary>Returns null when another process already holds the name.</summary>
    public static SingleInstance? TryAcquire(string name, Action onSignal)
    {
        // The event is created first, so a running instance can always be signalled.
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName(name), Local);
        Mutex? mutex = null;
        try
        {
            mutex = Claim(name, Local);
            if (mutex is not null) return new SingleInstance(mutex, signal, onSignal);
        }
        catch
        {
            mutex?.Dispose();
            signal.Dispose();
            throw;
        }
        signal.Dispose();
        return null;
    }

    private static Mutex? Claim(string name, NamedWaitHandleOptions options)
    {
        // The mutex is never owned: its existence is the claim, so any thread may release it.
        var mutex = new Mutex(false, name, options, out var createdNew);
        if (createdNew) return mutex;
        mutex.Dispose();
        return null;
    }

    public static bool IsRunning(string name) => IsRunning(name, Local);

    private static bool IsRunning(string name, NamedWaitHandleOptions options)
    {
        if (!Mutex.TryOpenExisting(name, options, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }

    public static bool Signal(string name)
    {
        if (!Mutex.TryOpenExisting(name, Local, out var owner)) return false;
        using (owner)
        {
            if (!EventWaitHandle.TryOpenExisting(SignalName(name), Local, out var signal)) return false;
            using (signal) return signal.Set();
        }
    }

    private static string SignalName(string name) => name + ".Signal";

    public void Dispose()
    {
        // Wait for a callback already running, so it cannot touch state the caller disposes next.
        using var done = new ManualResetEvent(false);
        if (_wait.Unregister(done)) done.WaitOne();
        _signal.Dispose();
        _mutex.Dispose();
    }
}
