#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

internal sealed partial class QuotaImportFile
{
    // One exception for the Store build's application-data root. Never follow the
    // junction: inspect its handle, validate the substitute name, then open the
    // known components separately on the pinned target volume.
    internal sealed class ClaudeDesktopStore
    {
        internal const string Family = "Claude_pzs8sxrjxfjjc";
        private const string Root = "Claude-Data", Container = "ClaudeData", Leaf = "plan-usage-history.json";
        private (uint Volume, ulong Index, long Created)? _anchor, _target, _package;
        private bool _read;

        internal byte[] Read(string local)
        {
            List<SafeFileHandle> pins = [];
            try
            {
                var parent = PinDirectory(local, pins);
                var root = Path.Combine(parent, Root);
                var anchor = Open(root, true, out var link, Pin.InspectStoreRoot);
                pins.Add(anchor);
                Bind(ref _anchor, link);
                var redirected = (link.Attributes & FileAttributes.ReparsePoint) != 0;
                var directory = root;
                var expected = root;
                if (redirected)
                {
                    expected = JunctionTarget(anchor, parent);
                    directory = PinTarget(anchor, expected, pins);
                }
                else if (_target.HasValue) throw new InvalidDataException();

                var package = Path.Combine(directory, Family);
                var folder = Open(package, true, out var info, redirected ? Pin.CheckOwner : Pin.Plain);
                pins.Add(folder);
                Bind(ref _package, info);
                var expectedPackage = Path.Combine(expected, Family);
                if (redirected) CheckProfile(folder, expectedPackage);

                using var file = Open(Path.Combine(package, Leaf), false);
                if (redirected) CheckProfile(file, Path.Combine(expectedPackage, Leaf));
                var bytes = ReadBounded(file, 1024 * 1024);
                _read = true;
                return bytes;
            }
            catch (FileNotFoundException) when (_read)
            {
                // A disappeared Store profile cannot silently fall back to another installation.
                throw new InvalidDataException();
            }
            finally
            {
                for (var index = pins.Count - 1; index >= 0; index--) pins[index].Dispose();
            }
        }

        // Rewrites replace the file, not its owning profile. These keys stay in memory
        // for one grant only and are never attached to a sample or serialized.
        private static void Bind(ref (uint, ulong, long)? previous, FileInformation current)
        {
            var key = (current.Volume, current.FileIndex, current.Created);
            if (previous.HasValue && previous.Value != key) throw new InvalidDataException();
            previous = key;
        }

        private string PinTarget(SafeFileHandle anchor, string target, List<SafeFileHandle> pins)
        {
            CheckOwner(anchor, allowSystemOwners: true);
            var volume = new StringBuilder(50);
            var drive = target[..3];
            if (new DriveInfo(drive).DriveType != DriveType.Fixed ||
                !GetVolumeNameForVolumeMountPointW(drive, volume, (uint)volume.Capacity))
                throw new InvalidDataException();

            var directory = volume.ToString();
            var parts = target[3..].Split('\\');
            for (int i = 0; i < parts.Length; i++)
            {
                directory = Path.Combine(directory, parts[i]);
                var handle = Open(directory, true, out var info,
                    i >= parts.Length - 2 ? Pin.CheckOwner : Pin.Plain);
                pins.Add(handle);
                if (i == parts.Length - 2) CheckOwner(handle, allowSystemOwners: true);
                if (i != parts.Length - 1) continue;
                var filesystem = new StringBuilder(32);
                if (!GetVolumeInformationByHandleW(handle, IntPtr.Zero, 0, out _, out _, out _,
                    filesystem, (uint)filesystem.Capacity) || filesystem.ToString() != "NTFS")
                    throw new InvalidDataException();
                CheckProfile(handle, target);
                Bind(ref _target, info);
            }
            return directory;
        }

        private static string JunctionTarget(SafeFileHandle anchor, string local)
        {
            const uint getReparsePoint = 0x900A8, mountPoint = 0xA0000003;
            byte[] data = new byte[16384];
            if (!DeviceIoControl(anchor, getReparsePoint, IntPtr.Zero, 0, data, (uint)data.Length, out var size, IntPtr.Zero) ||
                size < 16 || size > data.Length || BinaryPrimitives.ReadUInt32LittleEndian(data) != mountPoint ||
                BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) + 8 != size)
                throw new InvalidDataException();
            var offset = 16 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
            if ((offset | length) % 2 != 0 || offset + length > size) throw new InvalidDataException();
            var value = new UnicodeEncoding(false, false, true).GetString(data, offset, length);
            if (!value.StartsWith(@"\??\", StringComparison.Ordinal)) throw new InvalidDataException();
            var target = value[4..];
            if (!IsPermittedTarget(target, local)) throw new InvalidDataException();
            return target;
        }

        // Validate the literal NT substitute before touching any destination. No UNC,
        // device names, other profiles, alternate streams, relative traversal or arbitrary folders.
        internal static bool IsPermittedTarget(string target, string local)
        {
            if (target.Length < 4 || !char.IsAsciiLetter(target[0]) || target[1..3] != @":\") return false;
            return target.Equals(Path.Combine(target[..3], Container, Root), StringComparison.OrdinalIgnoreCase) ||
                target.Equals(Path.Combine(local, Container, Root), StringComparison.OrdinalIgnoreCase);
        }

        private static void CheckProfile(SafeFileHandle handle, string expected)
        {
            var path = @"\\?\" + expected;
            var resolved = new StringBuilder(path.Length + 1);
            if (GetFinalPathNameByHandleW(handle, resolved, (uint)resolved.Capacity, 0) != path.Length ||
                !path.Equals(resolved.ToString(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            CheckOwner(handle, allowSystemOwners: false);
        }

        private static void CheckOwner(SafeFileHandle handle, bool allowSystemOwners)
        {
            const int fileObject = 1;
            const uint ownerInformation = 1;
            if (GetSecurityInfo(handle, fileObject, ownerInformation, out var sid, IntPtr.Zero, IntPtr.Zero,
                IntPtr.Zero, out var descriptor) != 0) throw new InvalidDataException();
            try
            {
                if (sid == IntPtr.Zero) throw new InvalidDataException();
                var owner = new SecurityIdentifier(sid);
                using var user = WindowsIdentity.GetCurrent();
                if (owner == user.User || (allowSystemOwners &&
                    (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                     owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))) return;
                throw new InvalidDataException();
            }
            finally { _ = LocalFree(descriptor); }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int type, uint request, out IntPtr owner,
        IntPtr group, IntPtr dacl, IntPtr sacl, out IntPtr securityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr pointer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputSize,
        [Out] byte[] value, uint size, out uint bytes, IntPtr overlapped);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder volume, uint capacity);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, IntPtr label, uint labelCapacity,
        out uint serial, out uint componentLength, out uint flags, StringBuilder filesystem, uint capacity);
}
