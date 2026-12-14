#nullable enable

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PowerRow = Cerith.TelemetryService.WindowsCpuFrequencyLimit.ProcessorPowerInformation;
using Topology = Cerith.TelemetryService.WindowsCpuFrequencyLimit.Topology;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class WindowsCpuFrequencyLimitTests
{
    [TestMethod]
    public void CompleteGroupUsesTheSmallestLimitNotCurrentClockOrArrayPosition()
    {
        var topology = new Topology(1, 16);
        var rows = Rows();
        rows[7].MhzLimit = 2800;
        Array.Reverse(rows);

        var result = WindowsCpuFrequencyLimit.Project(topology, topology, 0, rows);

        Assert.AreEqual(2800d, result.Megahertz!.Value);
        Assert.IsNull(result.Error);
        Assert.AreEqual(24, Marshal.SizeOf<PowerRow>());
    }

    [TestMethod]
    [DataRow(2, 16, 2, 16)]
    [DataRow(1, 16, 2, 16)]
    [DataRow(1, 16, 1, 15)]
    [DataRow(1, 0, 1, 0)]
    [DataRow(1, 65, 1, 65)]
    public void UnsupportedOrChangingTopologyReturnsNoPartialValue(int beforeGroups, int beforeCpus,
        int afterGroups, int afterCpus)
    {
        var before = new Topology((ushort)beforeGroups, (uint)beforeCpus);
        var after = new Topology((ushort)afterGroups, (uint)afterCpus);
        var result = WindowsCpuFrequencyLimit.Project(before, after, 0, Rows());
        Assert.IsNull(result.Megahertz);
        Assert.IsNull(result.Error);
    }

    [TestMethod]
    [DataRow("zero")]
    [DataRow("over-maximum")]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("foreign")]
    [DataRow("zero-maximum")]
    [DataRow("sentinel")]
    public void MissingContradictoryOrDuplicateRowsAreNotPublished(string defect)
    {
        var topology = new Topology(1, 16);
        var rows = Rows();
        switch (defect)
        {
            case "zero": rows[8].MhzLimit = 0; break;
            case "over-maximum": rows[8].MhzLimit = 5000; break;
            case "missing": rows = rows[..15]; break;
            case "duplicate": rows[8].Number = 7; break;
            case "foreign": rows[8].Number = 16; break;
            case "zero-maximum": rows[8].MaxMhz = 0; break;
            case "sentinel": rows[8].MaxMhz = rows[8].MhzLimit = uint.MaxValue; break;
            default: throw new AssertFailedException("Missing fixture");
        }

        var result = WindowsCpuFrequencyLimit.Project(topology, topology, 0, rows);

        Assert.IsNull(result.Megahertz);
        Assert.AreEqual(WindowsCpuFrequencyLimit.InvalidReading, result.Error);
    }

    [TestMethod]
    public void AFailedNativeReadCannotRevalidateAnEarlierValidBuffer()
    {
        var topology = new Topology(1, 16);
        var rows = Rows();
        Assert.AreEqual(4100d, WindowsCpuFrequencyLimit.Project(topology, topology, 0, rows).Megahertz!.Value);

        var fault = WindowsCpuFrequencyLimit.Project(topology, topology, unchecked((int)0xc0000022), rows);
        Assert.IsNull(fault.Megahertz);
        Assert.AreEqual(WindowsCpuFrequencyLimit.ReadFailed, fault.Error);

        rows[5].MhzLimit = 3300;
        Assert.AreEqual(3300d, WindowsCpuFrequencyLimit.Project(topology, topology, 0, rows).Megahertz!.Value);
    }

    private static PowerRow[] Rows() => Enumerable.Range(0, 16).Select(index => new PowerRow
    {
        Number = (uint)index, MaxMhz = 4100, CurrentMhz = 1100, MhzLimit = 4100
    }).ToArray();
}
