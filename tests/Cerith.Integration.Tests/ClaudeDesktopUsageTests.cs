#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32.SafeHandles;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ClaudeDesktopUsageTests
{
    private const string Org = "10000000-0000-4000-8000-000000000001";
    private const string Family = "Claude_pzs8sxrjxfjjc";
    private const string FileName = "plan-usage-history.json";
    private static readonly DateTimeOffset At = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private string _local = "";
    private string _roaming = "";
    private string Classic => Path.Combine(_roaming, "Claude", FileName);
    private string Store => Path.Combine(_local, "Claude-Data", Family, FileName);
    private string Link => Path.Combine(_local, "Claude-Data");
    private string Target => Path.Combine(_local, "ClaudeData", "Claude-Data");
    private string Redirected => Path.Combine(Target, Family, FileName);
    private string Legacy => Path.Combine(_local, "Packages", Family, "LocalCache", "Roaming", "Claude", FileName);

    [TestInitialize]
    public void Start()
    {
        _local = Directory.CreateTempSubdirectory("cerith-desktop-").FullName;
        // Hosted Windows TEMP can use an 8.3 alias. A real relocated Store root
        // uses the canonical path checked by the reader, not the runner's alias.
        if (_local.Contains('~'))
        {
            using var handle = CreateFileW(_local, 0x80, FileShare.Read, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            Assert.IsFalse(handle.IsInvalid);
            var path = new StringBuilder(32768);
            var length = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0);
            var canonical = path.ToString();
            Assert.IsTrue(length > 4 && length == canonical.Length && canonical.StartsWith(@"\\?\", StringComparison.Ordinal));
            Assert.IsTrue(Path.GetFileName(canonical) == Path.GetFileName(_local));
            _local = canonical[4..];
        }
        _roaming = Path.Combine(_local, "roaming");
    }

    [TestCleanup]
    public void Finish()
    {
        if (Directory.Exists(Link) && File.GetAttributes(Link).HasFlag(FileAttributes.ReparsePoint))
            Directory.Delete(Link);
        Directory.Delete(_local, true);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = At;
        public TimeSpan Elapsed { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
        public override long GetTimestamp() => Elapsed.Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static string Sample(DateTimeOffset at, string usage = """{"fh":23.5,"sd":75}""", string org = Org) =>
        $$"""{"org":"{{org}}","t":{{at.ToUnixTimeMilliseconds()}},"u":{{usage}} }""";

    private static string Frame(params string[] samples) =>
        """{"version":2,"samples":[""" + string.Join(',', samples) + "]}";

    private static void Put(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    private ClaudeDesktopUsageReader Granted(Clock? clock = null)
    {
        SourcePermissions.Load(_local).Save([ClaudeDesktopUsage.Grant]);
        return new(_local, _roaming, clock ?? new Clock());
    }

    private static void Absent(MetricSnapshot[] snapshots, string code)
    {
        Assert.AreEqual(2, snapshots.Length);
        Assert.IsTrue(snapshots.All(s => s.Value is null && s.State != MetricState.Fresh &&
            s.Scope is null && s.ErrorCode == code && s.Confidence == MetricConfidence.Unknown), code);
    }

    [TestMethod]
    public void RequiresItsOwnGrantEvenWithCallbackAndImportEnabled()
    {
        Put(Classic, Frame(Sample(At)));
        var reader = new ClaudeDesktopUsageReader(_local, _roaming, new Clock());
        Absent(reader.Poll(), "desktop_revoked");
        SourcePermissions.Load(_local).Save(["claude-callback", "claude-statusline", "claude-usage-report", "history"]);
        Absent(reader.Poll(), "desktop_revoked");
        Assert.IsFalse(ManualQuota.IsGrant(ClaudeDesktopUsage.Grant));
        Assert.IsFalse(ManualQuota.IsCallbackGrant(ClaudeDesktopUsage.Grant));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void AutomaticReadUsesNewestSampleAndOnlyKnownWindows(int location)
    {
        var reader = Granted();
        var path = location == 0 ? Classic : location == 1 ? Store : Legacy;
        var newest = At.AddMinutes(-14);
        var input = Frame(Sample(newest, """{"fh":0.001,"sd":100,"so":1,"xu":47,"canary":"private"}"""),
            Sample(At.AddMinutes(-15)));
        Put(path, input);
        var rows = reader.Poll();
        Assert.AreEqual(2, rows.Length);
        Assert.IsTrue(rows.All(s => s.ObservedAt == newest && s.Confidence == MetricConfidence.Unknown &&
            s.State == MetricState.Stale && s.Scope is null && s.Source == ClaudeDesktopUsage.Source));
        Assert.AreEqual(ClaudeDesktopUsage.FiveHour, rows[0].MetricId);
        Assert.AreEqual(TimeSpan.FromHours(5), rows[0].WindowDuration);
        Assert.AreEqual(99.999d, rows[0].Value!.Value.AsDouble());
        Assert.AreEqual(ClaudeDesktopUsage.SevenDay, rows[1].MetricId);
        Assert.AreEqual(TimeSpan.FromDays(7), rows[1].WindowDuration);
        Assert.AreEqual(0d, rows[1].Value!.Value.AsDouble());
        var metadata = JsonSerializer.Serialize(rows.Select(s => new { s.MetricId, s.Source, s.ErrorCode }));
        Assert.IsFalse(metadata.Contains(Org) || metadata.Contains("private") || metadata.Contains(_local));
        Assert.AreEqual(input, File.ReadAllText(path));
    }

    [TestMethod]
    public void NoBackfillFromEarlierRowsAndNoInventedQuotaOrReset()
    {
        var reader = Granted();
        var current = Sample(At, """{"fh":null,"sd":0,"resets_at":42}""").Replace(",\"u\":", ".0,\"u\":");
        Put(Classic, Frame(Sample(At.AddMinutes(-2)), current));
        var rows = reader.Poll();
        Assert.IsNull(rows[0].Value);
        Assert.AreEqual("desktop_missing_meter", rows[0].ErrorCode);
        Assert.AreEqual(100d, rows[1].Value!.Value.AsDouble());
        Assert.AreEqual(2, rows.Length);
    }

    [TestMethod]
    public void RejectsUnknownShapeAmbiguousOwnerOrTime()
    {
        var good = Sample(At);
        var frame = Frame(good);
        var other = Sample(At.AddMinutes(-1), org: "10000000-0000-4000-8000-000000000002");
        var tooMany = Frame(Enumerable.Repeat(good, 8193).ToArray());
        var invalid = new[]
        {
            "{", "[]", frame.Replace("\"version\":2", "\"version\":1"), frame.Replace("\"version\":2,", ""),
            Frame(), Frame(good, other), Frame(good, Sample(At, """{"fh":5}""")),
            Frame(good.Replace($"\"org\":\"{Org}\",", "")), Frame(Sample(At, org: "bad")),
            Frame(Sample(At.AddMilliseconds(1))), Frame(good.Replace("\"t\":", "\"t\":1,\"t\":")),
            Frame(good.Replace(",\"u\":", ".1,\"u\":")),
            Frame(Sample(At, """{"fh":5,"fh":6}""")), Frame(Sample(At, "[]")),
            Frame(good.Replace("\"t\":", "\"t\":\"secret\",\"x\":")), tooMany
        };
        Granted();
        foreach (var json in invalid)
        {
            Put(Classic, json);
            Absent(new ClaudeDesktopUsageReader(_local, _roaming, new Clock()).Poll(), "desktop_invalid");
        }
    }

    [TestMethod]
    [DataRow("""{"fh":-1,"sd":0}""", 0, 100d)]
    [DataRow("""{"fh":100.00000000000000000001,"sd":100}""", 0, 0d)]
    [DataRow("""{"fh":1e-99,"sd":10.25}""", 0, 89.75d)]
    [DataRow("""{"fh":17,"sd":"0"}""", 1, 83d)]
    public void MalformedPercentageDoesNotHideTheOtherWindowOrRestoreAnOlderValue(string meters, int invalidSlot, double remaining)
    {
        var observed = At.AddMinutes(-1);
        Put(Classic, Frame(Sample(At.AddMinutes(-5)), Sample(observed, meters)));
        var rows = Granted().Poll();
        var bad = rows[invalidSlot];
        var good = rows[1 - invalidSlot];
        Assert.IsNotNull(good.Value, "The independently valid window was hidden.");
        Assert.AreEqual(remaining, good.Value.Value.AsDouble());
        Assert.AreEqual(invalidSlot == 0 ? ClaudeDesktopUsage.FiveHour : ClaudeDesktopUsage.SevenDay, bad.MetricId);
        Assert.AreEqual(MetricState.Error, bad.State);
        Assert.AreEqual("desktop_invalid_meter", bad.ErrorCode);
        Assert.IsNull(bad.Value);
        var view = MetricPresentation.Create(new(bad.MetricId, "0.0"), null, bad);
        Assert.AreEqual("—", view.ValueText);
        StringAssert.Contains(view.StateText, "Invalid percentage");
        Assert.AreEqual(invalidSlot == 1 ? ClaudeDesktopUsage.FiveHour : ClaudeDesktopUsage.SevenDay, good.MetricId);
        Assert.AreEqual(invalidSlot == 1 ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7), good.WindowDuration);
        Assert.AreEqual(observed, good.ObservedAt);
        Assert.AreEqual(MetricState.Stale, good.State);
        Assert.AreEqual(MetricConfidence.Unknown, good.Confidence);
        Assert.IsNull(good.Scope);
    }

    [TestMethod]
    [DataRow("""{"fh":null,"sd":"0"}""", "desktop_missing_meter", "desktop_invalid_meter")]
    [DataRow("""{"fh":101,"sd":-1}""", "desktop_invalid_meter", "desktop_invalid_meter")]
    public void MissingAndMalformedWindowsRemainDistinct(string meters, string fiveHourCode, string weeklyCode)
    {
        Put(Classic, Frame(Sample(At.AddMinutes(-1)), Sample(At, meters)));
        var rows = Granted().Poll();
        Assert.IsTrue(rows.All(s => s.Value is null && s.Scope is null));
        Assert.AreEqual(fiveHourCode, rows[0].ErrorCode);
        Assert.AreEqual(weeklyCode, rows[1].ErrorCode);
        Assert.AreEqual(fiveHourCode == "desktop_missing_meter" ? MetricState.Unavailable : MetricState.Error, rows[0].State);
        Assert.AreEqual(MetricState.Error, rows[1].State);
    }

    [TestMethod]
    public void IgnoresUnrelatedFilesAndDeclinesMultipleCaches()
    {
        var clock = new Clock();
        var reader = Granted(clock);
        Put(Path.Combine(_roaming, "Claude", "config.json"), Frame(Sample(At)));
        Put(Legacy.Replace(Family, "Claude_other"), Frame(Sample(At)));
        Absent(reader.Poll(), "desktop_missing");
        Put(Classic, Frame(Sample(At)));
        Put(Store, Frame(Sample(At.AddMinutes(-1))));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Absent(reader.Poll(), "desktop_ambiguous");
    }

    [TestMethod]
    public void CacheExpiresDespiteWallClockRollbackAndDoesNotMaskErrorsOrRevocation()
    {
        var clock = new Clock();
        var reader = Granted(clock);
        Put(Classic, Frame(Sample(At.AddMinutes(-29))));
        Assert.IsNotNull(reader.Poll()[0].Value);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        var expired = reader.Poll();
        Absent(expired, "desktop_expired");
        foreach (var row in expired)
        {
            var view = MetricPresentation.Create(new(row.MetricId, "0.0"), null, row);
            Assert.AreEqual(MetricState.Unavailable, view.State);
            Assert.AreEqual("\u2014", view.ValueText);
            StringAssert.Contains(view.StateText, "Expired");
        }
        Put(Classic, Frame(Sample(At)));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Assert.IsNotNull(reader.Poll()[0].Value);
        Put(Classic, "{");
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Absent(reader.Poll(), "desktop_invalid");
        Put(Classic, Frame(Sample(At)));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Assert.IsNotNull(reader.Poll()[0].Value);
        SourcePermissions.Load(_local).Save([]);
        Absent(reader.Poll(), "desktop_revoked");
    }

    [TestMethod]
    public void CorrectedClockAcceptsANewerObservationButCannotReviveTheExpiredOne()
    {
        var clock = new Clock();
        var reader = Granted(clock);
        Put(Classic, Frame(Sample(At)));
        Assert.IsNotNull(reader.Poll()[0].Value);

        clock.Now = At.AddHours(1);
        clock.Elapsed += TimeSpan.FromSeconds(1);
        // The cached observation must expire before the next provider read. The writer
        // deliberately excludes a concurrent read; a disk error is not proof of expiry.
        using (var pendingWrite = File.Open(Classic, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            var expired = reader.Poll();
            foreach (var row in expired) Assert.AreEqual("desktop_expired", row.ErrorCode,
                $"Synthetic clock: UTC {clock.Now:O}, elapsed {clock.Elapsed}, state {row.State}.");
            Absent(expired, "desktop_expired");

            // Once a read is due, report the actual I/O failure without exposing the old value.
            clock.Elapsed += TimeSpan.FromSeconds(30);
            Absent(reader.Poll(), "desktop_unreadable");
        }

        clock.Now = At.AddMinutes(2);
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Put(Classic, Frame(Sample(At, """{"fh":0,"sd":0}""")));
        Absent(reader.Poll(), "desktop_expired"); // Different values are not a new timestamp.

        var later = At.AddMinutes(1);
        clock.Elapsed += TimeSpan.FromSeconds(30);
        Put(Classic, Frame(Sample(later, """{"fh":100,"sd":7.125}""")));
        var freshObservation = reader.Poll();
        Assert.AreEqual(0d, freshObservation[0].Value?.AsDouble());
        Assert.AreEqual(92.875d, freshObservation[1].Value?.AsDouble());
        Assert.AreEqual(later, freshObservation[1].ObservedAt);
        Assert.AreEqual(MetricState.Stale, freshObservation[1].State);

        clock.Elapsed += TimeSpan.FromSeconds(30);
        Put(Classic, Frame(Sample(At)));
        Assert.IsTrue(reader.Poll().All(s => s.Value is null), "The previously expired sample must not return.");
    }

    [TestMethod]
    public void DoesNotFollowAnArbitraryRedirectedStoreRoot()
    {
        var link = Directory.CreateDirectory(Path.Combine(_local, "Claude-Data")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_local, "synthetic-store")).FullName;
        var file = Path.Combine(target, Family, FileName);
        Put(file, Frame(Sample(At)));
        try
        {
            Junction(link, target);
            Absent(Granted().Poll(), "desktop_invalid");
            Assert.AreEqual(Frame(Sample(At)), File.ReadAllText(file));
        }
        finally { Directory.Delete(link); }
    }

    private static void Junction(string link, string target)
    {
        // Same unprivileged mount-point fixture as ChartCsvFileTests. Both ends are disposable.
        Directory.CreateDirectory(link);
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var data = new byte[16 + substitute.Length + 4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xA0000003);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), checked((ushort)(data.Length - 8)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10), checked((ushort)substitute.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), checked((ushort)(substitute.Length + 2)));
        substitute.CopyTo(data, 16);
        using (var handle = CreateFileW(link, 0x40000000, FileShare.None, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            Assert.IsFalse(handle.IsInvalid);
            Assert.IsTrue(DeviceIoControl(handle, 0x900A4, data, (uint)data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero));
        }
        Assert.IsTrue(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
    }

    private void PutOwnedStore(string json)
    {
        Put(Redirected, json);
        if (!Directory.Exists(Link)) Junction(Link, Target);
        // Elevated runners may assign Administrators, not the caller's SID, to
        // new objects. Prove that version fails closed before setting only the
        // owner on our three disposable objects, never on the junction.
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        FileSystemInfo[] objects = [new DirectoryInfo(Target), new DirectoryInfo(Path.Combine(Target, Family)),
            new FileInfo(Redirected)];
        foreach (var node in objects)
        {
            Assert.IsFalse(node.Attributes.HasFlag(FileAttributes.ReparsePoint));
            FileSystemSecurity Owner() => node is DirectoryInfo directory
                ? directory.GetAccessControl(AccessControlSections.Owner)
                : ((FileInfo)node).GetAccessControl(AccessControlSections.Owner);
            var security = Owner();
            if (user.Equals(security.GetOwner(typeof(SecurityIdentifier)))) continue;
            Assert.ThrowsExactly<InvalidDataException>(() => new QuotaImportFile.ClaudeDesktopStore().Read(_local));
            security.SetOwner(user);
            if (node is DirectoryInfo folder) folder.SetAccessControl((DirectorySecurity)security);
            else ((FileInfo)node).SetAccessControl((FileSecurity)security);
            Assert.IsTrue(user.Equals(Owner().GetOwner(typeof(SecurityIdentifier))));
        }
    }

    [TestMethod]
    public void RestrictsTheLiteralTargetBeforeOpeningAnyOtherDirectory()
    {
        Assert.IsTrue(QuotaImportFile.ClaudeDesktopStore.IsPermittedTarget(@"Z:\ClaudeData\Claude-Data", _local));
        Assert.IsTrue(QuotaImportFile.ClaudeDesktopStore.IsPermittedTarget(Target, _local));
        foreach (var invalid in new[]
        {
            @"\\server\share\ClaudeData\Claude-Data", @"\\?\Z:\ClaudeData\Claude-Data",
            @"\??\Z:\ClaudeData\Claude-Data", @"Z:\Other\..\ClaudeData\Claude-Data",
            @"Z:\Users\other\ClaudeData\Claude-Data", @"Z:\ClaudeData\Claude-Data:stream",
            @"Z:\ClaudeData\Claude-Data.", @"Z:\ClaudeData\Claude-Data\Other",
            @"Z:ClaudeData\Claude-Data", @"Z:\ClaudeData\Claude-Data" + '\0'
        }) Assert.IsFalse(QuotaImportFile.ClaudeDesktopStore.IsPermittedTarget(invalid, _local));
    }

    [TestMethod]
    public void RedirectedCacheUpdatesButReplacingThePackageBreaksContinuity()
    {
        var clock = new Clock();
        PutOwnedStore(Frame(Sample(At)));
        var policy = Path.Combine(_local, "isolated-policy");
        SourcePermissions.Load(policy).Save([ClaudeDesktopUsage.Grant]);
        var reader = new ClaudeDesktopUsageReader(_local, _roaming, clock, policy);
        var first = reader.Poll()[0];
        Assert.IsNull(first.ErrorCode, "The synthetic Store profile must be eligible.");
        Assert.AreEqual(76.5d, first.Value!.Value.AsDouble());
        File.Delete(Redirected);
        PutOwnedStore(Frame(Sample(At, """{"fh":25,"sd":40}""")));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Assert.AreEqual(75d, reader.Poll()[0].Value!.Value.AsDouble());
        Directory.Move(Path.Combine(Target, Family), Path.Combine(Target, "previous"));
        PutOwnedStore(Frame(Sample(At)));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Absent(reader.Poll(), "desktop_invalid");
    }

    [TestMethod]
    public void ReplacingTheJunctionOrRemovingTheStoreCannotSwitchToASecondCache()
    {
        var clock = new Clock();
        PutOwnedStore(Frame(Sample(At)));
        var reader = Granted(clock);
        Assert.IsNotNull(reader.Poll()[0].Value);
        Directory.Delete(Link);
        Put(Classic, Frame(Sample(At)));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Absent(reader.Poll(), "desktop_invalid");
        File.Delete(Classic);
        Put(Store, Frame(Sample(At)));
        clock.Elapsed += TimeSpan.FromMinutes(1);
        Absent(reader.Poll(), "desktop_invalid");
    }

    [TestMethod]
    public void ClaudeExceptionNeverAppliesToImportsOrOtherDesktopPaths()
    {
        Put(Redirected, Frame(Sample(At)));
        var imports = Path.Combine(_local, "Cerith", "imports");
        var classicDirectory = Path.Combine(_roaming, "Claude");
        Junction(imports, Target);
        Junction(classicDirectory, Target);
        try
        {
            Assert.ThrowsExactly<InvalidDataException>(() =>
            {
                using var import = new QuotaImportFile(_local, "kimi-snapshot");
            });
            Absent(Granted().Poll(), "desktop_invalid");
        }
        finally
        {
            Directory.Delete(imports);
            Directory.Delete(classicDirectory);
        }
    }

    [TestMethod]
    public void ReparseBelowApprovedRootAndMultiplyLinkedLeafRemainBlocked()
    {
        var other = Path.Combine(_local, "other");
        var package = Path.Combine(Target, Family);
        var outside = Path.Combine(other, FileName);
        Put(outside, Frame(Sample(At)));
        Junction(package, other);
        Junction(Link, Target);
        try { Absent(Granted().Poll(), "desktop_invalid"); }
        finally { Directory.Delete(package); }
        Directory.CreateDirectory(package);
        Assert.IsTrue(CreateHardLinkW(Redirected, outside, IntPtr.Zero));
        Absent(Granted().Poll(), "desktop_invalid");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, uint length,
        IntPtr output, uint outputSize, out uint returned, IntPtr overlapped);

    [TestMethod]
    public void RejectsHardLinksOversizedAndContendedFiles()
    {
        var target = Path.Combine(_local, "synthetic");
        Put(target, Frame(Sample(At)));
        Directory.CreateDirectory(Path.GetDirectoryName(Classic)!);
        Assert.IsTrue(CreateHardLinkW(Classic, target, IntPtr.Zero));
        Absent(Granted().Poll(), "desktop_invalid");
        File.Delete(Classic);
        Put(Classic, new string(' ', 1024 * 1024 + 1));
        Absent(Granted().Poll(), "desktop_invalid");
        Put(Classic, Frame(Sample(At)));
        using var writer = File.Open(Classic, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Absent(Granted().Poll(), "desktop_unreadable");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string file, string existingFile, IntPtr security);

    [TestMethod]
    public async Task HistoryTapDoesNotEvenQueueUnverifiableReadings()
    {
        var path = Path.Combine(_local, "synthetic.db");
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        using var recorder = new HistoryRecorder(bus, HistoryStore.OpenWriter(path, registry), HistoryRetention.Default,
            TimeSpan.FromSeconds(1), capacity: 1);
        var reader = Granted();
        Put(Classic, Frame(Sample(At)));
        foreach (var snapshot in reader.Poll()) await bus.PublishAsync(snapshot, CancellationToken.None);
        recorder.Flush();
        Assert.AreEqual(0L, recorder.Rejected);
        Assert.AreEqual(0L, recorder.Dropped);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OptInStartsNativeReaderAndSendsOnlyStaleSnapshotsWithoutWritingHistory(bool redirected)
    {
        var policy = SourcePermissions.Load(_local).Save([ClaudeDesktopUsage.Grant, "history"]);
        var id = ClaudeDesktopUsage.FiveHour;
        var pipe = "cerith-desktop-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(_local, "synthetic.db");
        var now = DateTimeOffset.UtcNow;
        var input = Frame(Sample(now, """{"fh":0.001,"sd":40}"""));
        if (redirected) PutOwnedStore(input);
        else Put(Store, input);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        var configured = TelemetryService.Program.CreateSources(registry, bus, null, stop, _local, _roaming);
        var sources = configured with
        {
            Ai = configured.Ai.ToDictionary(p => p.Key, p => p.Key == ClaudeDesktopUsage.Grant
                ? p.Value : () => throw new AssertFailedException()),
            History = () => HistoryStore.OpenWriter(path, registry),
            Server = () => server,
            Hardware = () => throw new AssertFailedException(),
            Gaming = () => throw new AssertFailedException()
        };
        await using var client = new NamedPipeMetricClient(pipe);
        await client.ConnectAsync(id, stop.Token);
        var service = TelemetryService.Program.RunSourcesAsync(sources, policy, registry, bus, stop);
        try
        {
            await using var frames = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            Assert.IsTrue(await frames.MoveNextAsync());
            var sample = frames.Current;
            Assert.IsNull(sample.ErrorCode, "The synthetic source must be readable before checking timestamps.");
            Assert.AreEqual(now.ToUnixTimeMilliseconds(), sample.ObservedAt.ToUnixTimeMilliseconds());
            Assert.AreEqual(TimeSpan.FromHours(5), sample.WindowDuration);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(ClaudeDesktopUsage.Source, sample.Source);
            Assert.IsNotNull(client.Descriptor);
            var view = MetricPresentation.Create(new(id, "0.0"), client.Descriptor, sample);
            Assert.AreEqual("99.999 %", view.ValueText);
            StringAssert.Contains(view.StateText, "Desktop cache");
            StringAssert.Contains(view.StateText, "Stale");
            Assert.AreEqual("Unverified", view.ConfidenceText);
            policy.Save([]);
            do { Assert.IsTrue(await frames.MoveNextAsync()); } while (frames.Current.Value is not null);
            Assert.AreEqual("desktop_revoked", frames.Current.ErrorCode);
            Assert.IsFalse(service.IsCompleted);
        }
        finally
        {
            await stop.CancelAsync();
            await service.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(_local, "Cerith", "imports")));
        using var db = HistoryStore.OpenReader(path);
        Assert.IsFalse(db.ReadCatalog(numericOnly: false).Any(m => ClaudeDesktopUsage.Matches(m.MetricId)));
    }
}
