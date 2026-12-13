#nullable enable

using System;
using System.IO;
using System.Runtime.InteropServices;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class QuotaImportDirectoryTests
{
    [TestMethod]
    [DataRow(0x40000000)] // GENERIC_WRITE
    [DataRow(0x00010000)] // DELETE, including rename
    public void DirectoryPinsDenyCompetingAccessAndReleaseAfterPublication(int access)
    {
        var root = Directory.CreateTempSubdirectory("cerith-pin-");
        try
        {
            var parent = root.CreateSubdirectory("Cerith");
            var imports = parent.CreateSubdirectory("imports");
            var folders = new[] { root, parent, imports };
            var target = Path.Combine(imports.FullName, "kimi-snapshot.json");
            File.WriteAllText(target, "before");

            void Check(bool pinned)
            {
                foreach (var folder in folders)
                {
                    using var handle = OpenDirectory(folder.FullName, access);
                    var error = Marshal.GetLastWin32Error();
                    Assert.AreEqual(pinned, handle.IsInvalid);
                    if (pinned) Assert.AreEqual(32, error); // ERROR_SHARING_VIOLATION, not an ACL denial
                }
            }

            Check(false);
            using (var file = new QuotaImportFile(root.FullName, "kimi-snapshot"))
            {
                Check(true);
                file.Publish("after"u8.ToArray(), _ => Check(true));
                CollectionAssert.AreEqual("after"u8.ToArray(), file.Read());
            }
            Check(false);
            Assert.AreEqual("after", File.ReadAllText(target));
            Assert.AreEqual(1, imports.GetFiles().Length);
            using var competing = OpenDirectory(imports.FullName, access);
            Assert.IsFalse(competing.IsInvalid);
            Assert.ThrowsExactly<IOException>(() =>
            {
                using var blocked = new QuotaImportFile(root.FullName, "kimi-snapshot");
            });
        }
        finally { root.Delete(recursive: true); }
    }

    private static SafeFileHandle OpenDirectory(string path, int access) =>
        CreateFileW(path, (uint)access, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            3, 0x02200000, IntPtr.Zero); // OPEN_EXISTING, BACKUP_SEMANTICS | OPEN_REPARSE_POINT

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);
}
