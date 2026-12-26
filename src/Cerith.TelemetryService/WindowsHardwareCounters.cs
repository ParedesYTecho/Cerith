#nullable enable

using System;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Cerith.Core;
using LibreHardwareMonitor.Hardware;

namespace Cerith.TelemetryService;

internal readonly record struct CpuTimes(ushort Groups, ulong Idle, ulong Kernel, ulong User)
{
    internal static CpuTimes? Read()
    {
        // GetSystemTimes only covers the calling thread's primary group on larger systems.
        var groups = GetActiveProcessorGroupCount();
        if (groups != 1) return new CpuTimes(groups, 0, 0, 0);
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        return new CpuTimes(GetActiveProcessorGroupCount(), idle, kernel, user);
    }

    internal static (double? Usage, string? Error) Observe(ref CpuTimes? baseline, CpuTimes? sample)
    {
        var previous = baseline;
        baseline = null;
        if (sample is not { } current || current.Groups == 0) return (null, "cpu_refresh_failed");
        if (current.Groups != 1) return (null, null);
        if (current.Idle > current.Kernel) return (null, "invalid_cpu_times");
        if (previous is not { } prior)
        {
            baseline = current;
            return (null, null);
        }
        if (current.Kernel < prior.Kernel || current.User < prior.User || current.Idle < prior.Idle)
            return (null, "invalid_cpu_times");

        var idle = current.Idle - prior.Idle;
        var kernel = current.Kernel - prior.Kernel;
        var user = current.User - prior.User;
        // Kernel time already includes idle. Never count it twice or clamp inconsistent deltas.
        if (idle > kernel) return (null, "invalid_cpu_times");
        baseline = current;
        var total = (double)kernel + user;
        return total > 0 ? (((kernel - idle) + (double)user) / total * 100d, null) : (null, null);
    }

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}

internal sealed class NetworkCounters(IHardware hardware, int index)
{
    private readonly record struct Sample(int Index, long Received, long Sent, long Speed, long At);
    private Sample? _baseline;
    // Keep an adapter on offer through quiet intervals once a measured rate was positive.
    internal volatile bool HasTraffic;
    internal IHardware Hardware { get; } = hardware;
    // A PC has many adapters, most of them virtual. Their names in Windows tell them apart; the index does not.
    internal MetricDescriptor Download { get; } = new(new MetricId($"network.{index}.download.bytes_per_second"),
        $"{hardware.Name} download", "rate", MetricValueKind.Double, unit: "B/s");
    internal MetricDescriptor Upload { get; } = new(new MetricId($"network.{index}.upload.bytes_per_second"),
        $"{hardware.Name} upload", "rate", MetricValueKind.Double, unit: "B/s");
    internal MetricDescriptor Usage { get; } = new(new MetricId($"network.{index}.usage"),
        $"{hardware.Name} usage", "percentage", MetricValueKind.Double, unit: "%");

    internal (double? Download, double? Upload, double? Usage) Observe(NetworkInterface? adapter, TimeProvider clock)
    {
        var previous = _baseline;
        _baseline = null;
        if (adapter is null || adapter.OperationalStatus != OperationalStatus.Up ||
            !adapter.Supports(NetworkInterfaceComponent.IPv4)) return default;
        // On Windows GetIPStatistics uses the IPv4 index and returns an empty row for index zero.
        var interfaceIndex = adapter.GetIPProperties().GetIPv4Properties().Index;
        if (interfaceIndex <= 0) return default;
        var stats = adapter.GetIPStatistics();
        var current = new Sample(interfaceIndex, stats.BytesReceived, stats.BytesSent, adapter.Speed, clock.GetTimestamp());
        if (current.Received < 0 || current.Sent < 0) throw new NetworkInformationException();
        if (previous is not { } prior || prior.Index != current.Index)
        {
            _baseline = current;
            return default;
        }
        if (current.At <= prior.At) return default;
        var seconds = clock.GetElapsedTime(prior.At, current.At).TotalSeconds;
        if (seconds <= 0) return default;
        _baseline = current;

        double? down = current.Received >= prior.Received ? (current.Received - prior.Received) / seconds : null;
        double? up = current.Sent >= prior.Sent ? (current.Sent - prior.Sent) / seconds : null;
        if (down > 0 || up > 0) HasTraffic = true;
        var usage = current.Speed > 0 && current.Speed == prior.Speed ? 800d * (down + up) / current.Speed : null;
        return (down, up, usage is >= 0 and <= 100 ? usage : null);
    }
}
