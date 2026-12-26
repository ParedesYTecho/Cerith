#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class QuotaImportTests
{
    private string _local = "";
    private string Home => Path.Combine(_local, "Cerith");
    private string Imports => Path.Combine(Home, "imports");
    private string PathFor(string grant) => Path.Combine(Imports, grant + ".json");
    private static readonly DateTimeOffset Observed = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Claude = "claude-statusline";
    private const string Kimi = "kimi-snapshot";
    private const string Weekly = "claude-usage-report";
    private const string Status = "antigravity-statusline";
    private const string Balance = "deepseek-balance-import";
    private const string Tiny = "0.000000000000000000000001";
    private const string KimiPayload = """{"kind":"ok","quota":{"usages":{"limit5h":{"usedRatio":0.23}}}}""";

    [TestInitialize]
    public void Start() => _local = Directory.CreateTempSubdirectory("cerith-import-").FullName;

    [TestCleanup]
    public void Finish() => Directory.Delete(_local, recursive: true);

    private string Run(string grant, string argument, string input, DateTimeOffset now, int expected = 0)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        using var output = new StringWriter();
        Assert.AreEqual(expected, QuotaImport.Command(["--import", grant, argument], stream, output, _local, now));
        if (expected != 0 || argument == "--commit") Assert.AreEqual("", output.ToString());
        return output.ToString();
    }

    private static string Time(DateTimeOffset at) => at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private QuotaImport.Reader Reader(string grant) => new(QuotaImport.Routes.Single(r => r.Grant == grant), _local);

    [TestMethod]
    [DataRow(Claude, "five_hour.remaining", "76.5")]
    [DataRow("antigravity-cli", "gemini-5h.remaining", "25.0")]
    [DataRow("muse-import", "window.used_percent", "23.0")]
    [DataRow(Kimi, "5h.used_percent", "23.0")]
    [DataRow(Weekly, "weekly_opus.remaining", "76.5")]
    [DataRow(Status, "3p-5h.remaining_count", "9007199254740993")]
    [DataRow(Status, "gemini-5h.remaining_count", "0")]
    [DataRow(Balance, "usd.total", Tiny)]
    [DataRow(Balance, "cny.total", "-" + Tiny)]
    public async Task IsolatedImportReachesPipeWidgetAndRetainedManualHistory(string grant, string meter, string value)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 15000);
        var payload = grant switch
        {
            Claude => JsonSerializer.Serialize(new { rate_limits = new { five_hour = new
                { used_percentage = 23.5, resets_at = at.AddHours(1).ToUnixTimeSeconds() } } }),
            "antigravity-cli" => """
                {"version":"1.5.22","status":"SUCCESS","command":{"name":"usage","data":{"groups":[
                    {"buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.25}]}]}}}
                """,
            "muse-import" => JsonSerializer.Serialize(new { usage = new { tier = "redacted", observedAtMs = at.ToUnixTimeMilliseconds(),
                window = new { windowDurationMins = 300, usedPercent = 23, resetsAtMs = at.AddHours(1).ToUnixTimeMilliseconds() },
                weekly = new { usedPercent = 102, resetsAtMs = at.AddDays(2).ToUnixTimeMilliseconds() } } }),
            Weekly => JsonSerializer.Serialize(new { limits = new[]
            {
                new { kind = "weekly_scoped", model = "Opus", percent = 23.5, resets_at = Time(at.AddDays(1)) }
            } }),
            Status => """
                {"product":"antigravity","version":"1.5.30","quota":{
                 "3p-5h":{"remaining_amount":9007199254740993},"gemini-5h":{"remaining_amount":0}}}
                """,
            Balance => JsonSerializer.Serialize(new { balance_infos = new[]
            {
                new { currency = "USD", total_balance = Tiny }, new { currency = "CNY", total_balance = "-" + Tiny }
            } }),
            _ => KimiPayload
        };
        var unexpected = payload.Insert(1, "\"account\":\"private-canary\",");
        Run(grant, Time(at), unexpected, at, expected: 2);
        var preview = Run(grant, Time(at), payload, at);
        Assert.IsFalse(preview.Contains("epoch", StringComparison.Ordinal));
        Assert.IsFalse(Directory.Exists(Home));
        Directory.CreateDirectory(Home);
        Run(grant, "--commit", preview, at);
        Assert.IsTrue(Reader(grant).Read(at.AddMinutes(15)).All(row =>
            row.State == MetricState.Unavailable && row.Value is null && row.ErrorCode == "import_expired"));
        Assert.AreEqual(SourcePolicyState.Missing, SourcePermissions.Load(_local).State);

        var policy = SourcePermissions.Load(_local).Save([grant, "history"]);
        using var import = JsonDocument.Parse(File.ReadAllBytes(PathFor(grant)));
        var epoch = import.RootElement.GetProperty("epoch").GetString()!;
        var group = grant == Balance ? "balance" : "quota";
        var id = new MetricId($"ai.{grant}.{group}.{meter}");
        var unit = grant switch { Balance => meter == "usd.total" ? "USD" : "CNY", Status => null, _ => "%" };
        TimeSpan? duration = grant switch { Balance => null, Weekly => TimeSpan.FromDays(7), _ => TimeSpan.FromHours(5) };
        var database = Path.Combine(_local, "synthetic.db");
        var name = $"cerith-import-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var server = new NamedPipeMetricServer(name, bus, registry).RunAsync(stop.Token);
        var configured = TelemetryService.Program.CreateSources(registry, bus, null, stop, _local);
        var sources = configured with
        {
            Ai = configured.Ai.ToDictionary(p => p.Key, p => p.Key == grant ? p.Value :
                new Func<Task>(() => throw new AssertFailedException())),
            History = () => HistoryStore.OpenWriter(database, registry),
            Hardware = () => throw new AssertFailedException(),
            Gaming = () => throw new AssertFailedException(),
            Server = () => server
        };
        await using var client = new NamedPipeMetricClient(name);
        await client.ConnectAsync(id, stop.Token);
        var service = TelemetryService.Program.RunSourcesAsync(sources, policy, registry, bus, stop);
        var route = QuotaImport.Routes.Single(r => r.Grant == grant);
        try
        {
            await using var frames = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            Assert.IsTrue(await frames.MoveNextAsync());
            var sample = frames.Current;
            Assert.IsNull(sample.Scope);
            Assert.AreEqual(route.Source, sample.Source);
            Assert.AreEqual(duration, sample.WindowDuration);
            Assert.AreEqual(at, sample.ObservedAt);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(MetricConfidence.Unknown, sample.Confidence);
            Assert.IsNotNull(client.Descriptor);
            var view = MetricPresentation.Create(new(id, "0.0"), client.Descriptor, sample);
            Assert.AreEqual(unit, client.Descriptor.Unit);
            Assert.AreEqual(unit is null ? value : value + " " + unit, view.ValueText);
            StringAssert.Contains(view.StateText, "Import");
            StringAssert.Contains(view.StateText, "Stale");
            Assert.AreEqual("Unverified", view.ConfidenceText);
            Assert.IsFalse(service.IsCompleted);
            Assert.IsTrue(registry.GetSnapshot().All(d => d.Id.Value.StartsWith("cerith.history.", StringComparison.Ordinal)
                || d.Id.Value.StartsWith($"ai.{grant}.{group}.", StringComparison.Ordinal)));
        }
        finally
        {
            await stop.CancelAsync();
            await service.WaitAsync(TimeSpan.FromSeconds(10));
        }

        using var store = HistoryStore.OpenReader(database);
        var metric = store.ReadCatalog(numericOnly: true).Single(m => m.MetricId == id);
        Assert.AreEqual(route.Source, metric.Source);
        var from = at.AddMinutes(-1);
        var to = at.AddMinutes(1);
        Assert.AreEqual(0, store.ReadSeries(id, from, to, metric.SeriesId).Points.Count);
        var report = ImportedHistory.Describe(store, metric, from, to);
        StringAssert.Contains(report, "Manual import");
        StringAssert.Contains(report, "Unverified");
        Assert.AreEqual(unit, metric.Unit);
        Assert.AreEqual(duration, metric.WindowDuration);
        var reading = grant == Kimi ? "23.00" : value.EndsWith(".0", StringComparison.Ordinal) ? value[..^2] : value;
        StringAssert.Contains(report, "UTC · " + (unit is null ? reading : reading + " " + unit));
        Assert.IsFalse(report.Contains(epoch, StringComparison.Ordinal));
        using var raw = new SqliteHandle(database, true, 500);
        Assert.AreEqual(5L, raw.ScalarInt64("PRAGMA user_version"));
        using var query = raw.Prepare("SELECT source,scope,unit FROM metric WHERE id=?1");
        query.Bind(1, metric.SeriesId);
        Assert.IsTrue(query.Step());
        Assert.IsTrue(Guid.TryParseExact(query.Text(0), "N", out _)); // prior v5 writer's opaque source rule
        Assert.IsTrue(Guid.TryParseExact(query.Text(1), "N", out _));
        Assert.AreNotEqual(epoch, query.Text(1));
        if (grant == Balance)
        {
            Assert.IsTrue(Guid.TryParseExact(query.Text(2), "N", out _)); // prior v5 readers reject raw currency labels
            Assert.IsFalse(report.Contains(query.Text(2)!, StringComparison.Ordinal));
        }
        Assert.IsNull(ManualQuota.PublicName("ai.codex.quota.primary.remaining", query.Text(0)!));
        Assert.IsNull(ManualQuota.PublicName(id.Value + ".private-canary", query.Text(0)!));
        Assert.IsFalse(ManualQuota.Matches(id, query.Text(0)));
        Assert.IsFalse(report.Contains(query.Text(0)!, StringComparison.Ordinal));
        Assert.IsFalse(report.Contains(query.Text(1)!, StringComparison.Ordinal));
        Assert.IsFalse(ManualQuota.Matches(id, "Codex.Usage.ReadOnly.v1"));
    }

    [TestMethod]
    [DataRow("ai.deepseek-balance-import.balance.usd.total", "DeepSeek.Balance.Import.v1", "CNY")]
    [DataRow("ai.deepseek-balance-import.balance.eur.total", "DeepSeek.Balance.Import.v1", "USD")]
    [DataRow("ai.deepseek-balance-import.balance.usd.total", "private-canary", "USD")]
    [DataRow("ai.codex.quota.primary.remaining", "DeepSeek.Balance.Import.v1", "USD")]
    public void CurrencyIsNotPublicForOtherIdsSourcesOrMismatchedUnits(string name, string source, string unit)
    {
        var registry = new MetricRegistry();
        var id = new MetricId(name);
        Assert.IsTrue(registry.TryRegister(new(id, "Test", "balance", MetricValueKind.Decimal, unit: unit)));
        using var store = HistoryStore.OpenWriter(Path.Combine(_local, "currency.db"), registry);
        var point = new MetricSnapshot(id, MetricValue.From(1m), Observed, MetricState.Stale, MetricConfidence.Unknown, source)
            { Scope = new() };
        Assert.AreEqual(1, store.Append([point]).Written);
        Assert.IsNull(store.ReadCatalog().Single().Unit);
    }

    [TestMethod]
    public void OpeningHistoryNeverAutoSelectsAPrivateAmount()
    {
        var money = new HistoryMetric(1, new("ai.deepseek-balance-import.balance.usd.total"),
            MetricValueKind.Decimal, "DeepSeek.Balance.Import.v1", "USD", null, false);
        var other = money with { MetricId = new("ram.used") };
        var cpu = money with { MetricId = new("cpu.total.usage") };
        Assert.AreEqual(-1, ImportedHistory.DefaultSeriesIndex([]));
        Assert.AreEqual(-1, ImportedHistory.DefaultSeriesIndex([money, money with { Source = null, IsLegacy = true }]));
        Assert.AreEqual(1, ImportedHistory.DefaultSeriesIndex([money, other]));
        Assert.AreEqual(2, ImportedHistory.DefaultSeriesIndex([money, other, cpu]));
    }

    [TestMethod]
    [DataRow("0.001", "99.999")]
    [DataRow("99.999", "0.001")]
    public void RoundedPercentagesDoNotBecomeFalseEndpoints(string used, string remaining)
    {
        var input = """{"rate_limits":{"five_hour":{"used_percentage":""" + used + ""","resets_at":1797168600}}}""";
        Directory.CreateDirectory(Home);
        Run(Claude, "--commit", Run(Claude, Time(Observed), input, Observed), Observed);
        var sample = Reader(Claude).Read(Observed).Single(x => x.MetricId.Value.EndsWith("five_hour.remaining", StringComparison.Ordinal));
        var descriptor = QuotaImport.Routes.Single(r => r.Grant == Claude).Descriptors.Single(d => d.Id == sample.MetricId);
        Assert.AreEqual(remaining + " %", MetricPresentation.Create(new(sample.MetricId, "0.0"), descriptor, sample).ValueText);
    }

    [TestMethod]
    public void PreviewOrCommitCannotForwardRawInputsOrCollectWithoutPermission()
    {
        foreach (var sample in new[] {
            """{"cwd":"private-canary","rate_limits":{}}""",
            KimiPayload.Replace("0.23", "0.23,\"usedRatio\":0.8"),
            KimiPayload.Replace("0.23", "0.23,\"email\":\"private-canary\""),
            new string(' ', QuotaImportFile.MaximumSize) + KimiPayload })
            Run(Kimi, Time(Observed), sample, Observed, 2);
        foreach (var time in new[] { "2026-12-13T11:00:00+00:00", "2026-12-13T11:00:00.Z", "2026-12-13T11:00Z",
            "2026-12-13T11:00:01Z", "2026-12-13T10:45:00Z", "2026-12-12T24:00:00Z" })
            Run(Kimi, time, KimiPayload, Observed, 2);
        Run("../other", Time(Observed), KimiPayload, Observed, 2);
        var preview = Run(Kimi, Time(Observed), KimiPayload, Observed);
        Run(Claude, "--commit", preview, Observed, 2);
        Run(Kimi, "--commit", preview.Replace("\"schema\":1", "\"schema\":1,\"epoch\":\"private-canary\""), Observed, 2);
        Run(Kimi, "--commit", preview, Observed.AddMinutes(15), 2);
        Assert.IsFalse(Directory.Exists(Home));
    }

    [TestMethod]
    public void MissingMalformedUntrustedAndExpiredFilesClearEveryPreviousValue()
    {
        var reader = Reader(Kimi);
        void Absent(string code, int minutes = 0) => Assert.IsTrue(reader.Read(Observed.AddMinutes(minutes))
            .All(p => p.Value is null && p.ErrorCode == code && p.Confidence == MetricConfidence.Unknown));
        Absent("import_missing");
        Directory.CreateDirectory(Home);
        var preview = Run(Kimi, Time(Observed), KimiPayload, Observed);
        Run(Kimi, "--commit", preview, Observed);
        var path = PathFor(Kimi);
        var original = File.ReadAllText(path);
        var first = reader.Read(Observed).Single(p => p.Value.HasValue);
        Assert.AreSame(first.Scope, reader.Read(Observed.AddMinutes(14)).Single(p => p.Value.HasValue).Scope);
        Absent("import_expired", 15);
        Absent("import_invalid", -1);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) Absent("import_unreadable");
        foreach (var text in new[] { original.Replace(Kimi, Claude), original.Replace("\"schema\":1", "\"schema\":2"),
            original.Replace("\"epoch\":", "\"epoch\":\"canary\",\"epoch\":"),
            original.Replace("\"epoch\":", "\"account\":"), "{", new string('x', 262145) })
        {
            File.WriteAllText(path, text);
            Absent("import_invalid");
            Run(Kimi, "--commit", preview, Observed, 2);
            Assert.AreEqual(text, File.ReadAllText(path));
        }
        File.WriteAllText(path, original);
        Run(Kimi, "--commit", preview, Observed, 2);
        Assert.AreEqual(original, File.ReadAllText(path));
        var later = Observed.AddSeconds(1);
        Run(Kimi, "--commit", Run(Kimi, Time(later), KimiPayload, later), later);
        Assert.AreNotSame(first.Scope, reader.Read(later).Single(p => p.Value.HasValue).Scope);
        Assert.AreEqual(1, Directory.GetFiles(Imports).Length);
        File.Delete(path);
        Absent("import_missing");
    }

    [TestMethod]
    public async Task InvalidNeighborAndMissingMeterDoNotBlockValidImportsOrOtherSources()
    {
        var now = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(Home);
        Run(Kimi, "--commit", Run(Kimi, Time(now), KimiPayload, now), now);
        File.WriteAllText(PathFor(Claude), """{"account":"secret-canary"}""");
        using var bus = new MetricBus(1);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var registry = new MetricRegistry();
        var rows = new System.Collections.Concurrent.ConcurrentQueue<MetricSnapshot>();
        using var tap = bus.Tap(rows.Enqueue);
        var sources = TelemetryService.Program.CreateSources(registry, bus, null, stop, _local);
        var workers = Task.WhenAll(sources.Ai[Claude](), sources.Ai[Kimi]());
        try
        {
            Assert.IsFalse(workers.IsCompleted);
            Assert.IsTrue(rows.Any(s => s.State == MetricState.Error && s.ErrorCode == "import_invalid"));
            Assert.IsTrue(rows.Any(s => s.MetricId.Value == "ai.kimi-snapshot.quota.5h.used_percent" && s.Value.HasValue));
            Assert.IsTrue(rows.Any(s => s.MetricId.Value == "ai.kimi-snapshot.quota.7d.used_percent" &&
                s.State == MetricState.Unavailable && s.ErrorCode == "import_missing_meter"));
            Assert.IsFalse(rows.Any(s => s.Source?.Contains("canary", StringComparison.Ordinal) == true));
        }
        finally
        {
            await stop.CancelAsync();
            try { await workers.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    [TestMethod]
    public void CompetingPublicationCannotSlipBetweenValidationAndReplace()
    {
        Directory.CreateDirectory(Imports);
        File.WriteAllText(PathFor(Kimi), "first");
        using var a = new QuotaImportFile(_local, Kimi);
        using var b = new QuotaImportFile(_local, Kimi);
        using var other = new QuotaImportFile(_local, Claude);
        a.Publish("second"u8.ToArray(), previous =>
        {
            Assert.AreEqual("first", Encoding.UTF8.GetString(previous));
            Assert.ThrowsExactly<IOException>(() => b.Publish("third"u8.ToArray(), _ => Assert.Fail()));
            other.Publish("other"u8.ToArray(), _ => Assert.Fail());
        });
        Assert.AreEqual("second", File.ReadAllText(PathFor(Kimi)));
        b.Publish("third"u8.ToArray(), previous => Assert.AreEqual("second", Encoding.UTF8.GetString(previous)));
        Assert.AreEqual("third", File.ReadAllText(PathFor(Kimi)));
        Assert.AreEqual("other", File.ReadAllText(PathFor(Claude)));
        Assert.AreEqual(2, Directory.GetFiles(Imports).Length);
    }

    [TestMethod]
    public void ChangedDestinationAndUnrelatedLockArePreserved()
    {
        Directory.CreateDirectory(Imports);
        var path = PathFor(Kimi);
        File.WriteAllText(path, "old");
        using var a = new QuotaImportFile(_local, Kimi);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            a.Publish("replace"u8.ToArray(), _ => File.WriteAllText(path, "new")));
        Assert.AreEqual("new", File.ReadAllText(path));
        Assert.AreEqual(1, Directory.GetFiles(Imports).Length);
        // A path-based move conflicts with the directory pin. Recreate the disposable file
        // with identical bytes to exercise the identity recheck, not the content check.
        Assert.ThrowsExactly<InvalidDataException>(() =>
            a.Publish("replace"u8.ToArray(), _ =>
            {
                File.Delete(path);
                File.WriteAllText(path, "new");
            }));
        Assert.AreEqual("new", File.ReadAllText(path));
        File.WriteAllText(path + ".lock", "canary");
        Assert.ThrowsExactly<IOException>(() => a.Publish("replace"u8.ToArray(), _ => Assert.Fail()));
        Assert.AreEqual("canary", File.ReadAllText(path + ".lock"));
        Assert.AreEqual("new", File.ReadAllText(path));
        Assert.AreEqual(2, Directory.GetFiles(Imports).Length);
    }

    [TestMethod]
    public void HardLinkedFileCannotBeReadOrReplaced()
    {
        Directory.CreateDirectory(Imports);
        var other = Path.Combine(_local, "synthetic.json");
        File.WriteAllText(other, KimiPayload);
        Assert.IsTrue(CreateHardLinkW(PathFor(Kimi), other, IntPtr.Zero));
        Assert.ThrowsExactly<InvalidDataException>(() =>
        {
            using var file = new QuotaImportFile(_local, Kimi);
            _ = file.Read();
        });
        Run(Kimi, "--commit", Run(Kimi, Time(Observed), KimiPayload, Observed), Observed, 2);
        Assert.AreEqual(KimiPayload, File.ReadAllText(other));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string file, string existing, IntPtr security);
}
