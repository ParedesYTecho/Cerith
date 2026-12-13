#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Cerith.Core;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

// A fixed file per grant, not a path supplied by a producer. Keep directory handles
// open without delete sharing so none can be swapped for a junction during access.
internal sealed class QuotaImportFile : IDisposable
{
    internal const int MaximumSize = 256 * 1024;
    private readonly List<SafeFileHandle> _directories = [];
    private readonly string _file;

    internal QuotaImportFile(string local, string grant, bool createImports = false)
    {
        if (!ManualQuota.IsGrant(grant) || !Path.IsPathFullyQualified(local) || local.StartsWith('\\') ||
            local.StartsWith('/') || new DriveInfo(local).DriveType != DriveType.Fixed)
            throw new InvalidDataException();

        try
        {
            var root = Path.GetFullPath(local);
            var current = Path.GetPathRoot(root)!;
            foreach (var folder in root[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, folder);
                _directories.Add(Open(current, directory: true));
            }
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

    internal byte[] Read()
    {
        using var handle = Open(_file, directory: false);
        using var stream = new FileStream(handle, FileAccess.Read);
        if (stream.Length is <= 0 or > MaximumSize) throw new InvalidDataException();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // Only the explicit manual command calls this. Never replace an unrelated file.
    internal void Publish(byte[] bytes, Action<byte[]> validateExisting)
    {
        var replace = true;
        try { validateExisting(Read()); }
        catch (FileNotFoundException) { replace = false; }

        var temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _file, overwrite: replace);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    public void Dispose()
    {
        for (var index = _directories.Count - 1; index >= 0; index--) _directories[index].Dispose();
    }

    private static SafeFileHandle Open(string path, bool directory)
    {
        const uint openExisting = 3, openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        const uint genericRead = 0x80000000, readAttributes = 0x80;
        var handle = CreateFileW(path, directory ? readAttributes : genericRead, FileShare.Read,
            IntPtr.Zero, openExisting, openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error is 2 or 3) throw new FileNotFoundException();
            throw new IOException("Import path unavailable.");
        }
        if (!GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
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
        [FieldOffset(40)] internal uint Links;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
