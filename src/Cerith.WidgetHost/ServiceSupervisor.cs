#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;

namespace Cerith.WidgetHost;

/// <summary>Keeps one TelemetryService running while the app is open.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ServiceSupervisor(string servicePath)
{
    private const string PathOption = "--service-path=";
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StableUptime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromMinutes(5);
    private Process? _started;

    internal string ServicePath => servicePath;

    internal static string ResolvePath(IEnumerable<string> arguments, string appDirectory) =>
        arguments.FirstOrDefault(argument => argument.StartsWith(PathOption, StringComparison.OrdinalIgnoreCase))
            ?[PathOption.Length..] is { Length: > 0 } path
            ? Path.GetFullPath(path)
            : Path.Combine(appDirectory, "Cerith.TelemetryService.exe");

    internal static TimeSpan Delay(int failures) => failures <= 0 ? TimeSpan.Zero
        : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, failures), MaximumDelay.TotalSeconds));

    internal static int NextFailures(int failures, TimeSpan uptime) => uptime >= StableUptime ? 0 : failures + 1;

    // Give a live child time to claim ownership; a stuck launcher must not block recovery forever.
    internal static bool WaitingForClaim(Process? child, TimeSpan? elapsed) =>
        elapsed is { } age && age < StableUptime && child is { HasExited: false };

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        Stopwatch? sinceStart = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (!SingleInstance.ServiceClaimed && !WaitingForClaim(_started, sinceStart?.Elapsed))
            {
                if (sinceStart is not null) failures = NextFailures(failures, sinceStart.Elapsed);
                await Task.Delay(Delay(failures), cancellationToken).ConfigureAwait(false);
                if (!SingleInstance.ServiceClaimed)
                {
                    sinceStart = Stopwatch.StartNew();
                    Start();
                }
            }
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asks the service to stop. Call after <see cref="RunAsync"/> has ended.</summary>
    internal async Task StopServiceAsync()
    {
        // A service started a moment ago may not be listening yet.
        for (var attempt = 0; !SingleInstance.Signal(SingleInstance.ServiceName) && attempt < 50
             && _started is { HasExited: false }; attempt++)
            await Task.Delay(100).ConfigureAwait(false);
    }

    private void Start()
    {
        try
        {
            _started?.Dispose();
            _started = null;
            _started = Process.Start(new ProcessStartInfo(servicePath)
            {
                // Older binaries must reject the launch before opening the shared store.
                ArgumentList = { MetricIpcProtocol.LaunchArgument, MetricIpcProtocol.ConsentArgument },
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(servicePath)!
            });
        }
        // A failed start counts as a quick exit: the loop retries with a longer delay.
        catch (Exception error) when (error is Win32Exception or IOException) { Debug.WriteLine(error); }
    }
}
