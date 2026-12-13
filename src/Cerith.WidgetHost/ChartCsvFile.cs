#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Cerith.WidgetHost;

internal static class ChartCsvFile
{
    private const uint FixedDrive = 3, OpenReparsePoint = 0x00200000;

    internal static ChartCsvResult Save(HistoryChart chart, DateTimeOffset from, DateTimeOffset to,
        string path, Func<string, bool> confirm, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        if (!IsLocalCsvName(path) || chart.ProjectChartCsv(from, to) is not { } csv) return ChartCsvResult.Unavailable;
        var root = path[..3];
        var volume = new StringBuilder(50);
        if (GetDriveTypeW(root) != FixedDrive ||
            !GetVolumeNameForVolumeMountPointW(root, volume, (uint)volume.Capacity)) return ChartCsvResult.NotFixedNtfs;

        // Use the volume GUID, not a mutable drive mapping, for all subsequent opens.
        // Pin every component without write/delete sharing through final publication.
        var parents = new List<SafeFileHandle>();
        try
        {
            // FILE_READ_ATTRIBUTES alone does not participate in write sharing checks.
            const uint readAttributes = 0x80, traverse = 0x20, openExisting = 3, backupSemantics = 0x02000000;
            var directory = volume.ToString();
            var components = path[3..].Split('\\');
            foreach (var name in components.AsSpan(0, components.Length - 1))
            {
                directory += name;
                var handle = CreateFileW(directory, readAttributes | traverse, FileShare.Read, IntPtr.Zero,
                    openExisting, OpenReparsePoint | backupSemantics, IntPtr.Zero);
                parents.Add(handle);
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return ChartCsvResult.Unavailable;
                directory += "\\";
            }

            var filesystem = new StringBuilder(32);
            if (!GetVolumeInformationByHandleW(parents[^1], IntPtr.Zero, 0, out _, out _, out _,
                filesystem, (uint)filesystem.Capacity) || filesystem.ToString() != "NTFS") return ChartCsvResult.NotFixedNtfs;
            var expected = @"\\?\" + path[..path.LastIndexOf('\\')];
            bool MatchesSelection()
            {
                var resolved = new StringBuilder(264);
                return GetFinalPathNameByHandleW(parents[^1], resolved, (uint)resolved.Capacity, 0) == expected.Length &&
                    expected.Equals(resolved.ToString(), StringComparison.OrdinalIgnoreCase);
            }
            stop.ThrowIfCancellationRequested();
            if (!MatchesSelection()) return ChartCsvResult.Unavailable;
            if (!confirm(path)) return ChartCsvResult.Cancelled;
            if (!MatchesSelection()) return ChartCsvResult.Unavailable;
            stop.ThrowIfCancellationRequested();
            return Publish(directory, components[^1], csv, stop);
        }
        finally
        {
            foreach (var parent in parents) parent.Dispose();
        }
    }

    internal static bool IsLocalCsvName(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length is < 10 or > 259 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path.LastIndexOf('\\') < 3 ||
            !path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var name in path[3..].Split('\\'))
        {
            if (name.Length is 0 or > 255 || name[0] == ' ' || name[^1] is ' ' or '.') return false;
            foreach (var c in name)
                if (!char.IsLetterOrDigit(c) && c is not (' ' or '.' or '-' or '_' or '(' or ')')) return false;
            var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
                (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsAsciiDigit(stem[3]))) return false;
        }
        return path.Length - path.LastIndexOf('\\') - 1 > 4;
    }

    private static ChartCsvResult Publish(string directory, string leaf, string csv, CancellationToken stop)
    {
        const uint createNew = 1, write = 0x40000000, deleteAccess = 0x10000;
        using var file = CreateFileW(directory + Guid.NewGuid().ToString("N") + ".tmp", write | deleteAccess,
            FileShare.None, IntPtr.Zero, createNew, OpenReparsePoint, IntPtr.Zero);
        if (file.IsInvalid) return ChartCsvResult.Failed;
        var published = false;
        try
        {
            if (!GetFileInformationByHandle(file, out var info) || info.Links != 1 ||
                (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return ChartCsvResult.Failed;
            RandomAccess.Write(file, Encoding.UTF8.GetBytes(csv), 0);
            RandomAccess.FlushToDisk(file);

            // FILE_RENAME_INFORMATION: simple leaf, null RootDirectory, no replacement.
            // This renames in place without resolving a path or reopening the pinned
            // parent for write access, which would conflict with its sharing mode.
            var lengthOffset = IntPtr.Size * 2;
            var nameOffset = lengthOffset + sizeof(int);
            // sizeof(FILE_RENAME_INFORMATION) includes WCHAR[1] and alignment padding.
            var structureSize = nameOffset + sizeof(int);
            var rename = new byte[structureSize + Encoding.Unicode.GetByteCount(leaf)];
            var length = Encoding.Unicode.GetBytes(leaf, rename.AsSpan(nameOffset));
            BinaryPrimitives.WriteInt32LittleEndian(rename.AsSpan(lengthOffset), length);
            stop.ThrowIfCancellationRequested();
            const int fileRenameInformation = 10;
            var status = NtSetInformationFile(file, out _, rename, (uint)rename.Length, fileRenameInformation);
            published = status == 0;
            const int nameCollision = unchecked((int)0xC0000035);
            if (status == nameCollision) return ChartCsvResult.Exists;
            return published ? ChartCsvResult.Saved : ChartCsvResult.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            return ChartCsvResult.Failed;
        }
        finally
        {
            // Only our exclusively held object. Never retry by a reusable name.
            const int fileDispositionInfo = 4;
            if (!published) _ = SetFileInformationByHandle(file, fileDispositionInfo, [1], 1);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInformation
    {
        [FieldOffset(0)] internal FileAttributes Attributes;
        [FieldOffset(40)] internal uint Links;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder volume, uint capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, IntPtr label, uint labelCapacity,
        out uint serial, out uint componentLength, out uint flags, StringBuilder filesystem, uint capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] information, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { internal IntPtr Status; internal UIntPtr Information; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock status,
        byte[] information, uint size, int infoClass);
}
