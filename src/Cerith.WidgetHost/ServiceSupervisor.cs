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
    internal static readonly TimeSpan ClaimTimeout = TimeSpan.FromSeconds(30);
    private Process? _started;

    internal string ServicePath => servicePath;

    internal static string ResolvePath(IEnumerable<string> arguments, string appDirectory) =>
        arguments.FirstOrDefault(argument => argument.StartsWith(PathOption, StringComparison.OrdinalIgnoreCase))
            ?[PathOption.Length..] is { Length: > 0 } path
            ? Path.GetFullPath(path)
            : Path.Combine(appDirectory, "Cerith.TelemetryService.exe");

    internal static TimeSpan Delay(int failures) => failures <= 0 ? TimeSpan.Zero
        : TimeSpan.FromSeconds(Math.Min(Math.Pow(2, failures), MaximumDelay.TotalSeconds));

    // The service ends with code 0 only when it was asked to, for example to load new sources. That is no failure.
    internal static int NextFailures(int failures, TimeSpan uptime, bool asked) => asked || uptime >= StableUptime ? 0 : failures + 1;

    // An unclaimed child may still be starting. Never pile up processes while it lives.
    internal static bool NeedsStart(Process? child, bool claimed) => !claimed && child is not { HasExited: false };

    // A child that is alive but never claimed the service would block every restart. Only ever our own child.
    internal static void KillIfStalled(Process? child, bool claimed, TimeSpan uptime)
    {
        if (claimed || uptime < ClaimTimeout || child is not { HasExited: false }) return;
        try { child.Kill(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { Debug.WriteLine(error); }
    }

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        Stopwatch? sinceStart = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (NeedsStart(_started, SingleInstance.ServiceClaimed))
            {
                if (sinceStart is not null) failures = NextFailures(failures, sinceStart.Elapsed, _started is { ExitCode: 0 });
                await Task.Delay(Delay(failures), cancellationToken).ConfigureAwait(false);
                if (!SingleInstance.ServiceClaimed)
                {
                    sinceStart = Stopwatch.StartNew();
                    Start();
                }
            }
            KillIfStalled(_started, SingleInstance.ServiceClaimed, sinceStart?.Elapsed ?? TimeSpan.Zero);
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Asks the service to stop. Call after <see cref="RunAsync"/> has ended.</summary>
    internal Task StopServiceAsync() => StopServiceAsync(_started, () => SingleInstance.Signal(SingleInstance.ServiceName));

    internal static async Task StopServiceAsync(Process? child, Action stopMatchingService)
    {
        if (child is { HasExited: false })
        {
            try
            {
                // Pipes retain the byte even if the child has not yet started managed code.
                var input = child.StandardInput.BaseStream;
                await input.WriteAsync(new byte[] { MetricIpcProtocol.WidgetStopByte }).ConfigureAwait(false);
                await input.FlushAsync().ConfigureAwait(false);
            }
            catch (IOException error) { Debug.WriteLine(error); } // Child exited while closing.
        }
        // A widget can adopt the scoped service left behind by a previous widget crash, even
        // while its own child is still alive. If the child holds the claim this is redundant.
        stopMatchingService();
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
