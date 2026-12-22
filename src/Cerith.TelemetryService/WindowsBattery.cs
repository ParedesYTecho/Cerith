#nullable enable

using System.Runtime.InteropServices;

namespace Cerith.TelemetryService;

internal static class WindowsBattery
{
    internal static (double? Percent, string? Error) Project((byte Flags, byte Percent)? raw)
    {
        if (raw is not { } status) return (null, "battery_read_failed");
        // Bit 7 means no system battery; the sentinel 255 also has this bit set.
        if ((status.Flags & 0x80) != 0 || status.Percent == 255) return default;
        if ((status.Flags & 0x70) != 0 || status.Percent > 100) return (null, "invalid_battery_status");
        return (status.Percent, null);
    }

    internal static (byte Flags, byte Percent)? Read() =>
        GetSystemPowerStatus(out var status) ? (status.BatteryFlag, status.BatteryLifePercent) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
