#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Cerith.WidgetHost;

/// <summary>Asks the service program to read a signed-in client once. The reading arrives through the usual metrics.</summary>
internal static class ClientReading
{
    internal static string? Name(string grant) => grant switch
    {
        "claude-callback" => "Claude Code",
        "antigravity-callback" => "Antigravity CLI",
        _ => null
    };

    internal static async Task<string?> RequestAsync(string servicePath, string grant, string client)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(servicePath, new[] { "--refresh", grant })
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(servicePath)!
            });
            if (process is null) return Explain(2, client);
            // The command limits each client run to 60 seconds.
            await process.WaitForExitAsync();
            return Explain(process.ExitCode, client);
        }
        catch (System.Exception error) when (error is Win32Exception or IOException)
        {
            Debug.WriteLine(error);
            return Explain(2, client);
        }
    }

    // Exit codes of ClientRefresh in the service.
    internal static string? Explain(int exitCode, string client) => exitCode switch
    {
        0 => null,
        3 => $"{client} was not found. Install it, or add its folder to PATH and restart Cerith.",
        4 => $"Update {client}: this version cannot report its limits.",
        5 => $"{client} gave no limits. Open it in a terminal, check that you are signed in, and try again later.",
        _ => "Cerith's service is not ready. Try again in a moment."
    };
}
