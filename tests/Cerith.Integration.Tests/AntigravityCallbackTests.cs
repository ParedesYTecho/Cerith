#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class AntigravityCallbackTests
{
    private static readonly StatusLineRelay Route = StatusLineRelay.Antigravity;
    private static readonly DateTimeOffset At = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private static readonly MetricId Count = new("ai.antigravity-callback.quota.3p-5h.remaining_count");
    private static readonly MetricId Weekly = new("ai.antigravity-callback.quota.gemini-weekly.remaining");
    private const string Event = """
        {"product":"antigravity","version":"1.5.30","agent_state":"working","email":"private-canary",
         "quota":{"3p-5h":{"remaining_amount":9007199254740993},"gemini-weekly":{"remaining_fraction":0.25}}}
        """;

    [TestMethod]
    public async Task PrecisionStateReplacesOldNumberAndSurvivesCallbackWithdrawal()
    {
        var clock = new Clock();
        var receipts = new StatusLineRelay.Receipts(Route, clock);
        var exact = """{"gemini-weekly":{"remaining_fraction":0.25},"3p-5h":{"remaining_amount":0}}"""u8.ToArray();
        var precise = """{"gemini-weekly":{"remaining_fraction":0.1234567890123456789,"reset_time":"2026-12-17T00:00:00Z"},"3p-5h":{"remaining_amount":0}}"""u8.ToArray();
        receipts.Receive(exact, At);
        Assert.AreEqual(25d, receipts.Read(At).Single(s => s.MetricId == Weekly).Value!.Value.AsDouble());

        receipts.Receive(precise, At.AddSeconds(1));
        var current = receipts.Read(At.AddSeconds(1)).ToDictionary(s => s.MetricId);
        var missing = current[Weekly];
        Assert.AreEqual(MetricState.Unavailable, missing.State);
        Assert.IsNull(missing.Value);
        Assert.AreEqual("precision_unrepresentable", missing.ErrorCode);
        Assert.AreEqual(0L, current[Count].Value!.Value.AsInt64());
        Assert.AreEqual(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero),
            current[new MetricId("ai.antigravity-callback.quota.gemini-weekly.reset")].Value!.Value.AsDateTimeOffset());

        using var wire = new MemoryStream();
        await MetricIpcProtocol.WriteSnapshotAsync(wire, missing, Route.Descriptors.Single(d => d.Id == Weekly));
        wire.Position = 0;
        var (decoded, metadata) = await MetricIpcProtocol.ReadSnapshotFrameAsync(wire);
        Assert.IsNull(decoded.Value);
        Assert.AreEqual("precision_unrepresentable", decoded.ErrorCode);
        Assert.AreEqual(MetricValueKind.Double, metadata!.ValueKind);

        receipts.Receive("{}"u8.ToArray(), At.AddSeconds(2));
        receipts.Receive(precise, At.AddSeconds(3));
        Assert.AreEqual("callback_waiting", receipts.Read(At.AddSeconds(3)).Single(s => s.MetricId == Weekly).ErrorCode);
        var zero = """{"gemini-weekly":{"remaining_fraction":0},"3p-5h":{"remaining_amount":0}}"""u8.ToArray();
        receipts.Receive(zero, At.AddSeconds(4));
        Assert.AreEqual(0d, receipts.Read(At.AddSeconds(4)).Single(s => s.MetricId == Weekly).Value!.Value.AsDouble());
        receipts.Receive(precise, At.AddSeconds(5));
        Assert.AreEqual("precision_unrepresentable", receipts.Read(At.AddSeconds(5)).Single(s => s.MetricId == Weekly).ErrorCode);
    }

    [TestMethod]
    public void PrecisionGapDoesNotSplitTheHistorySeriesOrWriteAFalseZero()
    {
        var registry = new MetricRegistry();
        Assert.IsTrue(registry.TryRegister(Route.Descriptors.Single(d => d.Id == Weekly)));
        using var store = HistoryStore.OpenWriter(Path.Combine(_local, "precision.db"), registry);
        var scope = new MetricScope();
        string[] fractions = ["0.25", "0.1234567890123456789", "0"];
        for (int i = 0; i < fractions.Length; i++)
        {
            using var frame = System.Text.Json.JsonDocument.Parse(
                $$$"""{"gemini-weekly":{"remaining_fraction":{{{fractions[i]}}}}}""");
            var instant = At.AddSeconds(i);
            var row = Route.Project(frame.RootElement, instant, instant, scope).Single(r => r.MetricId == Weekly);
            Assert.AreEqual(1, store.Append([row]).Written);
        }

        var series = store.ReadCatalog().Single();
        Assert.AreEqual(Weekly, series.MetricId);
        Assert.AreEqual(MetricValueKind.Double, series.Kind);
        var history = store.ReadRaw(Weekly, At, At.AddMinutes(1), seriesId: series.SeriesId);
        Assert.AreEqual(3, history.Count);
        Assert.AreEqual(25d, history[0].Value!.Value.AsDouble());
        Assert.AreEqual(MetricState.Unavailable, history[1].State);
        Assert.IsNull(history[1].Value);
        Assert.AreEqual(0d, history[2].Value!.Value.AsDouble());
    }

    [TestMethod]
    [DataRow("antigravity-cli")]
    [DataRow("antigravity-statusline")]
    public void OptionalImportKeepsPrecisionStatusAndSiblingReset(string grant)
    {
        const string bucket = """{"remaining_fraction":0.1234567890123456789,"reset_time":"2026-12-17T00:00:00Z"}""";
        var payload = grant == "antigravity-cli"
            ? """{"version":"1.5.29","status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"buckets":[{"id":"gemini-5h","window":"5h","remaining_fraction":0.1234567890123456789,"reset_time":"2026-12-17T00:00:00Z"}]}]}}}"""
            : """{"product":"antigravity","version":"1.5.30","quota":{"gemini-5h":""" + bucket + "}}";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(payload));
        using var preview = new StringWriter();
        Assert.AreEqual(0, QuotaImport.Command(["--import", grant, "2026-12-13T11:00:00Z"], input, preview, _local, At));
        Directory.CreateDirectory(Path.Combine(_local, "Cerith"));
        using var commit = new MemoryStream(Encoding.UTF8.GetBytes(preview.ToString()));
        Assert.AreEqual(0, QuotaImport.Command(["--import", grant, "--commit"], commit, TextWriter.Null, _local, At));
        var reader = new QuotaImport.Reader(QuotaImport.Routes.Single(r => r.Grant == grant), _local);
        var rows = reader.Read(At);
        var left = rows.Single(s => s.MetricId.Value.EndsWith("gemini-5h.remaining", StringComparison.Ordinal));
        Assert.AreEqual(MetricState.Unavailable, left.State);
        Assert.AreEqual("precision_unrepresentable", left.ErrorCode);
        Assert.IsNull(left.Value);
        var reset = rows.Single(s => s.MetricId.Value.EndsWith("gemini-5h.reset", StringComparison.Ordinal));
        Assert.AreEqual(MetricState.Stale, reset.State);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero), reset.Value!.Value.AsDateTimeOffset());
    }

    [TestMethod]
    public void PreviewWaitsForActualGroupsAndWithdrawsThemWithoutInventingPercentages()
    {
        var page = QuotaPreset.Added([], [Route.Grant]).Single();
        var descriptors = Route.Descriptors.ToDictionary(d => d.Id.Value);
        var clock = new Clock();
        var receipts = new StatusLineRelay.Receipts(Route, clock);
        var readings = receipts.Read(At).ToDictionary(s => s.MetricId.Value);
        MetricDescriptor Descriptor(int i) => descriptors[page.Composition.Rows[i].Id];
        MetricSnapshot Snapshot(int i) => readings[page.Composition.Rows[i].Id];
        AntigravityPreview Show() => AntigravityPreview.From(page, Descriptor, Snapshot);
        var pending = AntigravityPreview.From(page, Descriptor, _ => null);
        Assert.IsEmpty(pending.Rows);
        Assert.AreEqual(AntigravityPreview.Waiting, pending.Notice);
        Assert.IsEmpty(Show().Rows); // callback_waiting with all descriptors present

        receipts.Receive("""{"3p-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0.25,"reset_time":"2026-12-17T00:00:00Z"}}"""u8.ToArray(), At);
        readings = receipts.Read(At).ToDictionary(s => s.MetricId.Value);
        var shown = Show();
        CollectionAssert.AreEquivalent(new[] { Weekly.Value, Count.Value, "ai.antigravity-callback.quota.gemini-weekly.reset" },
            shown.Rows.Select(i => page.Composition.Rows[i].Id).ToArray());
        Assert.IsNull(shown.Notice);
        Assert.AreEqual(0L, readings[Count.Value].Value!.Value.AsInt64());
        Assert.AreEqual(MetricState.Stale, readings[Weekly.Value].State);

        var withdrawn = new MetricSnapshot(Weekly, null, At, MetricState.Unavailable, MetricConfidence.Unknown,
            Route.Source, "callback_revoked");
        var transition = AntigravityPreview.From(page, Descriptor, i =>
            page.Composition.Rows[i].Id == Weekly.Value ? withdrawn : Snapshot(i));
        Assert.IsEmpty(transition.Rows); // count and reset pipes have not caught up yet
        StringAssert.Contains(transition.Notice!, "disabled");

        clock.Elapsed = TimeSpan.FromMinutes(15);
        readings = receipts.Read(At.AddMinutes(15)).ToDictionary(s => s.MetricId.Value);
        Assert.IsEmpty(Show().Rows);
        StringAssert.Contains(Show().Notice!, "expired");
        receipts.Receive("not JSON"u8.ToArray(), At.AddMinutes(16));
        readings = receipts.Read(At.AddMinutes(16)).ToDictionary(s => s.MetricId.Value);
        Assert.IsEmpty(Show().Rows);
        StringAssert.Contains(Show().Notice!, "invalid");
        readings = receipts.Revoke(At.AddMinutes(17)).ToDictionary(s => s.MetricId.Value);
        Assert.IsEmpty(Show().Rows);
        StringAssert.Contains(Show().Notice!, "disabled");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExpiryOnlyHidesOlderRowsOfItsOwnWindowWhenPipesAdvanceSeparately(bool resetFirst)
    {
        const string reset = "ai.antigravity-callback.quota.gemini-weekly.reset";
        var page = QuotaPreset.Added([], [Route.Grant]).Single();
        var descriptors = Route.Descriptors.ToDictionary(d => d.Id.Value);
        var clock = new Clock();
        var receipts = new StatusLineRelay.Receipts(Route, clock);
        var boundary = At.AddMinutes(2);
        receipts.Receive("""{"3p-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0.25,"reset_time":"2026-12-13T11:02:00Z"}}"""u8.ToArray(), At);
        var readings = receipts.Read(At).ToDictionary(s => s.MetricId.Value);
        AntigravityPreview Show() => AntigravityPreview.From(page, i => descriptors[page.Composition.Rows[i].Id],
            i => readings[page.Composition.Rows[i].Id]);
        string[] IDs(AntigravityPreview preview) => preview.Rows.Select(i => page.Composition.Rows[i].Id).ToArray();
        CollectionAssert.AreEquivalent(new[] { Weekly.Value, reset, Count.Value }, IDs(Show()));

        clock.Elapsed = TimeSpan.FromMinutes(2);
        var expiredId = resetFirst ? reset : Weekly.Value;
        var delayedId = resetFirst ? Weekly.Value : reset;
        readings[expiredId] = receipts.Read(boundary).Single(s => s.MetricId.Value == expiredId);
        Assert.AreEqual("callback_expired", readings[expiredId].ErrorCode);
        CollectionAssert.AreEqual(new[] { Count.Value }, IDs(Show()));
        Assert.AreEqual(0L, readings[Count.Value].Value!.Value.AsInt64());
        StringAssert.Contains(Show().Notice!, "expired");

        using var raw = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"product":"antigravity","version":"1.5.30","agent_state":"working","email":"private-canary",
             "quota":{"3p-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0,"reset_time":"2026-12-16T00:00:00Z"}}}
            """));
        var recovery = Route.ReadFrame(raw);
        Assert.IsFalse(Encoding.UTF8.GetString(recovery).Contains("private-canary", StringComparison.Ordinal));
        receipts.Receive(recovery, boundary);
        readings[delayedId] = receipts.Read(boundary).Single(s => s.MetricId.Value == delayedId);
        Assert.AreEqual(boundary, readings[delayedId].ObservedAt);
        CollectionAssert.AreEqual(new[] { Count.Value }, IDs(Show()), "An equal timestamp does not prove a later receipt.");

        var newer = boundary.AddSeconds(1);
        clock.Elapsed += TimeSpan.FromSeconds(1);
        receipts.Receive("""{"3p-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0,"reset_time":"2026-12-17T00:00:00Z"}}"""u8.ToArray(), newer);
        var restored = receipts.Read(newer).ToDictionary(s => s.MetricId.Value);
        readings[delayedId] = restored[delayedId];
        CollectionAssert.AreEquivalent(new[] { delayedId, Count.Value }, IDs(Show()));
        Assert.IsNull(Show().Notice);
        readings = restored;
        CollectionAssert.AreEquivalent(new[] { Weekly.Value, reset, Count.Value }, IDs(Show()));
        Assert.AreEqual(0d, readings[Weekly.Value].Value!.Value.AsDouble());
    }

    private string _local = "";

    [TestInitialize]
    public void Start() => _local = Directory.CreateTempSubdirectory("cerith-agy-callback-").FullName;

    [TestCleanup]
    public void Finish() => Directory.Delete(_local, true);

    [TestMethod]
    public async Task LegacyImportsAndClaudeDoNotEnableAnAntigravityCallback()
    {
        Assert.IsTrue(ManualQuota.IsCallbackGrant(Route.Grant));
        Assert.IsFalse(ManualQuota.IsGrant(Route.Grant));
        Assert.IsFalse(QuotaImport.Routes.Any(r => r.Grant == Route.Grant));
        Assert.IsFalse(ManualQuota.IsCallback(Count, StatusLineRelay.Claude.Source));
        Assert.IsFalse(ManualQuota.IsCallback(Count, "Antigravity.StatusLine.Import.v1"));
        Assert.IsFalse(ManualQuota.IsCallback(new("ai.antigravity-statusline.quota.3p-5h.remaining_count"), Route.Source));
        Assert.IsFalse(ManualQuota.IsCallback(new("ai.antigravity-callback.quota.other.remaining"), Route.Source));
        SourcePermissions.Load(_local).Save(["antigravity", "antigravity-cli", "antigravity-statusline", "claude-callback"]);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Event));
        Assert.AreEqual(2, await StatusLineRelay.CommandAsync(["--statusline", Route.Grant], input, _local));
        Assert.AreEqual(0L, input.Position);
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        await Route.RunAsync(registry, bus, _local, CancellationToken.None, Guid.NewGuid().ToString("N"))
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.AreEqual(0, registry.Count);
    }

    [TestMethod]
    public void OnlyAnExplicitAntigravityGrantWithNoServiceCanSkipWithoutReading()
    {
        var policy = SourcePermissions.Load(_local).Save([Route.Grant, StatusLineRelay.Claude.Grant]);
        Assert.AreEqual(0, Route.Preflight(policy, _ => false, () => false));
        Assert.AreEqual(2, Route.Preflight(policy, _ => false, () => true));
        Assert.AreEqual(2, StatusLineRelay.Claude.Preflight(policy, _ => false, () => false));
        Assert.IsNull(Route.Preflight(policy, _ => true, () => throw new InvalidOperationException()));
        var revoked = policy.Save([]);
        Assert.AreEqual(2, Route.Preflight(revoked, _ => throw new InvalidOperationException(),
            () => throw new InvalidOperationException()));
    }

    [TestMethod]
    public async Task OfflineSkipDoesNotHideAConnectionFailureAfterPreflight()
    {
        var endpoint = "cerith-agy-missing-" + Guid.NewGuid().ToString("N");
        using var valid = new MemoryStream(Encoding.UTF8.GetBytes(Event));
        Assert.AreEqual(2, await Route.ForwardAsync(valid, endpoint));
        using var invalid = new MemoryStream("not JSON"u8.ToArray());
        Assert.AreEqual(2, await Route.ForwardAsync(invalid, endpoint));
    }

    private sealed class Clock : TimeProvider
    {
        internal TimeSpan Elapsed { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Elapsed.Ticks;
    }

    [TestMethod]
    public void UntouchedPoolReplacesThePriorResetAndRedrawsCannotExtendIt()
    {
        var clock = new Clock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        state.Receive("""{"gemini-weekly":{"remaining_fraction":0.2,"reset_time":"2026-12-17T00:00:00Z"}}"""u8.ToArray(), At);
        Assert.AreEqual(3, state.Read(At).Count(r => r.Value is not null));
        using var input = new MemoryStream("""
            {"product":"antigravity","version":"1.5.30","agent_state":"working",
             "quota":{"gemini-weekly":{"remaining_fraction":1,"reset_time":"1970-01-01T00:00:00Z","reset_in_seconds":0}}}
            """u8.ToArray());
        var frame = Route.ReadFrame(input);
        clock.Elapsed = TimeSpan.FromMinutes(1);
        state.Receive(frame, At.AddMinutes(1));
        var active = state.Read(At.AddMinutes(1)).Where(r => r.Value is not null).ToArray();
        Assert.AreEqual(2, active.Length);
        var remaining = active.Single(r => r.MetricId == Weekly);
        Assert.AreEqual(100d, remaining.Value!.Value.AsDouble());
        Assert.AreEqual(At.AddMinutes(1), remaining.ObservedAt);
        Assert.AreEqual(MetricState.Stale, remaining.State);
        clock.Elapsed = TimeSpan.FromMinutes(15);
        state.Receive(frame, At.AddMinutes(15));
        Assert.AreSame(remaining, state.Read(At.AddMinutes(15)).Single(r => r.MetricId == Weekly));
        clock.Elapsed = TimeSpan.FromMinutes(16);
        state.Receive(frame, At.AddMinutes(16));
        var expired = state.Read(At.AddMinutes(16));
        Assert.IsTrue(expired.All(r => r.Value is null && r.State == MetricState.Unavailable));
        Assert.AreEqual("callback_expired", expired.Single(r => r.MetricId == Weekly).ErrorCode);
    }

    [TestMethod]
    public void FractionAndCountHaveIndependentDeadlinesEvenWithoutAReset()
    {
        var clock = new Clock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        state.Receive("""{"3p-5h":{"remaining_amount":0},"gemini-weekly":{"remaining_fraction":0.25}}"""u8.ToArray(), At);
        var initial = state.Read(At).Single(r => r.MetricId == Count);
        Assert.AreEqual(0L, initial.Value!.Value.AsInt64());
        clock.Elapsed = TimeSpan.FromMinutes(9);
        var change = """{"gemini-weekly":{"remaining_fraction":0.8},"3p-5h":{"remaining_amount":0}}"""u8.ToArray();
        state.Receive(change, At.AddMinutes(9));
        Assert.AreSame(initial, state.Read(At.AddMinutes(9)).Single(r => r.MetricId == Count));
        clock.Elapsed = TimeSpan.FromMinutes(15);
        state.Receive(change, At.AddMinutes(10));
        var latest = state.Read(At.AddMinutes(10));
        Assert.IsNull(latest.Single(r => r.MetricId == Count).Value);
        Assert.AreEqual(80d, latest.Single(r => r.MetricId == Weekly).Value!.Value.AsDouble());
        clock.Elapsed = TimeSpan.FromMinutes(24);
        Assert.IsTrue(state.Read(At.AddMinutes(12)).All(r => r.Value is null));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void WithdrawalAtResetRejectsTheSameRedrawEvenAcrossEmptyFrames(bool publish)
    {
        var clock = new Clock();
        var state = new StatusLineRelay.Receipts(Route, clock);
        var original = """
            {"3p-5h":{"remaining_amount":18},"gemini-weekly":{"remaining_fraction":0.9,"reset_time":"2026-12-13T11:01:00Z"}}
            """u8.ToArray();
        state.Receive(original, At);
        clock.Elapsed = TimeSpan.FromMinutes(1);
        if (publish) Assert.IsNull(state.Read(At.AddMinutes(1)).Single(r => r.MetricId == Weekly).Value);
        state.Receive(original, At.AddMinutes(1));
        clock.Elapsed = TimeSpan.FromSeconds(61);
        var corrected = At.AddSeconds(45);
        state.Receive(original, corrected);
        var one = state.Read(corrected).Single(r => r.Value is not null);
        Assert.AreEqual(Count, one.MetricId);
        Assert.AreEqual(At, one.ObservedAt);
        state.Receive("{}"u8.ToArray(), corrected);
        state.Receive(original, corrected);
        Assert.IsTrue(state.Read(corrected).All(r => r.Value is null));

        var changed = """
            {"3p-5h":{"remaining_amount":17},"gemini-weekly":{"remaining_fraction":0.9,"reset_time":"2026-12-13T11:02:00Z"}}
            """u8.ToArray();
        state.Receive(changed, corrected);
        Assert.AreEqual(4, state.Read(corrected).Count(r => r.Value is not null));
    }

    [TestMethod]
    public void ResetWithdrawsOnlyItsGroupAndAnEmptyEventWithdrawsEverything()
    {
        var state = new StatusLineRelay.Receipts(Route);
        state.Receive("""
            {"3p-5h":{"remaining_amount":18},"gemini-weekly":{"remaining_fraction":0.9,"reset_time":"2026-12-13T11:01:00Z"}}
            """u8.ToArray(), At);
        Assert.AreEqual(4, state.Read(At).Count(r => r.Value is not null));
        var active = state.Read(At.AddMinutes(1)).Single(r => r.Value is not null);
        Assert.AreEqual(Count, active.MetricId);
        Assert.AreEqual(18L, active.Value!.Value.AsInt64());
        state.Receive("{}"u8.ToArray(), At.AddMinutes(1));
        Assert.IsTrue(state.Read(At.AddMinutes(1)).All(r => r.Value is null && r.State == MetricState.Unavailable));
    }

    [TestMethod]
    public async Task LocalEventReachesPipeWidgetAndIsolatedRawHistoryThenWithdrawsOnAuthentication()
    {
        SourcePermissions.Load(_local).Save([Route.Grant, "history"]);
        var endpoint = "cerith-agy-callback-" + Guid.NewGuid().ToString("N");
        var metrics = "cerith-metrics-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(_local, "synthetic.db");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var server = new NamedPipeMetricServer(metrics, bus, registry).RunAsync(stop.Token);
        await using var client = new NamedPipeMetricClient(metrics);
        await client.ConnectAsync(Count, stop.Token);
        var active = Route.RunAsync(registry, bus, _local, stop.Token, endpoint);
        var start = DateTimeOffset.UtcNow;
        try
        {
            Assert.AreEqual(16, registry.Count);
            Assert.IsTrue(registry.GetSnapshot().All(d => ManualQuota.IsCallback(d.Id, Route.Source)));
            using var store = HistoryStore.OpenWriter(path, registry);
            var first = new TaskCompletionSource<MetricSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var tap = bus.Tap(row =>
            {
                if (row.MetricId == Count) first.TrySetResult(row);
            });
            await using var frames = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Event));
            Assert.AreEqual(0, await Route.ForwardAsync(input, endpoint));
            var received = await first.Task.WaitAsync(stop.Token);
            Assert.IsTrue(await frames.MoveNextAsync());
            var sample = frames.Current;
            Assert.IsNull(sample.Scope);
            Assert.AreEqual(Route.Source, sample.Source);
            Assert.AreEqual(TimeSpan.FromHours(5), sample.WindowDuration);
            Assert.AreEqual(MetricState.Stale, sample.State);
            Assert.AreEqual(MetricConfidence.Unknown, sample.Confidence);
            Assert.IsNotNull(client.Descriptor);
            var view = MetricPresentation.Create(new(Count, "0.0"), client.Descriptor, sample);
            Assert.AreEqual("9007199254740993", view.ValueText);
            StringAssert.Contains(view.StateText, "Received");
            Assert.AreEqual("Unverified", view.ConfidenceText);

            Assert.IsNotNull(received.Scope);
            Assert.AreEqual(1, store.Append([received]).Written);
            var metric = store.ReadCatalog(numericOnly: true).Single();
            Assert.AreEqual(Route.Source, metric.Source);
            var to = DateTimeOffset.UtcNow.AddSeconds(1);
            Assert.AreEqual(0, store.ReadSeries(Count, start, to, metric.SeriesId).Points.Count);
            var report = ImportedHistory.Describe(store, metric, start, to);
            StringAssert.Contains(report, "Local receipt times");
            StringAssert.Contains(report, "9007199254740993");
            Assert.IsFalse(report.Contains("private-canary", StringComparison.Ordinal));
            using var revoke = new MemoryStream(Encoding.UTF8.GetBytes(Event.Replace("working", "authenticating", StringComparison.Ordinal)));
            Assert.AreEqual(0, await Route.ForwardAsync(revoke, endpoint));
            Assert.IsTrue(await frames.MoveNextAsync());
            Assert.AreEqual(MetricState.Unavailable, frames.Current.State);
            Assert.IsNull(frames.Current.Value);
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(server, active).WaitAsync(TimeSpan.FromSeconds(4)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(_local, "Cerith", "imports")));
    }
}
