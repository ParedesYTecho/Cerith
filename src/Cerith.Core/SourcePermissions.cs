#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cerith.Core;

public enum SourcePolicyState { Missing, Valid, Invalid }

/// <summary>One complete opt-in list, shared by the widget and collector. Nothing is implicit.</summary>
public sealed class SourcePermissions
{
    private sealed record Settings(int Version, string[] Enabled);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    public static ImmutableArray<string> Supported { get; } =
    [
        "hardware", "gaming", "opencode-activity", "history",
        "codex", "cursor", "antigravity", "ark-coding-plan", "ark-agent-plan",
        "zcode", "github-copilot", "opencode-go", "kiro", "command-code", "qoder-cn", "mistral-billing", OpenRouterDaily.Grant,
        ClaudeDesktopUsage.Grant, "claude-callback", "antigravity-callback", "antigravity-cli", "claude-statusline", "muse-import", "kimi-snapshot",
        "antigravity-statusline", "claude-usage-report", "deepseek-balance-import"
    ];

    private readonly string _path;
    private readonly byte[]? _baseline;
    public SourcePolicyState State { get; }
    public ImmutableHashSet<string> Enabled { get; }

    private SourcePermissions(string path, SourcePolicyState state, byte[]? baseline = null, string[]? ids = null)
    {
        _path = path;
        State = state;
        _baseline = baseline;
        Enabled = (ids ?? []).ToImmutableHashSet(StringComparer.Ordinal);
    }

    public static SourcePermissions Load(string localAppData)
    {
        try
        {
            if (!Path.IsPathFullyQualified(localAppData)) throw new InvalidDataException();
            var folder = Path.Combine(localAppData, "Cerith");
            var path = Path.Combine(folder, "sources.json");
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException();
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return new(path, SourcePolicyState.Missing);
            }

            using var input = File.OpenRead(path);
            if (input.Length > 4096) throw new InvalidDataException();
            var bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            var settings = JsonSerializer.Deserialize<Settings>(new MemoryStream(bytes), Options);
            if (settings is not { Version: 1, Enabled: not null }) throw new InvalidDataException();
            Validate(settings.Enabled);
            return new(path, SourcePolicyState.Valid, bytes, settings.Enabled);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return new("", SourcePolicyState.Invalid);
        }
    }

    private static void Validate(string[] ids)
    {
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
            if (!Supported.Contains(id) || !unique.Add(id)) throw new InvalidDataException("Unknown or duplicate source.");
    }

    public SourcePermissions Save(IEnumerable<string> selected)
    {
        if (State == SourcePolicyState.Invalid) throw new InvalidOperationException("Source settings are not writable.");
        var ids = selected.ToArray();
        Validate(ids);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Settings(1, ids), Options);
        var folder = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(folder);
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected source folder.");

        // Serialize Cerith writers across Windows sessions. Only replace the same valid
        // document seen at edit time; an absent file must still be absent at publication.
        using var guard = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = Load(Path.GetDirectoryName(folder)!);
        if (State != current.State || !_baseline.AsSpan().SequenceEqual(current._baseline))
            throw new IOException("Source settings changed. Reopen the selector.");

        var temporary = Path.Combine(folder, $".sources-{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        bool published = false;
        try
        {
            using (file)
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (State == SourcePolicyState.Missing) File.Move(temporary, _path, overwrite: false);
            else File.Replace(temporary, _path, null);
            published = true;
            return new(_path, SourcePolicyState.Valid, bytes, ids);
        }
        finally
        {
            if (!published)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { System.Diagnostics.Debug.WriteLine("Could not remove temporary source settings."); }
            }
        }
    }
}
