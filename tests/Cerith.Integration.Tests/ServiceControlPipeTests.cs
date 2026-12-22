#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ServiceControlPipeTests
{
    [TestMethod]
    public async Task QuitQueuesAStopOnTheOwnedPipeAndStillSignalsAnAdoptedService()
    {
        string name = "Cerith.Test.Control." + Guid.NewGuid().ToString("N");
        using var start = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        using var owned = StartReader(name);
        using var other = StartReader(name);
        try
        {
            int signals = 0;
            await ServiceSupervisor.StopServiceAsync(owned, () => signals++).WaitAsync(TimeSpan.FromSeconds(10));
            // Another process may hold the claim; only the by-name signal reaches it.
            Assert.AreEqual(1, signals);
        }
        finally
        {
            // Neither process can read its anonymous pipe until the stop was requested.
            // Close both so the untouched peer observes EOF, not an instruction to stop.
            start.Set();
            owned.StandardInput.Close();
            other.StandardInput.Close();
            await Task.WhenAll(owned.WaitForExitAsync(), other.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
        }

        Assert.AreEqual(10 + MetricIpcProtocol.WidgetStopByte, owned.ExitCode);
        Assert.AreEqual(9, other.ExitCode); // 10 + EOF (-1).
    }

    private static Process StartReader(string gate)
    {
        string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return Process.Start(new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            ArgumentList =
            {
                "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                $"$g=[Threading.EventWaitHandle]::OpenExisting('{gate}'); " +
                "if (-not $g.WaitOne(15000)) { exit 77 }; exit (10 + [Console]::OpenStandardInput().ReadByte())"
            }
        }) ?? throw new InvalidOperationException("Could not start the isolated test reader.");
    }
}
