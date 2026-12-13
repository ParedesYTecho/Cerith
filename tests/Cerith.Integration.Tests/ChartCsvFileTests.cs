#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ChartCsvFileTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly DateTimeOffset End = Start.AddMinutes(1);
    private string _root = null!;
    private string Target => Path.Combine(_root, "Gráfico (1).csv");
    private string Canary => Path.Combine(_root, "canary.txt");

    [TestInitialize]
    public void StartTest() => _root = Directory.CreateTempSubdirectory("cerith-chart-").FullName;

    [TestCleanup]
    public void EndTest()
    {
        File.Delete(Target);
        File.Delete(Canary);
        Directory.Delete(_root);
    }

    private static HistoryChart Chart(double last = 9) =>
        new(new(HistoryResolution.Raw, Enumerable.Range(0, 10)
            .Select(i => new HistorySeriesPoint(Start.AddSeconds(i), i, i, i == 9 ? last : i)).ToArray()));

    private static void PutCanary(string path)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        file.Write("synthetic"u8);
    }

    private ChartCsvConfirmation Review(HistoryChart chart)
    {
        var review = ChartCsvConfirmation.Review(chart, Start, End, Target,
            chart.PreviewCsv(Start, End)!.Value.Csv);
        Assert.IsNotNull(review);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
        return review;
    }

    [TestMethod]
    public void ReviewRequiresValidPreviewAndDestinationButNeverOpensThePath()
    {
        var chart = Chart();
        var preview = chart.PreviewCsv(Start, End)!.Value.Csv;
        Assert.IsNull(ChartCsvConfirmation.Review(chart, Start, End, Target, preview + "changed"));
        Assert.IsNull(ChartCsvConfirmation.Review(Chart(double.NaN), Start, End, Target, preview));
        Assert.IsNull(ChartCsvConfirmation.Review(chart, Start, End, "", preview));
        Assert.IsNull(ChartCsvConfirmation.Review(chart, Start, End, Target + ":stream.csv", preview));
        Assert.IsNotNull(ChartCsvConfirmation.Review(chart, Start, End, Path.Combine(_root, "missing", "x.csv"), preview));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void CancelReloadEditOrRangeChangeConsumesConfirmationWithoutWriting()
    {
        var chart = Chart();
        var cancelled = Review(chart);
        cancelled.Cancel();
        Assert.AreEqual(ChartCsvResult.Cancelled, cancelled.Save(chart, Start, End, Target));
        Assert.AreEqual(ChartCsvResult.Cancelled, Review(chart).Save(Chart(), Start, End, Target));
        Assert.AreEqual(ChartCsvResult.Cancelled, Review(chart).Save(chart, Start, End.AddSeconds(1), Target));
        Assert.AreEqual(ChartCsvResult.Cancelled, Review(chart).Save(chart, Start.AddTicks(1), End, Target));
        var edited = Review(chart);
        Assert.AreEqual(ChartCsvResult.Cancelled, edited.Save(chart, Start, End, Target.ToUpperInvariant()));
        Assert.AreEqual(ChartCsvResult.Cancelled, edited.Save(chart, Start, End, Target));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public async Task ConfirmSavesTheReviewedSnapshotOnceAndReportsCollisions()
    {
        var chart = Chart();
        var original = chart.ProjectChartCsv(Start, End);
        var review = Review(chart);
        ((HistorySeriesPoint[])chart.Series.Points)[9] = new(Start.AddSeconds(9), 55, 55, 55);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            review.Save(chart, Start, End, Target))));
        CollectionAssert.AreEquivalent(new[] { ChartCsvResult.Saved, ChartCsvResult.Cancelled }, results);
        var again = ChartCsvConfirmation.Review(chart, Start, End, Target, chart.PreviewCsv(Start, End)!.Value.Csv);
        Assert.IsNotNull(again);
        Assert.AreEqual(ChartCsvResult.Exists, again.Save(chart, Start, End, Target));
        Assert.AreEqual(original, File.ReadAllText(Target));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void WritesOnlyTheConfirmedFullProjectionInUtf8()
    {
        var chart = Chart();
        int calls = 0;
        Assert.AreEqual(ChartCsvResult.Saved, ChartCsvFile.Save(chart, Start, End, Target, path =>
        {
            calls++;
            Assert.AreEqual(Target, path);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
            return true;
        }));
        Assert.AreEqual(1, calls);
        var csv = chart.ProjectChartCsv(Start, End)!;
        Assert.AreEqual(11, csv.Split("\r\n").Length);
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(csv), File.ReadAllBytes(Target));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void NoWriteWithoutAValidChartAndExplicitConfirmation()
    {
        bool asked = false;
        Assert.AreEqual(ChartCsvResult.Unavailable, ChartCsvFile.Save(Chart(double.NaN), Start, End, Target, _ => asked = true));
        Assert.AreEqual(ChartCsvResult.Unavailable, ChartCsvFile.Save(Chart(), Start, Start.AddSeconds(9), Target, _ => asked = true));
        Assert.IsFalse(asked);
        Assert.AreEqual(ChartCsvResult.Cancelled, ChartCsvFile.Save(Chart(), Start, End, Target, _ => { asked = true; return false; }));
        Assert.IsTrue(asked);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() => ChartCsvFile.Save(Chart(), Start, End, Target,
            _ => { stop.Cancel(); return true; }, stop.Token));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void RejectsImplicitNetworkStreamDeviceAndAmbiguousNamesBeforeConfirmation()
    {
        foreach (var path in new[]
        {
            "", "relative.csv", @"C:relative.csv", @"\\synthetic.invalid\share\test.csv",
            @"\\?\C:\file.csv", @"\\.\NUL.csv", @"//synthetic.invalid/share/x.csv",
            Target + ":stream.csv", Target + " ", Target + ".exe", Target + "\0.csv",
            Path.Combine(_root, ".", "test.csv"), Path.Combine(_root, "..", "test.csv"),
            Path.Combine(_root, "bad. ", "test.csv"), Path.Combine(_root, "con .csv"),
            Path.Combine(_root, "LPT1.csv"), Path.Combine(_root, "COM¹.csv"), Path.Combine(_root, "NUL.csv"),
            Path.Combine(_root, ".csv"), Path.Combine(_root, "missing", "fixture.csv")
        })
        {
            bool asked = false;
            Assert.AreEqual(ChartCsvResult.Unavailable, ChartCsvFile.Save(Chart(), Start, End, path, _ => { asked = true; return false; }));
            Assert.IsFalse(asked);
        }
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void JunctionInThePathIsRefusedBeforeConfirmation()
    {
        var link = Directory.CreateDirectory(Path.Combine(_root, "link.csv")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        try
        {
            // A junction contained entirely in this fixture needs no elevated symlink privilege.
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + folder);
            var data = new byte[16 + substitute.Length + 4];
            BinaryPrimitives.WriteUInt32LittleEndian(data, 0xA0000003); // IO_REPARSE_TAG_MOUNT_POINT
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), checked((ushort)(data.Length - 8)));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), checked((ushort)substitute.Length));
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), checked((ushort)(substitute.Length + 2)));
            substitute.CopyTo(data, 16);
            using (var handle = CreateFileW(link, 0x40000000, FileShare.None, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
            {
                Assert.IsFalse(handle.IsInvalid);
                const uint setReparsePoint = 0x900A4;
                Assert.IsTrue(DeviceIoControl(handle, setReparsePoint, data, (uint)data.Length,
                    IntPtr.Zero, 0, out _, IntPtr.Zero));
            }
            Assert.IsTrue(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
            bool asked = false;
            Assert.AreEqual(ChartCsvResult.Unavailable, ChartCsvFile.Save(Chart(), Start, End, Path.Combine(link, "test.csv"), _ =>
            {
                asked = true;
                return false;
            }));
            Assert.IsFalse(asked);
            Assert.AreNotEqual(ChartCsvResult.Saved, ChartCsvFile.Save(Chart(), Start, End, link, _ => true));
            Assert.IsTrue(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
            Assert.AreEqual(0, Directory.GetFileSystemEntries(folder).Length);
        }
        finally
        {
            Directory.Delete(link);
            Directory.Delete(folder);
        }
    }

    [TestMethod]
    public void ParentCannotBeMovedDuringConfirmation()
    {
        var parent = Directory.CreateDirectory(Path.Combine(_root, "pinned")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(parent, "child")).FullName;
        var moved = Path.Combine(_root, "moved");
        var path = Path.Combine(child, "test.csv");
        bool swapped = false;
        try
        {
            var written = ChartCsvFile.Save(Chart(), Start, End, path, _ =>
            {
                using var change = CreateFileW(child, 0x40000000, FileShare.ReadWrite | FileShare.Delete,
                    IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                Assert.IsTrue(change.IsInvalid, "The parent must be pinned against a concurrent junction writer.");
                try { Directory.Move(parent, moved); swapped = true; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
                return false;
            });
            Assert.IsFalse(swapped);
            Assert.AreEqual(ChartCsvResult.Saved, written);
            Assert.AreEqual(Chart().ProjectChartCsv(Start, End), File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(Path.Combine(swapped ? moved : parent, "child"));
            Directory.Delete(swapped ? moved : parent);
        }
    }

    [TestMethod]
    public void DestinationCreatedDuringConfirmationIsNeverReplaced()
    {
        Assert.AreEqual(ChartCsvResult.Exists, ChartCsvFile.Save(Chart(), Start, End, Target, path =>
        {
            PutCanary(path);
            return true;
        }));
        Assert.AreEqual("synthetic", File.ReadAllText(Target));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public void AnExistingHardLinkIsNeverChangedOrDeleted()
    {
        PutCanary(Canary);
        Assert.IsTrue(CreateHardLinkW(Target, Canary, IntPtr.Zero));
        Assert.AreEqual(ChartCsvResult.Exists, ChartCsvFile.Save(Chart(), Start, End, Target, _ => true));
        Assert.AreEqual("synthetic", File.ReadAllText(Target));
        Assert.AreEqual("synthetic", File.ReadAllText(Canary));
        Assert.AreEqual(2, Directory.GetFileSystemEntries(_root).Length);
    }

    [TestMethod]
    public async Task ExactlyOneConcurrentWriterCanPublishToAConfirmedPath()
    {
        using var barrier = new Barrier(2);
        var charts = new[] { Chart(), new HistoryChart(new(HistoryResolution.Minute, [new(Start, 3, 5, 4, 2)])) };
        var results = await Task.WhenAll(charts.Select(chart => Task.Run(() =>
            ChartCsvFile.Save(chart, Start, End, Target, _ => barrier.SignalAndWait(TimeSpan.FromSeconds(10))))));
        CollectionAssert.AreEquivalent(new[] { ChartCsvResult.Saved, ChartCsvResult.Exists }, results);
        var winner = charts[Array.IndexOf(results, ChartCsvResult.Saved)];
        Assert.AreEqual(winner.ProjectChartCsv(Start, End), File.ReadAllText(Target));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(_root).Length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr security);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, uint length,
        IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);
}
