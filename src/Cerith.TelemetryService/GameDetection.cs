#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

internal readonly record struct MonitorCoverage(nint Handle, int Left, int Top, int Right, int Bottom)
{
    internal bool IsValid => Handle != 0 && Right > Left && Bottom > Top;

    public override string ToString() => nameof(MonitorCoverage);
}

internal readonly record struct ForegroundWindow(nint Handle, uint ThreadId, int ProcessId, MonitorCoverage Monitor)
{
    internal bool IsEligible => Handle != 0 && ThreadId > 0 && ProcessId > 0 && Monitor.IsValid;

    public override string ToString() => nameof(ForegroundWindow);
}

internal readonly record struct ForegroundSample(ForegroundWindow Window, string ProcessName, long CreatedAt)
{
    internal int ProcessId => Window.ProcessId;

    internal bool StillForeground(ForegroundSample? after, int target, long createdAt) =>
        Window.IsEligible &&
        ProcessId == target && CreatedAt > 0 && CreatedAt == createdAt && this == after;

    public override string ToString() => nameof(ForegroundSample);
}

internal readonly record struct GameTarget(int? ProcessId, bool Probation, long CreatedAt)
{
    public override string ToString() => nameof(GameTarget);
}

/// <summary>
/// Chooses which process to measure (D-034): a foreground window covering its whole monitor, kept only if it then
/// presents frames. The target survives losing focus and is released when it exits or another game replaces it.
/// </summary>
internal sealed class GameTargetSelector
{
    private static readonly TimeSpan Dwell = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaximumGap = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Proof = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ProbationTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

    // Full-screen applications that present frames and are not games.
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "ApplicationFrameHost",
        "dwm", "msedge", "msedgewebview2", "chrome", "firefox", "brave", "opera", "vivaldi", "steamwebhelper", "vlc",
        "mpv", "mpc-hc64", "PotPlayerMini64", "Microsoft.Media.Player", "Video.UI", "mstsc", "POWERPNT",
        "Cerith.WidgetHost", "Cerith.TelemetryService"
    };

    private readonly Dictionary<int, (long CreatedAt, TimeSpan Until)> _rejected = [];
    private int? _target;
    private long _createdAt;
    private ForegroundSample? _candidate;
    private bool _proven;
    private TimeSpan _candidateSince;
    private TimeSpan _probationSince;
    private (ForegroundWindow Window, TimeSpan Since)? _proof;
    private TimeSpan _lastFresh;

    /// <param name="targetAlive">False once the current target exited or could not be identified.</param>
    internal GameTarget Next(ForegroundSample? sample, bool targetAlive, TimeSpan now)
    {
        foreach (var rejection in _rejected)
            if (now >= rejection.Value.Until) _rejected.Remove(rejection.Key);

        if (_target is int target && (!targetAlive || (!_proven && now - _probationSince >= ProbationTimeout) ||
            (sample is { } current && current.ProcessId == target && current.CreatedAt != _createdAt)))
            Release(target, now);

        ForegroundSample? candidate = sample is { Window.IsEligible: true, CreatedAt: > 0 } seen &&
            seen.ProcessId != _target && !NotGames.Contains(seen.ProcessName) &&
            !(_rejected.TryGetValue(seen.ProcessId, out var prior) && prior.CreatedAt == seen.CreatedAt)
            ? seen : null;
        if (candidate != _candidate)
        {
            _candidate = candidate;
            _candidateSince = now;
        }
        if (candidate is { } ready && now - _candidateSince >= Dwell)
        {
            _target = ready.ProcessId;
            _createdAt = ready.CreatedAt;
            _candidate = null;
            _proven = false;
            _probationSince = now;
            _proof = null;
        }

        return new GameTarget(_target, _target is not null && !_proven, _createdAt);
    }

    internal GameTarget Observe(ForegroundSample? before, ForegroundSample? afterFreshFrame, TimeSpan now)
    {
        if (_target is int target && !_proven)
        {
            if (now - _probationSince >= ProbationTimeout) Release(target, now);
            else if (before is not { } held || !held.StillForeground(afterFreshFrame, target, _createdAt))
                _proof = null;
            else
            {
                if (_proof is not { } prior || prior.Window != held.Window || now - _lastFresh > MaximumGap)
                    _proof = (held.Window, now);
                else if (now - prior.Since >= Proof)
                {
                    _proven = true;
                    _proof = null;
                }
                _lastFresh = now;
            }
        }
        return new GameTarget(_target, _target is not null && !_proven, _createdAt);
    }

    private void Release(int target, TimeSpan now)
    {
        if (!_proven) _rejected[target] = (_createdAt, now + Cooldown);
        _target = null;
        _createdAt = 0;
        _proof = null;
        _proven = false;
    }
}

internal static class GameProcess
{
    private const uint QueryLimited = 0x1000;
    private const uint Synchronize = 0x00100000;

    internal static SafeProcessHandle OpenTarget(int processId) => OpenProcess(QueryLimited | Synchronize, false, processId);

    internal static long CreatedAt(int processId)
    {
        using var handle = OpenProcess(QueryLimited, false, processId);
        return CreatedAt(handle);
    }

    internal static long CreatedAt(SafeProcessHandle handle) =>
        !handle.IsInvalid && GetProcessTimes(handle, out var creation, out _, out _, out _) ? creation : 0;

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle handle, out long creation, out long exit,
        out long kernel, out long user);
}

/// <summary>Reads only the foreground window's owner and monitor coverage. No title or path.</summary>
internal sealed class ForegroundProbe
{
    private static readonly IntPtr PerMonitorAwareV2 = -4;
    private ForegroundSample? _cached;

    internal ForegroundSample? TryRead()
    {
        // Without per-monitor awareness Windows would report scaled coordinates on mixed-DPI desktops.
        var previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        if (previous == IntPtr.Zero)
        {
            _cached = null;
            return null;
        }
        try { return ReadStable(ReadWindow, GameProcess.CreatedAt, ReadName); }
        finally { SetThreadDpiAwarenessContext(previous); }
    }

    internal ForegroundSample? ReadStable(Func<ForegroundWindow?> readWindow, Func<int, long> creation, Func<int, string> name)
    {
        var previous = _cached;
        _cached = null;
        try
        {
            if (readWindow() is not { IsEligible: true } window) return null;
            var pid = window.ProcessId;
            var started = creation(pid);
            if (started <= 0) return null;
            var label = previous is { } cached && cached.ProcessId == pid && cached.CreatedAt == started
                ? cached.ProcessName : name(pid);
            if (string.IsNullOrWhiteSpace(label) || creation(pid) != started || readWindow() != window) return null;
            _cached = new ForegroundSample(window, label, started);
            return _cached;
        }
        // The process may exit or refuse access between calls.
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    private static string ReadName(int processId)
    {
        using var process = Process.GetProcessById(processId);
        return process.ProcessName;
    }

    private static ForegroundWindow? ReadWindow()
    {
        var window = GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        var thread = GetWindowThreadProcessId(window, out var processId);
        if (thread == 0 || processId <= 0) return null;
        if (!GetWindowRect(window, out var bounds)) return null;
        var display = MonitorFromWindow(window, 2);
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (display == IntPtr.Zero || !GetMonitorInfoW(display, ref monitor) || !bounds.Equals(monitor.Monitor))
            return null;
        var rect = monitor.Monitor;
        return new(window, thread, processId, new(display, rect.Left, rect.Top, rect.Right, rect.Bottom));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
}
