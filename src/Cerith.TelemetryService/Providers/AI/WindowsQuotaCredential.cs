#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using Cerith.Core;

namespace Cerith.TelemetryService.Providers.AI;

internal static class WindowsQuotaCredential
{
    private const uint Generic = 1;
    private const int NotFound = 1168;
    private const int MaximumBlobBytes = 5 * 512;

    // Only the two opt-in targets. No credential enumeration, profile lookup or caller-supplied path.
    internal static string? ReadMistralBilling() => Read(MistralBilling.MistralBillingCredential.Target);
    internal static string? ReadOpenRouterDaily() => Read(OpenRouterDaily.CredentialTarget);

    private static string? Read(string target)
    {
        if (!CredRead(target, Generic, 0, out var buffer))
        {
            if (Marshal.GetLastPInvokeError() == NotFound) return null;
            throw new InvalidOperationException("The selected Windows credential is unreadable.");
        }
        try
        {
            if (buffer == IntPtr.Zero) return "";
            var credential = Marshal.PtrToStructure<NativeCredentialPrefix>(buffer);
            if (credential.Type != Generic || credential.Blob == IntPtr.Zero ||
                credential.BlobSize is 0 or > MaximumBlobBytes || credential.BlobSize % 2 != 0)
                return "";
            var bytes = new byte[(int)credential.BlobSize];
            try
            {
                Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
                return DecodePassword(bytes);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { if (buffer != IntPtr.Zero) CredFree(buffer); }
    }

    // Only the intended local password text representation, never an arbitrary binary credential.
    internal static string DecodePassword(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 2 or > MaximumBlobBytes || bytes.Length % 2 != 0) return "";
        if (bytes[^2] == 0 && bytes[^1] == 0) bytes = bytes[..^2];
        for (var index = 0; index < bytes.Length; index += 2)
            if (bytes[index + 1] != 0 || bytes[index] is < (byte)'!' or > (byte)'~') return "";
        return Encoding.Unicode.GetString(bytes);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredentialPrefix
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr buffer);
}
