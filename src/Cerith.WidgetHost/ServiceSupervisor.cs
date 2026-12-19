#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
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

    // An unclaimed child may still be starting. Never pile up processes if it hangs.
    internal static bool NeedsStart(Process? child, bool claimed) => !claimed && child is not { HasExited: false };

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        Stopwatch? sinceStart = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (NeedsStart(_started, SingleInstance.ServiceClaimed))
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
    internal Task StopServiceAsync() => StopServiceAsync(_started, () => SingleInstance.Signal(SingleInstance.ServiceName));

    internal static async Task StopServiceAsync(Process? child, Action stopMatchingService)
    {
        if (child is not { HasExited: false })
        {
            // A widget can adopt the scoped service left behind by a previous widget crash.
            stopMatchingService();
            return;
        }
        try
        {
            // Pipes retain the byte even if the child has not yet started managed code.
            var input = child.StandardInput.BaseStream;
            await input.WriteAsync(new byte[] { MetricIpcProtocol.WidgetStopByte }).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException error) { Debug.WriteLine(error); } // Child exited while closing.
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
                ArgumentList = { MetricIpcProtocol.LaunchArgument, MetricIpcProtocol.ConsentArgument, MetricIpcProtocol.WidgetControlArgument },
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false),
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(servicePath)!
            });
        }
        // A failed start counts as a quick exit: the loop retries with a longer delay.
        catch (Exception error) when (error is Win32Exception or IOException) { Debug.WriteLine(error); }
    }
}
