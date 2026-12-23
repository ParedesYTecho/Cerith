#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService.Providers.AI.AntigravityStatusLine;
using Cerith.TelemetryService.Providers.AI.GitHubCopilot;

namespace Cerith.TelemetryService;

/// <summary>
/// One read of the user's own signed-in client. Each run asks the provider's server, so the widget decides how often
/// (D-045). The client keeps its own sign-in; Cerith sees only its printed report.
/// </summary>
internal sealed record ClientRefresh(StatusLineRelay Route, string[] Executables, Version Minimum, string[] Arguments,
    Func<JsonElement, JsonElement?> Report)
{
    internal const int NotReady = 2, NotFound = 3, TooOld = 4, NoLimits = 5;
    private const int OutputLimit = 1024 * 1024;
    // A cold Claude Code start took over 20 seconds on a working PC.

    // Starting an earlier version can resume a conversation that another agy has open (google-antigravity/antigravity-cli#1884).
    internal static readonly ClientRefresh Antigravity = new(StatusLineRelay.Antigravity, ["agy.exe"], new(1, 6, 0),
        ["usage", "--json"], AntigravityReport);

    // The structured report arrived with SDK 0.3.273. Safe mode keeps hooks, plugins and MCP servers out.
    internal static readonly ClientRefresh Claude = new(StatusLineRelay.Claude, ["claude.exe", "claude.cmd"], new(2, 1, 273),
        ["-p", "/usage", "--output-format", "stream-json", "--verbose", "--no-session-persistence", "--safe-mode", "--strict-mcp-config"],
        ClaudeReport);

    internal static async Task<int> CommandAsync(string[] args, string local, string? path)
    {
        var client = args switch
        {
            ["--refresh", "claude-callback"] => Claude,
            ["--refresh", "antigravity-callback"] => Antigravity,
            _ => null
        };
        if (client is null) return NotReady;
        try
        {
            var policy = SourcePermissions.Load(local);
            if (!policy.Enabled.Contains(client.Route.Grant) || !SingleInstance.HasLoadedPolicy(policy)) return NotReady;
            return await FirstAsync(Find(client.Executables, path), executable => client.RunAsync(
                arguments => CopilotQuotaAcquirer.RunProcessAsync(StartInfo(executable, arguments),
                    OutputLimit, TimeSpan.FromSeconds(60), CancellationToken.None), client.Route.ForwardCheckedAsync));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return NotReady; }
    }

    // An old or broken copy can come before a current one on PATH; use the first that can answer.
    internal static async Task<int> FirstAsync(IEnumerable<string> executables, Func<string, Task<int>> run)
    {
        var result = NotFound;
        foreach (var executable in executables)
        {
            var next = await run(executable);
            if (next is not (NotFound or TooOld)) return next;
            if (next == TooOld) result = next;
        }
        return result;
    }

    // A failed read forwards nothing, so it can never withdraw a reading that is still valid.
    internal async Task<int> RunAsync(Func<string[], Task<byte[]>> run, Func<byte[], Task<int>> forward)
    {
        string about;
        try { about = Encoding.UTF8.GetString(await run(["--version"])); }
        catch (CopilotQuotaAcquisitionException) { return NotFound; }
        var printed = Regex.Match(about, @"^\s*(\d+\.\d+\.\d+)(?![\d.])");
        if (!printed.Success || !Version.TryParse(printed.Groups[1].Value, out var version) || version < Minimum) return TooOld;
        byte[] frame;
        try
        {
            if (Read(await run(Arguments)) is not { } payload) return NoLimits;
            frame = payload;
        }
        catch (CopilotQuotaAcquisitionException) { return NoLimits; }
        return await forward(frame);
    }

    internal byte[]? Read(byte[] output)
    {
        try
        {
            // Claude prints one JSON object per line, Antigravity a single indented one.
            var reader = new Utf8JsonReader(output, new JsonReaderOptions { AllowMultipleValues = true, MaxDepth = 32 });
            while (reader.Read())
            {
                using var item = JsonDocument.ParseValue(ref reader);
                if (Report(item.RootElement) is not { } report) continue;
                var frame = Route.Filter(report, DateTimeOffset.UtcNow);
                using var filtered = JsonDocument.Parse(frame);
                var limits = filtered.RootElement;
                if (ReferenceEquals(Route, StatusLineRelay.Claude)) limits = limits.GetProperty("rate_limits");
                return limits.EnumerateObject().Any() ? frame : null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException) { }
        return null;
    }

    private static JsonElement? AntigravityReport(JsonElement output)
    {
        if (output.GetProperty("status").GetString() != "SUCCESS") return null;
        return Build(writer =>
        {
            // The version was checked before this command ran; the report itself does not repeat it.
            writer.WriteString("product", "antigravity");
            writer.WriteString("version", Antigravity.Minimum.ToString());
            writer.WriteString("agent_state", "idle");
            writer.WriteStartObject("quota");
            foreach (var group in output.GetProperty("command").GetProperty("data").GetProperty("groups").EnumerateArray())
            {
                if (!group.TryGetProperty("buckets", out var buckets)) continue;
                foreach (var bucket in buckets.EnumerateArray())
                {
                    writer.WriteStartObject(bucket.GetProperty("id").GetString()!);
                    foreach (var name in new[] { "remaining_fraction", "remaining_amount", "reset_time", "disabled" })
                        if (bucket.TryGetProperty(name, out var value))
                        {
                            writer.WritePropertyName(name);
                            value.WriteTo(writer);
                        }
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndObject();
        });
    }

    private static JsonElement? ClaudeReport(JsonElement line)
    {
        if (!line.TryGetProperty("usage_report", out var report) || report.ValueKind != JsonValueKind.Object ||
            !report.TryGetProperty("rate_limits", out var rates) || rates.ValueKind != JsonValueKind.Object ||
            !rates.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array) return null;
        return Build(writer =>
        {
            writer.WriteStartObject("rate_limits");
            foreach (var limit in limits.EnumerateArray())
            {
                var name = limit.GetProperty("kind").GetString() switch { "session" => "five_hour", "weekly_all" => "seven_day", _ => null };
                if (name is null || !limit.TryGetProperty("percent", out var percent) ||
                    !limit.TryGetProperty("resets_at", out var reset) || reset.ValueKind != JsonValueKind.String) continue;
                writer.WriteStartObject(name);
                writer.WritePropertyName("used_percentage");
                percent.WriteTo(writer);
                // Whole seconds, rounded down: never later than the reported reset.
                writer.WriteNumber("resets_at", reset.GetDateTimeOffset().ToUnixTimeSeconds());
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        });
    }

    private static JsonElement Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }
        return JsonElement.Parse(buffer.WrittenSpan);
    }

    // PATH only, and only absolute folders: never a program that happens to sit in the working directory.
    internal static IEnumerable<string> Find(string[] names, string? path) =>
        (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
        .SelectMany(folder => names.Select(name => Path.Combine(folder, name))).Where(File.Exists);

    private static ProcessStartInfo StartInfo(string executable, string[] arguments) => new(executable, arguments)
    {
        // Outside any project, so no project settings apply.
        WorkingDirectory = Path.GetTempPath(),
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
}
