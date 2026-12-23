#nullable enable
using System;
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

    // Whether a card on screen asks its client again by itself. Each run asks the provider's server. Google publishes no safe
    // interval, and Anthropic can refuse the limits for about an hour after several requests close together.
    // A first failure is often a PC that has just woken up without a network, so only that one is repeated soon.
    internal static bool IsDue(DateTimeOffset now, DateTimeOffset asked, DateTimeOffset? newest, int failures, bool expired)
    {
        var pause = TimeSpan.FromMinutes(failures switch { 0 => expired ? 15 : 30, 1 => 2, _ => 60 });
        // The size of the gap, whatever its sign: a corrected clock must not silence the card.
        return (now - (newest > asked ? newest.Value : asked)).Duration() >= pause;
    }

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
        catch (Exception error) when (error is Win32Exception or IOException)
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
        4 => $"Update {client}: Cerith does not ask this old version for its limits.",
        5 => $"{client} gave no limits. Open it in a terminal and check that you are signed in. Cerith will ask again within an hour.",
        _ => "Cerith's service is not ready. Try again in a moment."
    };
}
