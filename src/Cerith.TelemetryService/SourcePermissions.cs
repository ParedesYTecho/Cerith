#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Cerith.Core.History;

namespace Cerith.TelemetryService;

internal sealed record ServiceSources(
    Func<HistoryStore> History,
    Func<HardwareTelemetryProvider> Hardware,
    Func<PresentMonTelemetryProvider> Gaming,
    Func<Task> Server,
    IReadOnlyDictionary<string, Func<Task>> Ai);

internal static class SourcePermissions
{
    private sealed record Settings(int Version, string[] Enabled);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    internal static IReadOnlySet<string> Load(string localAppData, IReadOnlyDictionary<string, Func<Task>> ai)
    {
        try
        {
            if (!Path.IsPathFullyQualified(localAppData)) throw new InvalidDataException();
            var path = Path.Combine(localAppData, "Cerith", "sources.json");
            // Only confirmed absence permits the first-run default. Once a file is
            // present, even a failed open during replacement must not restore hardware.
            try { _ = File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                Console.WriteLine("No Cerith sources.json; hardware only.");
                return new HashSet<string>(StringComparer.Ordinal) { "hardware" };
            }

            using var input = File.OpenRead(path);
            if (input.Length > 4096) throw new InvalidDataException();
            var settings = JsonSerializer.Deserialize<Settings>(input, Options);
            if (settings is not { Version: 1, Enabled: not null }) throw new InvalidDataException();

            var enabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in settings.Enabled)
            {
                if (id is null || (id is not ("hardware" or "gaming" or "history") && !ai.ContainsKey(id)) ||
                    !enabled.Add(id)) throw new InvalidDataException();
            }
            return enabled;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Console.Error.WriteLine("Invalid or unreadable Cerith sources.json; all sources disabled.");
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
