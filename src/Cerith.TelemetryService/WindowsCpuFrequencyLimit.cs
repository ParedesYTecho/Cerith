#nullable enable

using System;
using System.Runtime.InteropServices;

namespace Cerith.TelemetryService;

internal static class WindowsCpuFrequencyLimit
{
    private const int ProcessorInformation = 11;
    private const uint MaxSingleGroupProcessors = 64;

    internal const string ReadFailed = "cpu_frequency_limit_read_failed";
    internal const string InvalidReading = "invalid_cpu_frequency_limit";

    internal readonly record struct Topology(ushort Groups, uint Processors)
    {
        internal bool Supported => Groups == 1 && Processors is > 0 and <= MaxSingleGroupProcessors;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessorPowerInformation
    {
        public uint Number, MaxMhz, CurrentMhz, MhzLimit, MaxIdleState, CurrentIdleState;
    }

    internal static (double? Megahertz, string? Error) Read()
    {
        var before = ReadTopology();
        if (!before.Supported) return default;

        var rows = new ProcessorPowerInformation[(int)before.Processors];
        var bytes = checked((uint)(rows.Length * Marshal.SizeOf<ProcessorPowerInformation>()));
        var status = CallNtPowerInformation(ProcessorInformation, IntPtr.Zero, 0, rows, bytes);
        return Project(before, ReadTopology(), status, rows);
    }

    internal static (double? Megahertz, string? Error) Project(
        Topology before, Topology after, int status, ReadOnlySpan<ProcessorPowerInformation> rows)
    {
        if (!before.Supported || before != after) return default;
        if (status != 0) return (null, ReadFailed);
        if (rows.Length != before.Processors) return (null, InvalidReading);

        ulong seen = 0;
        uint minimum = uint.MaxValue;
        foreach (var row in rows)
        {
            if (row.Number >= before.Processors || row.MaxMhz is 0 or uint.MaxValue ||
                row.MhzLimit == 0 || row.MhzLimit > row.MaxMhz)
                return (null, InvalidReading);
            var bit = 1UL << (int)row.Number;
            if ((seen & bit) != 0) return (null, InvalidReading);
            seen |= bit;
            minimum = Math.Min(minimum, row.MhzLimit);
        }
        return (minimum, null);
    }

    private static Topology ReadTopology()
    {
        var groups = GetActiveProcessorGroupCount();
        return new(groups, groups == 1 ? GetActiveProcessorCount(0) : 0u);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetActiveProcessorCount(ushort groupNumber);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CallNtPowerInformation(int informationLevel, IntPtr inputBuffer, uint inputBytes,
        [Out] ProcessorPowerInformation[] outputBuffer, uint outputBytes);
}
