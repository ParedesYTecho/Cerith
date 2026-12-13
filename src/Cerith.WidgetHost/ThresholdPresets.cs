#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cerith.Core;

namespace Cerith.WidgetHost;

internal sealed record ThresholdPreset(int Threshold, int? From = null, int? Until = null)
{
    internal static TimeOnly Slot(int index) => new(index / 2, index % 2 * 30);

    internal bool IsValid => Threshold is >= ThresholdPreview.ClearPoints and <= 100 &&
        ((From is null && Until is null) || (From is >= 0 and < 48 && Until is >= 0 and < 48 && From != Until));

    internal ThresholdPreview Start(MetricId id)
    {
        if (!IsValid) throw new InvalidDataException("Invalid threshold settings.");
        return new(id, Threshold, From is int start && Until is int end
            ? new(Slot(start), Slot(end), TimeZoneInfo.Local) : null);
    }
}

internal sealed class ThresholdPresets
{
    private const int MaxBytes = 65536;
    private sealed record Settings(int Version, Dictionary<string, ThresholdPreset> Presets);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 4
    };

    private readonly string _local;
    private readonly byte[]? _baseline;
    private readonly Dictionary<string, ThresholdPreset> _presets;
    private string Folder => Path.Combine(_local, "Cerith");
    private string FileName => Path.Combine(Folder, "threshold-preview.json");

    private ThresholdPresets(string local, byte[]? baseline, Dictionary<string, ThresholdPreset> presets)
    {
        _local = local;
        _baseline = baseline;
        _presets = presets;
    }

    internal ThresholdPreset? Find(MetricId id) => _presets.GetValueOrDefault(id.Value);

    private static void Validate(Dictionary<string, ThresholdPreset> presets)
    {
        if (presets.Count > 64) throw new InvalidDataException("Too many presets.");
        foreach (var (key, preset) in presets)
        {
            if (string.IsNullOrWhiteSpace(key) || key != key.Trim() || key.Any(char.IsControl) ||
                Encoding.UTF8.GetByteCount(key) > 256 || preset is not { IsValid: true })
                throw new InvalidDataException("Invalid preset.");
        }
    }

    private static bool Exists(string path, bool directory = false)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                attributes.HasFlag(FileAttributes.Directory) != directory)
                throw new InvalidDataException("Unexpected settings path.");
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    // Missing storage is editable. Unknown, corrupt or inaccessible storage is not.
    internal static ThresholdPresets? Load(string localAppData)
    {
        try
        {
            if (!Path.IsPathFullyQualified(localAppData)) return null;
            var empty = new ThresholdPresets(localAppData, null, new(StringComparer.Ordinal));
            if (!Exists(empty.Folder, directory: true) || !Exists(empty.FileName)) return empty;
            using var input = File.OpenRead(empty.FileName);
            if (input.Length is 0 or > MaxBytes) return null;
            var bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            var settings = JsonSerializer.Deserialize<Settings>(bytes, Options);
            if (settings is not { Version: 1, Presets: not null }) return null;
            Validate(settings.Presets);
            return new(localAppData, bytes, settings.Presets);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal ThresholdPresets Save(MetricId id, ThresholdPreset? preset)
    {
        var next = new Dictionary<string, ThresholdPreset>(_presets, StringComparer.Ordinal);
        if (preset is not null) next[id.Value] = preset;
        else if (!next.Remove(id.Value)) return this;
        Validate(next);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Settings(1, next), Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Too many presets.");

        // Same protocol as sources.json, with an independent lock and baseline.
        Directory.CreateDirectory(Folder);
        if (!Exists(Folder, directory: true)) throw new IOException("Missing settings directory.");
        var lockPath = FileName + ".lock";
        _ = Exists(lockPath);
        using var guard = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = Load(_local);
        if (current is null || !_baseline.AsSpan().SequenceEqual(current._baseline))
            throw new IOException("Reopen the preview to reload its settings.");

        var temporary = Path.Combine(Folder, $".threshold-{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (_baseline is null) File.Move(temporary, FileName, overwrite: false);
            else File.Replace(temporary, FileName, null);
            return new(_local, bytes, next);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { System.Diagnostics.Debug.WriteLine("Could not remove temporary threshold settings."); }
            throw;
        }
    }
}
