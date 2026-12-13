#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Cerith.Core;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

// A fixed file per grant, not a producer-supplied path. Pin every directory component
// against conflicting writer and delete handles from validation through publication.
internal sealed partial class QuotaImportFile : IDisposable
{
    internal const int MaximumSize = 256 * 1024;
    private readonly List<SafeFileHandle> _directories = [];
    private readonly string _file;

    internal QuotaImportFile(string local, string grant, bool createImports = false)
    {
        if (!ManualQuota.IsGrant(grant)) throw new InvalidDataException();

        try
        {
            var root = PinDirectory(local, _directories);
            var parent = Path.Combine(root, "Cerith");
            _directories.Add(Open(parent, directory: true));
            var imports = Path.Combine(parent, "imports");
            try { _directories.Add(Open(imports, directory: true)); }
            catch (FileNotFoundException) when (createImports)
            {
                Directory.CreateDirectory(imports);
                _directories.Add(Open(imports, directory: true));
            }
            _file = Path.Combine(imports, grant + ".json");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string PinDirectory(string path, List<SafeFileHandle> pins)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || path.StartsWith('/') ||
            new DriveInfo(path).DriveType != DriveType.Fixed) throw new InvalidDataException();
        var root = Path.GetFullPath(path);
        var current = Path.GetPathRoot(root)!;
        foreach (var folder in root[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, folder);
            pins.Add(Open(current, directory: true));
        }
        return root;
    }

    // The automatic reader has no publisher, arbitrary leaf name or directory creation path.
    internal static byte[] ReadClaudeDesktop(string directory)
    {
        List<SafeFileHandle> pins = [];
        try
        {
            var root = PinDirectory(directory, pins);
            return ReadBounded(Path.Combine(root, "plan-usage-history.json"), 1024 * 1024, out _);
        }
        finally
        {
            for (var index = pins.Count - 1; index >= 0; index--) pins[index].Dispose();
        }
    }

    internal byte[] Read() => Read(out _);

    private byte[] Read(out FileInformation info) => ReadBounded(_file, MaximumSize, out info);

    private static byte[] ReadBounded(string path, int maximum, out FileInformation info)
    {
        using var handle = Open(path, directory: false, out info);
        return ReadBounded(handle, maximum);
    }

    private static byte[] ReadBounded(SafeFileHandle handle, int maximum)
    {
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length <= 0 || stream.Length > maximum) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        try
        {
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch
        {
            Array.Clear(bytes);
            throw;
        }
    }

    // CreateNew + delete-on-close excludes all other Cerith writers to this grant, including
    // in other processes. Refuse an existing sidecar rather than following or deleting it.
    internal void Publish(byte[] bytes, Action<byte[]> validateExisting)
    {
        using var guard = CreateExclusive(_file + ".lock", deleteOnClose: true);
        byte[]? previous;
        FileInformation original = default;
        try { previous = Read(out original); }
        catch (FileNotFoundException) { previous = null; }
        if (previous is not null) validateExisting(previous);

        using var temporary = CreateExclusive(_file + "." + Guid.NewGuid().ToString("N") + ".tmp", deleteOnClose: false);
        try
        {
            RandomAccess.Write(temporary, bytes, 0);
            RandomAccess.FlushToDisk(temporary);
            // A simple name and null RootDirectory keep the rename inside the temporary file's
            // pinned directory. An absolute rename would reopen that directory for writing.
            var leaf = Path.GetFileName(_file);
            var lengthOffset = IntPtr.Size * 2;
            var nameOffset = lengthOffset + sizeof(int);
            var structureSize = nameOffset + sizeof(int); // FILE_RENAME_INFORMATION incl. WCHAR[1] and padding
            var rename = new byte[structureSize + Encoding.Unicode.GetByteCount(leaf)];
            var length = Encoding.Unicode.GetBytes(leaf, rename.AsSpan(nameOffset));
            BinaryPrimitives.WriteInt32LittleEndian(rename.AsSpan(lengthOffset), length);
            if (previous is not null)
            {
                // Refuse intervening edits even outside the cooperative writer protocol.
                // Windows rename does not offer a conditional swap against a hostile external writer.
                var latest = Read(out var current);
                if (original.FileIndex != current.FileIndex || !latest.AsSpan().SequenceEqual(previous))
                    throw new InvalidDataException();
                rename[0] = 1;
            }
            const int fileRenameInformation = 10;
            if (NtSetInformationFile(temporary, out _, rename, (uint)rename.Length, fileRenameInformation) != 0)
                throw new IOException("Import could not be published.");
        }
        catch (Exception error)
        {
            // Operate on the exclusively held object, never delete by a now-reusable name.
            const int fileDispositionInfo = 4;
            _ = SetFileInformationByHandle(temporary, fileDispositionInfo, [1, 0, 0, 0], sizeof(int));
            if (error is DllNotFoundException or EntryPointNotFoundException)
                throw new NotSupportedException("Import publication unavailable.");
            throw;
        }
    }

    private static SafeFileHandle CreateExclusive(string path, bool deleteOnClose)
    {
        const uint createNew = 1, openReparsePoint = 0x00200000, deleteAtClose = 0x04000000;
        const uint genericWrite = 0x40000000, deleteAccess = 0x10000;
        var handle = CreateFileW(path, genericWrite | deleteAccess, FileShare.None, IntPtr.Zero,
            createNew, openReparsePoint | (deleteOnClose ? deleteAtClose : 0), IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw new IOException("Import writer unavailable.");
    }

    public void Dispose()
    {
        for (var index = _directories.Count - 1; index >= 0; index--) _directories[index].Dispose();
    }

    private static SafeFileHandle Open(string path, bool directory) => Open(path, directory, out _);

    private enum Pin { Plain, InspectStoreRoot, CheckOwner }

    private static SafeFileHandle Open(string path, bool directory, out FileInformation info, Pin pin = Pin.Plain)
    {
        const uint openExisting = 3, openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        const uint genericRead = 0x80000000, readAttributes = 0x80, traverse = 0x20, readControl = 0x20000;
        // Attribute-only opens do not participate in share checks. Deny directory writers and deleters.
        var access = directory ? traverse | readAttributes : genericRead;
        if (pin != Pin.Plain) access |= readControl;
        var handle = CreateFileW(path, access, FileShare.Read,
            IntPtr.Zero, openExisting, openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error is 2 or 3) throw new FileNotFoundException();
            throw new IOException("Import path unavailable.");
        }
        if (!GetFileInformationByHandle(handle, out info) ||
            ((info.Attributes & FileAttributes.ReparsePoint) != 0 && pin != Pin.InspectStoreRoot) ||
            (info.Attributes & FileAttributes.Directory) != (directory ? FileAttributes.Directory : 0) ||
            (!directory && info.Links != 1))
        {
            handle.Dispose();
            throw new InvalidDataException();
        }
        return handle;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct FileInformation
    {
        [FieldOffset(0)] internal FileAttributes Attributes;
        [FieldOffset(4)] internal long Created;
        [FieldOffset(28)] internal uint Volume;
        [FieldOffset(40)] internal uint Links;
        [FieldOffset(44)] internal ulong FileIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { internal IntPtr Status; internal UIntPtr Information; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock status,
        byte[] information, uint size, int infoClass);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] information, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
