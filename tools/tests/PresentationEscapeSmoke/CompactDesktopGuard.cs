#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Cerith.WidgetHost;

internal static class CompactDesktopGuard
{
    // Hidden windows can still take foreground during WinUI Focus(Keyboard).
    // Only the test runner may provision the desktop. Never switch desktops here.
    internal static bool CanRun()
    {
        const uint desktopReadObjects = 1;
        var input = OpenInputDesktop(0, false, desktopReadObjects);
        if (input == 0) return false;
        try
        {
            var current = DesktopName(GetThreadDesktop(GetCurrentThreadId()));
            string? interactive = DesktopName(input);
            return Matches(Environment.GetEnvironmentVariable("CERITH_COMPACT_QA_DESKTOP"), current, interactive);
        }
        finally { CloseDesktop(input); }
    }

    internal static bool Matches(string? expected, string? current, string? input)
    {
        const string prefix = "Cerith-CompactQA-";
        return expected is not null && expected.Length == prefix.Length + 32 &&
            expected.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(expected.Substring(prefix.Length), "N", out _) &&
            string.Equals(expected, current, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(input) && !string.Equals(current, input, StringComparison.OrdinalIgnoreCase);
    }

    private static string? DesktopName(nint desktop)
    {
        const int userObjectName = 2;
        var name = new StringBuilder(256);
        return desktop != 0 &&
            GetUserObjectInformationW(desktop, userObjectName, name, name.Capacity * sizeof(char), out _) &&
            name.Length > 0 ? name.ToString() : null;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint desiredAccess);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(nint desktop, int index, StringBuilder name, int bytes, out int needed);
}
