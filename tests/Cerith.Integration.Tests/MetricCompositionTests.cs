#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.TelemetryService.Providers.AI.ArkAgentPlan;
using Cerith.TelemetryService.Providers.AI.GitHubCopilot;
using Cerith.TelemetryService.Providers.AI.Kiro;
using Cerith.TelemetryService.Providers.AI.MistralBilling;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class MetricCompositionTests(TestContext testContext)
{
    [TestMethod]
    public void QuotaPreviewShowsOnlyNewAutomaticGrantsInStableOrder()
    {
        string[] selected = ["codex", "hardware", "history", "claude-callback", "antigravity-callback",
            "antigravity", "claude-statusline", "deepseek-balance-import", "untrusted", "codex"];
        var previews = QuotaPreset.Added(["codex", "zcode"], selected);
        CollectionAssert.AreEqual(new[] { "antigravity-callback", "claude-callback" },
            previews.Select(p => p.Grant).ToArray());
        CollectionAssert.AreEqual(previews.ToArray(), QuotaPreset.Added(["codex"], selected.Reverse()).ToArray());
        Assert.AreEqual(0, QuotaPreset.Added(selected, selected).Length);
        Assert.AreEqual(0, QuotaPreset.Added(selected, ["history"]).Length);
        Assert.AreEqual(0, QuotaPreset.Added([], ["CODEX", "claude", "antigravity-cli", "opencode-activity"]).Length);
    }

    [TestMethod]
    public void IndependentQuotaPagesStayWithinTheLayoutBudgetWithoutExposingPrivateFields()
    {
        var pages = QuotaPreset.Added([], SourcePermissions.Supported);
        Assert.IsTrue(pages.Sum(p => p.Composition.Rows.Length) > 16);
        foreach (var page in pages)
        {
            var rows = page.Composition.Rows;
            Assert.IsTrue(rows.Length is > 0 and <= 12);
            Assert.AreEqual(rows.Length, page.Composition.OverviewRows().Length);
            Assert.IsTrue(rows.All(r => r.Kind == CompositionKind.Text && r.Id.StartsWith("ai.", StringComparison.Ordinal)));
            string[] resets = page.Grant switch
            {
                "codex" => ["ai.codex.quota.primary.reset", "ai.codex.quota.secondary.reset"],
                "claude-callback" => ["ai.claude-callback.quota.five_hour.reset", "ai.claude-callback.quota.seven_day.reset"],
                "antigravity-callback" =>
                    ["ai.antigravity-callback.quota.gemini-5h.reset", "ai.antigravity-callback.quota.gemini-weekly.reset",
                     "ai.antigravity-callback.quota.3p-5h.reset", "ai.antigravity-callback.quota.3p-weekly.reset"],
                "ark-agent-plan" => ["ai.ark.agent_plan.5h.reset", "ai.ark.agent_plan.daily.reset",
                    "ai.ark.agent_plan.weekly.reset", "ai.ark.agent_plan.monthly.reset"],
                "ark-coding-plan" => ["ai.ark-coding-plan.quota.session.reset", "ai.ark-coding-plan.quota.weekly.reset",
                    "ai.ark-coding-plan.quota.monthly.reset"],
                "command-code" => ["ai.commandcode.quota.5h.reset", "ai.commandcode.quota.weekly.reset"],
                "cursor" => ["ai.cursor.quota.grok_bot.period.reset"],
                "github-copilot" => ["ai.github_copilot.quota.account.reset_at", "ai.github_copilot.quota.chat.reset_at",
                    "ai.github_copilot.quota.completions.reset_at", "ai.github_copilot.quota.premium_interactions.reset_at"],
                "kiro" => ["ai.kiro.credits.included.reset"],
                "mistral-billing" => ["ai.mistral.billing.api.reset", "ai.mistral.billing.vibe.reset"],
                "opencode-go" => ["ai.opencode-go.quota.rolling.reset", "ai.opencode-go.quota.weekly.reset",
                    "ai.opencode-go.quota.monthly.reset"],
                "zcode" => ["ai.zcode.coding_plan.five_hour.reset_at", "ai.zcode.coding_plan.weekly.reset_at",
                    "ai.zcode.coding_plan.tools.reset_at"],
                _ => []
            };
            CollectionAssert.AreEqual(resets, rows.TakeLast(resets.Length).Select(r => r.Id).ToArray());
            Assert.IsTrue(rows.SkipLast(resets.Length).All(r => r.Id.Split('.').Last() is
                "remaining" or "remaining_count" or "remaining_percent" or "percent_remaining" or "used" or "used_percent"));
        }
        var codex = pages.Single(p => p.Grant == "codex");
        CollectionAssert.AreEqual(new[] { "ai.codex.quota.primary.remaining", "ai.codex.quota.secondary.remaining" },
            codex.Composition.Rows.SkipLast(2).Select(r => r.Id).ToArray());
        var desktop = pages.Single(p => p.Grant == ClaudeDesktopUsage.Grant);
        CollectionAssert.AreEqual(new[] { ClaudeDesktopUsage.FiveHour.Value, ClaudeDesktopUsage.SevenDay.Value },
            desktop.Composition.Rows.Select(r => r.Id).ToArray());
        foreach (var page in pages.Where(p => ManualQuota.IsCallbackGrant(p.Grant)))
        {
            var route = page.Grant == "claude-callback"
                ? TelemetryService.StatusLineRelay.Claude : TelemetryService.StatusLineRelay.Antigravity;
            CollectionAssert.AreEquivalent(route.Descriptors.Where(d => d.SemanticType is "quota_remaining" or "quota_remaining_count" or "timestamp")
                .Select(d => d.Id.Value).ToArray(), page.Composition.Rows.Select(r => r.Id).ToArray());
        }
    }

    [TestMethod]
    public void WindowResetsRequireTheirOwnGrantDescriptorAndValue()
    {
        var registry = new MetricRegistry();
        using var bus = new MetricBus(1);
        // Register production descriptors without polling, looking up CLIs or opening any accounts.
        using var ark = new ArkAgentPlanProvider(registry, bus);
        using var coding = new ArkCodingPlanQuotaProvider(registry, bus,
            new ArkCodingPlanQuotaAcquirer(null, ".", _ => null, (_, _, _, _) => throw new InvalidOperationException(),
                new byte[32]), TimeProvider.System);
        using var codex = new CodexQuotaProvider(registry, bus);
        using var command = new CommandCodeQuotaProvider(registry, bus);
        using var cursor = new CursorQuotaProvider(registry, bus);
        using var copilot = new CopilotQuotaProvider(registry, bus);
        using var kiro = new KiroQuotaProvider(registry, bus);
        using var mistral = new MistralBillingProvider(registry, bus, () => throw new AssertFailedException(),
            new NoBillingNetwork(), TimeProvider.System);
        using var go = new OpenCodeGoQuotaProvider(registry, bus);
        using var zcode = new ZCodeQuotaProvider(registry, bus);
        foreach (var descriptor in StatusLineRelay.Claude.Descriptors.Concat(StatusLineRelay.Antigravity.Descriptors))
            Assert.IsTrue(registry.TryRegister(descriptor));

        int checkedResets = 0;
        foreach (var page in QuotaPreset.Added([], SourcePermissions.Supported))
        {
            var rows = page.Composition.Rows;
            var waiting = page.VisibleRows(_ => false);
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].Id.Split('.').Last() is not ("reset" or "reset_at")) continue;
                checkedResets++;
                var id = new MetricId(rows[i].Id);
                Assert.IsTrue(registry.TryGet(id, out var descriptor));
                Assert.IsNotNull(descriptor);
                Assert.IsTrue(page.CanDisplay(i, descriptor));
                Assert.IsFalse(ThresholdPreview.Supports(descriptor));
                Assert.IsFalse((page with { Grant = ClaudeDesktopUsage.Grant }).CanDisplay(i, descriptor));
                var semantic = descriptor.SemanticType;
                var wrong = semantic == "timestamp" ? "quota_reset" : "timestamp";
                Assert.IsFalse(page.CanDisplay(i, new(id, "Value", semantic, MetricValueKind.Double)));
                Assert.IsFalse(page.CanDisplay(i, new(id, "Wrong type", wrong, MetricValueKind.DateTimeOffset)));
                Assert.IsFalse(page.CanDisplay(i, new(id, "Activity", "observed", MetricValueKind.DateTimeOffset)));
                Assert.IsFalse(page.CanDisplay(i, new(id, "Reset", semantic, MetricValueKind.DateTimeOffset, unit: "%")));
                Assert.IsFalse(waiting.Contains(i));
                CollectionAssert.AreEqual(waiting.Append(i).ToArray(), page.VisibleRows(index => index == i).ToArray());
            }
        }
        Assert.AreEqual(31, checkedResets);
    }

    [TestMethod]
    public void OpenCodeGoShowsOnlyTheReportedInstantAndClearsItWhenTheSourceWithdrawsIt()
    {
        var page = QuotaPreset.Added([], ["opencode-go"]).Single();
        var now = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        var points = OpenCodeGoQuotaParser.Parse("""
            {"usage":{"rolling":{"percent":0,"resetsAt":"2026-10-01T14:37:05+02:00"},
              "weekly":{"percent":50},"monthly":{"percent":90,"resetsAt":"not a date"}}}
            """u8.ToArray(), now).Points;
        Assert.AreEqual(MetricState.Unavailable, points[OpenCodeGoQuotaParser.WeeklyReset].State);
        Assert.AreEqual(MetricState.Error, points[OpenCodeGoQuotaParser.MonthlyReset].State);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, page.VisibleRows(i => points[i].Value is not null).ToArray());
        var instant = points[OpenCodeGoQuotaParser.RollingReset].Value!.Value.AsDateTimeOffset();
        Assert.AreEqual(new DateTimeOffset(2026, 10, 1, 12, 37, 5, TimeSpan.Zero), instant);
        var expired = OpenCodeGoQuotaParser.Parse("""
            {"usage":{"rolling":{"percent":0,"resetsAt":"2026-10-01T14:37:05+02:00"}}}
            """u8.ToArray(), instant).Points;
        Assert.AreEqual("reset_elapsed", expired[OpenCodeGoQuotaParser.RollingReset].ErrorCode);
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, page.VisibleRows(i => expired[i].Value is not null).ToArray());
    }

    [TestMethod]
    public async Task CopilotAccountResetReachesThePreviewByPipeWithItsOwnLabelAndLocalOffset()
    {
        const string resetId = "ai.github_copilot.quota.account.reset_at";
        var page = QuotaPreset.Added([], ["github-copilot"]).Single();
        Assert.IsTrue(page.Composition.Rows.Any(r => r.Id == resetId));
        var row = page.Composition.Rows.Single(r => r.Id == resetId);
        var spec = new MetricPresentationSpec(new MetricId(row.Id), row.Format);
        var acquirer = new CopilotQuotaAcquirer((request, _) => Task.FromResult(Encoding.UTF8.GetBytes(request switch
        {
            CopilotGhRequest.AuthStatus => """{"state":"success"}""",
            CopilotGhRequest.AuthenticatedUser => """{"id":42}""",
            CopilotGhRequest.Quota => """{"id":42,"quota_reset_date_utc":"2090-02-01T00:00:00.000Z"}""",
            _ => throw new InvalidOperationException()
        })));
        var registry = new MetricRegistry();
        using var bus = new MetricBus(2);
        using var provider = new CopilotQuotaProvider(registry, bus, acquirer, TimeProvider.System);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pipe = "cerith-copilot-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        try
        {
            await using var client = new NamedPipeMetricClient(pipe);
            await client.ConnectAsync(spec.MetricId, stop.Token);
            Assert.AreEqual("Copilot account quota reset", client.Descriptor?.DisplayName);
            Assert.AreEqual(MetricValueKind.DateTimeOffset, client.Descriptor!.ValueKind);
            Assert.IsNull(client.Descriptor.Unit);
            int resetIndex = page.Composition.Rows.IndexOf(row);
            Assert.IsTrue(page.CanDisplay(resetIndex, client.Descriptor));
            Assert.IsFalse(page.CanDisplay(resetIndex, new(spec.MetricId, "Observed", "timestamp",
                MetricValueKind.DateTimeOffset, unit: "%")));
            var percent = new MetricId(page.Composition.Rows[0].Id);
            Assert.IsFalse(page.CanDisplay(0, new(percent, "Observed", "timestamp", MetricValueKind.DateTimeOffset)));
            Assert.IsFalse(page.CanDisplay(0, client.Descriptor));
            await provider.PollOnceAsync(stop.Token);
            await using var stream = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            Assert.IsTrue(await stream.MoveNextAsync());
            Assert.IsNull(stream.Current.Scope);
            var result = MetricPresentation.Create(spec, client.Descriptor, stream.Current);
            Assert.AreEqual(MetricState.Fresh, result.State);
            var expected = new DateTimeOffset(2090, 2, 1, 0, 0, 0, TimeSpan.Zero).ToLocalTime();
            Assert.AreEqual(expected.ToString("d MMM yyyy HH:mm:ss.FFFFFFF zzz", CultureInfo.CurrentCulture), result.ValueText);
        }
        finally
        {
            await stop.CancelAsync();
            await server;
        }
    }

    [TestMethod]
    public void OnlyTheReportedCounterReplacesItsPercentagePlaceholder()
    {
        var page = QuotaPreset.Added([], ["antigravity-callback"]).Single();
        var values = new bool[page.Composition.Rows.Length];
        var pending = page.VisibleRows(i => values[i]);
        Assert.AreEqual(4, pending.Length);
        Assert.IsTrue(pending.All(i => page.Composition.Rows[i].Id.EndsWith(".remaining", StringComparison.Ordinal)));
        int first = pending[0], second = pending[1];
        values[first + 1] = values[second] = true;
        var mixed = page.VisibleRows(i => values[i]);
        Assert.AreEqual(4, mixed.Length);
        Assert.AreEqual(page.Composition.Rows[first].Id + "_count", page.Composition.Rows[mixed[0]].Id);
        Assert.AreEqual(second, mixed[1]);
        values[first + 1] = false;
        CollectionAssert.AreEqual(pending.ToArray(), page.VisibleRows(i => values[i]).ToArray());
        var codex = QuotaPreset.Added([], ["codex"]).Single();
        Assert.AreEqual(2, codex.VisibleRows(_ => false).Length);
    }

    [TestMethod]
    public async Task QuotaPageStopsOnRevocationOrCancellationAndNeverWritesToTheLayout()
    {
        var runDirectory = testContext.TestRunResultsDirectory;
        Assert.IsNotNull(runDirectory);
        var fixture = Directory.CreateDirectory(Path.Combine(runDirectory, $"cerith-quota-preview-{Guid.NewGuid():N}"));
        var store = new MetricCompositionStore(Path.Combine(fixture.FullName, "layout.db"));
        var full = new MetricComposition(Enumerable.Range(0, 16)
            .Select(i => new CompositionRow(CompositionKind.Text, $"test.{i}", "0.0")));
        var pipe = "cerith-preview-" + Guid.NewGuid().ToString("N");
        var page = QuotaPreset.Added([], ["claude-callback"]).Single();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        foreach (var descriptor in StatusLineRelay.Claude.Descriptors) Assert.IsTrue(registry.TryRegister(descriptor));
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        try
        {
            var before = await store.LoadAsync(stop.Token);
            Assert.IsFalse(await page.WatchAsync(pipe, () => false, _ => Assert.Fail(), stop.Token));
            Assert.AreEqual(0, fixture.GetFiles().Length);
            await store.SaveAsync(full, before, stop.Token);
            var layout = File.ReadAllBytes(Path.Combine(fixture.FullName, "layout.db"));
            int allowed = 1;
            MetricSubscription[]? seen = null;
            Assert.AreEqual(4, page.Composition.Rows.Length);
            var id = new MetricId(page.Composition.Rows[0].Id);
            var sample = new MetricSnapshot(id, MetricValue.From(72.5d), DateTimeOffset.UtcNow, MetricState.Stale,
                MetricConfidence.Unknown, StatusLineRelay.Claude.Source) { WindowDuration = TimeSpan.FromHours(5) };
            var resetId = new MetricId("ai.claude-callback.quota.five_hour.reset");
            var at = DateTimeOffset.FromUnixTimeSeconds(sample.ObservedAt.ToUnixTimeSeconds() + 1800);
            var reset = new MetricSnapshot(resetId, MetricValue.From(at), sample.ObservedAt, sample.State,
                sample.Confidence, sample.Source) { WindowDuration = sample.WindowDuration };
            var preview = page.WatchAsync(pipe, () => Volatile.Read(ref allowed) == 1, items =>
            {
                if (items[0].Snapshot is not { } current || items[2].Snapshot is not { } timestamp) return;
                Assert.IsNull(seen);
                seen = items;
                var view = MetricPresentation.Create(new(id, "0.00"), items[0].Descriptor, current);
                Assert.AreEqual("72.50 %", view.ValueText);
                Assert.AreEqual("Unverified", view.ConfidenceText);
                Assert.AreEqual(MetricState.Stale, view.State);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, page.VisibleRows(i => items[i].Snapshot?.Value is not null).ToArray());
                Assert.IsTrue(page.CanDisplay(2, items[2].Descriptor));
                Assert.AreEqual("Claude Plan 5h Reset", items[2].Descriptor?.DisplayName);
                var date = MetricPresentation.Create(new(resetId, "0.00"), items[2].Descriptor, timestamp);
                Assert.AreEqual(at.ToLocalTime().ToString("d MMM yyyy HH:mm:ss.FFFFFFF zzz", CultureInfo.CurrentCulture), date.ValueText);
                Assert.AreEqual(MetricState.Stale, date.State);
                Assert.AreEqual("Unverified", date.ConfidenceText);
                Volatile.Write(ref allowed, 0);
            }, stop.Token);
            while (!preview.IsCompleted)
            {
                await bus.PublishAsync(sample, stop.Token);
                await bus.PublishAsync(reset, stop.Token);
                await Task.Delay(50, stop.Token);
            }
            Assert.IsFalse(await preview);
            Assert.IsNotNull(seen);
            Assert.AreEqual(4, seen.Length);
            Assert.IsTrue(seen.All(s => s.Snapshot is null && s.Descriptor is null));
            using var back = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var next = page.WatchAsync(pipe, () => true, _ => back.Cancel(), back.Token);
            await next.WaitAsync(stop.Token);
            Assert.IsTrue(back.IsCancellationRequested);
            CollectionAssert.AreEqual(layout, File.ReadAllBytes(Path.Combine(fixture.FullName, "layout.db")));
            Assert.AreEqual(full.Serialize(), (await store.LoadAsync(stop.Token)).Composition!.Serialize());
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            finally { fixture.Delete(true); }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task QuotaInspectionBorrowsTheLiveRowButDrainsOnlyItsOwnReaders(bool revoke)
    {
        var page = QuotaPreset.Added([], [ClaudeDesktopUsage.Grant]).Single();
        var pipe = "cerith-inspect-" + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var dismiss = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var bus = new MetricBus(2);
        var registry = new MetricRegistry();
        var first = ClaudeDesktopUsage.FiveHour;
        var second = ClaudeDesktopUsage.SevenDay;
        foreach (var id in new[] { first, second })
            Assert.IsTrue(registry.TryRegister(new(id, "Meter", "quota_remaining", MetricValueKind.Double, unit: "%")));
        var live = new MetricSubscription(first, new MetricConnectionAttempt(), pipe);
        var idle = new MetricSubscription(second, new MetricConnectionAttempt(), pipe);
        var before = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var after = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var initial = new MetricSnapshot(first, MetricValue.From(79d), DateTimeOffset.UtcNow, MetricState.Stale,
            MetricConfidence.Unknown, ClaudeDesktopUsage.Source);
        var next = new MetricSnapshot(first, MetricValue.From(31d), initial.ObservedAt.AddSeconds(1),
            initial.State, initial.Confidence, initial.Source);
        var weekly = new MetricSnapshot(second, MetricValue.From(56d), initial.ObservedAt, initial.State,
            initial.Confidence, initial.Source);
        live.Updated += row =>
        {
            if (row.Snapshot?.Value?.AsDouble() == 79d) before.TrySetResult();
            if (row.Snapshot?.Value?.AsDouble() == 31d) after.TrySetResult();
        };
        var server = new NamedPipeMetricServer(pipe, bus, registry).RunAsync(stop.Token);
        var layout = live.RunAsync(stop.Token);
        try
        {
            await PublishUntil(before.Task, initial);
            Assert.IsTrue(live.IsReading(first, pipe));
            Assert.IsFalse(live.IsReading(first, pipe + "-other"));
            int allowed = 1;
            MetricSubscription[]? shown = null;
            var preview = page.WatchAsync(pipe, () => Volatile.Read(ref allowed) == 1, items =>
            {
                if (items[1].Snapshot is null) return;
                Assert.AreSame(live, items[0]);
                Assert.AreNotSame(idle, items[1]);
                Assert.AreEqual(MetricState.Stale, items[0].Snapshot?.State);
                Assert.AreEqual(79d, items[0].Snapshot?.Value?.AsDouble());
                Assert.AreEqual(56d, items[1].Snapshot?.Value?.AsDouble());
                shown = items;
                if (revoke) Volatile.Write(ref allowed, 0);
                else dismiss.Cancel();
            }, dismiss.Token, [idle, live]);
            // Deliberately never republish the first meter during inspection.
            await PublishUntil(preview, weekly);
            Assert.AreEqual(!revoke, await preview);
            Assert.IsNotNull(shown);
            Assert.IsNull(shown[1].Snapshot);
            Assert.IsNull(shown[1].Descriptor);
            Assert.IsFalse(layout.IsCompleted);
            await PublishUntil(after.Task, next);
            Assert.AreEqual(31d, live.Snapshot?.Value?.AsDouble());
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(server, layout);
        }

        async Task PublishUntil(Task observed, MetricSnapshot sample)
        {
            while (!observed.IsCompleted)
            {
                await bus.PublishAsync(sample, stop.Token);
                await Task.Delay(40, stop.Token);
            }
            await observed;
        }
    }

    [TestMethod]
    public void OverviewKeepsExactCaseOrderAndFirstConfiguredFormatWithoutChangingSavedRows()
    {
        var composition = new MetricComposition([
            new(CompositionKind.Bar, "CPU", "0.000", 0, 100),
            new(CompositionKind.Text, "ram", "0.0"),
            new(CompositionKind.Ring, "CPU", "0", 0, 100),
            new(CompositionKind.Text, "cpu", "0.00")]);
        string saved = composition.Serialize();
        var overview = composition.OverviewRows();
        CollectionAssert.AreEqual(new[] { "CPU", "ram", "cpu" }, overview.Select(row => row.Id).ToArray());
        Assert.AreEqual("0.000", overview[0].Format);
        Assert.AreEqual(saved, composition.Serialize());
        Assert.AreEqual(5, MetricComposition.Default.OverviewRows().Length);
    }

    [TestMethod]
    public void OverviewPagesUseMeasuredHeightsAndRetainEveryRowInOrder()
    {
        double[] heights = [40, 60, 100, 20, 80];
        var pages = MetricComposition.OverviewPages(heights, 100);
        CollectionAssert.AreEqual(new[] { (0, 2, true), (2, 1, true), (3, 2, true) }, pages.ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(0, heights.Length).ToArray(),
            pages.SelectMany(page => Enumerable.Range(page.Start, page.Count)).ToArray());
        var four = MetricComposition.OverviewPages([70, 70, 70, 70], 280);
        CollectionAssert.AreEqual(new[] { (0, 4, true) }, four.ToArray());
        CollectionAssert.AreEqual(new[] { (0, 3, true), (3, 1, true) },
            MetricComposition.OverviewPages([70, 70, 70, 70], 279.5).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 4, true), (4, 1, true) },
            MetricComposition.OverviewPages([1, 1, 1, 1, 1], 100).ToArray());
    }

    [TestMethod]
    public void OversizedRowsRemainExplicitPagesAndRecoverWhenSpaceIncreases()
    {
        CollectionAssert.AreEqual(new[] { (0, 1, true), (1, 1, false), (2, 1, true) },
            MetricComposition.OverviewPages([40, 201, 40], 200).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 3, true) },
            MetricComposition.OverviewPages([40, 201, 40], 281).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 1, false), (1, 1, false) },
            MetricComposition.OverviewPages([70, 70], 0).ToArray());
        Assert.IsTrue(MetricComposition.OverviewPages([], 100).IsEmpty);
        foreach (double invalid in new[] { -1d, double.NaN, double.PositiveInfinity })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MetricComposition.OverviewPages([invalid], 100));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MetricComposition.OverviewPages([70], invalid));
        }
    }

    [TestMethod]
    public void ReconfigurationAndChangingHeightsProduceFreshPagesWithoutMutatingOldSelection()
    {
        var original = MetricComposition.Default.OverviewRows();
        var oldPages = MetricComposition.OverviewPages([70, 70, 70, 70, 70], 280);
        var replacement = new MetricComposition([
            new(CompositionKind.Ring, "ram.usage", "0.00", 0, 100),
            new(CompositionKind.Text, "ram.usage", "0"),
            new(CompositionKind.Text, "RAM.usage", "0.000")]).OverviewRows();
        CollectionAssert.AreEqual(new[] { "ram.usage", "RAM.usage" }, replacement.Select(row => row.Id).ToArray());
        Assert.AreEqual("0.00", replacement[0].Format);
        CollectionAssert.AreEqual(new[] { (0, 2, true) }, MetricComposition.OverviewPages([70, 70], 280).ToArray());
        CollectionAssert.AreEqual(new[] { (0, 1, true), (1, 1, true) },
            MetricComposition.OverviewPages([220, 70], 280).ToArray());
        Assert.AreEqual(5, original.Length);
        CollectionAssert.AreEqual(new[] { (0, 4, true), (4, 1, true) }, oldPages.ToArray());
    }

    [TestMethod]
    public void DefaultRoundTripPreservesEightOrderedRows()
    {
        var original = MetricComposition.Default;
        var copy = MetricComposition.Parse(Encoding.UTF8.GetBytes(original.Serialize()));
        Assert.AreEqual(8, copy.Rows.Length);
        CollectionAssert.AreEqual(original.Rows.ToArray(), copy.Rows.ToArray());
        Assert.AreEqual(CompositionKind.Ring, copy.Rows[2].Kind);
    }

    [TestMethod]
    public void UnicodeAndCaseSurviveRoundTripExactly()
    {
        var id = "Mixed.Emoji.😀.e\u0301";
        var copy = MetricComposition.Parse(Encoding.UTF8.GetBytes(new MetricComposition([
            new(CompositionKind.Text, id, "0.000")]).Serialize()));
        Assert.AreEqual(id, copy.Rows[0].Id);
        Assert.AreNotEqual(id.ToLowerInvariant(), copy.Rows[0].Id);
    }

    [TestMethod]
    public void ConfiguredSparklineRoundTripsInVersionOneWithoutChangingDefaults()
    {
        var original = new MetricComposition([
            new(CompositionKind.Text, "CPU.Mixed.é", "0"),
            new(CompositionKind.Sparkline, "CPU.Mixed.é", "0.000", -12.5, 125.25),
            new(CompositionKind.Ring, "ram.usage", "0.0", 0, 100)]);
        var json = original.Serialize();
        StringAssert.Contains(json, "\"version\":1");
        CollectionAssert.AreEqual(original.Rows.ToArray(), MetricComposition.Parse(Encoding.UTF8.GetBytes(json)).Rows.ToArray());
        Assert.AreEqual(8, MetricComposition.Default.Rows.Length);
        Assert.IsFalse(MetricComposition.Default.Rows.Any(row => row.Kind == CompositionKind.Sparkline));
    }

    [TestMethod]
    public void DefaultsUseObservedDisplayMetricsWithoutRemappingASavedLegacyMetric()
    {
        var defaults = MetricComposition.Default.Rows.Select(row => row.Id).ToArray();
        CollectionAssert.Contains(defaults, "game.fps.display.interval");
        CollectionAssert.Contains(defaults, "game.frametime.display.interval");
        CollectionAssert.DoesNotContain(defaults, "game.fps.display");
        CollectionAssert.DoesNotContain(defaults, "game.frametime.display");

        var composition = new MetricComposition([new(CompositionKind.Text, "game.fps.display", "0.0")]);
        var saved = MetricComposition.Parse(Encoding.UTF8.GetBytes(composition.Serialize()));
        Assert.AreEqual("game.fps.display", saved.Rows.Single().Id);
    }

    [TestMethod]
    public void SparklineRequiresFiniteIncreasingRangeAndStrictDefinitionShape()
    {
        (double? Min, double? Max)[] invalidRanges = [
            (null, 100), (0, null), (5, 5), (6, 5),
            (double.NaN, 100), (0, double.PositiveInfinity),
            (double.NegativeInfinity, 100), (double.MinValue, double.MaxValue)];
        foreach (var (min, max) in invalidRanges)
            Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([
                new(CompositionKind.Sparkline, "CPU.Mixed", "0.0", min, max)]));
        string[] invalid = [
            """{"version":1,"rows":[{"kind":"Sparkline","id":"CPU.Mixed","format":"0.0"}]}""",
            """{"version":1,"rows":[{"kind":"Sparkline","id":"CPU.Mixed","format":"0.0","min":5,"max":5}]}""",
            """{"version":1,"rows":[{"kind":"sparkline","id":"CPU.Mixed","format":"0.0","min":0,"max":100}]}""",
            """{"version":1,"rows":[{"kind":"3","id":"CPU.Mixed","format":"0.0","min":0,"max":100}]}""",
            """{"version":1,"rows":[{"kind":"Sparkline","id":"CPU.Mixed","format":"0.0","min":0,"max":100,"samples":[]}]}"""];
        foreach (var json in invalid)
            Assert.ThrowsExactly<InvalidDataException>(() => MetricComposition.Parse(Encoding.UTF8.GetBytes(json)), json);
    }

    [TestMethod]
    public void RejectInvalidIdentifiersFormatsAndRanges()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, "x\uD800", "0")]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, "x\n", "0")]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, "x", "0.0000")]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, "x", "0", 0, 1)]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Bar, "x", "0", 5, 5)]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Ring, "x", "0", double.MinValue, double.MaxValue)]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition(Enumerable.Repeat(new CompositionRow(CompositionKind.Text, "x", "0"), 17)));
    }

    [TestMethod]
    public void RejectMalformedAndAmbiguousJson()
    {
        string[] invalid = [
            "{}",
            "{\"version\":1,\"rows\":[]}",
            "{\"version\":1,\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"0\",\"id\":\"x\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":\"0\",\"min\":0}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Bar\",\"id\":\"x\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":\"0\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":null,\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":\"0\"}],\"secret\":true}"
        ];
        foreach (var json in invalid)
            Assert.ThrowsExactly<InvalidDataException>(() => MetricComposition.Parse(Encoding.UTF8.GetBytes(json)), json);
        Assert.ThrowsExactly<NotSupportedException>(() => MetricComposition.Parse(Encoding.UTF8.GetBytes("{\"version\":2,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":\"0\"}]}")));
        Assert.ThrowsExactly<InvalidDataException>(() => MetricComposition.Parse(new byte[65537]));
    }

    [TestMethod]
    public void AcceptBoundaryRowCountsFormatsAndExactUtf8ByteLimit()
    {
        foreach (var count in new[] { 1, 16 })
        {
            var original = new MetricComposition(Enumerable.Range(0, count).Select(index =>
                new CompositionRow((CompositionKind)(index % 3), new string('é', 128),
                    new[] { "0", "0.0", "0.00", "0.000" }[index % 4],
                    index % 3 == 0 ? null : -1.5, index % 3 == 0 ? null : 1.5)));
            CollectionAssert.AreEqual(original.Rows.ToArray(), MetricComposition.Parse(Encoding.UTF8.GetBytes(original.Serialize())).Rows.ToArray());
        }
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, new string('é', 128) + "x", "0")]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Text, null!, "0")]));
        Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new((CompositionKind)42, "x", "0")]));
        foreach (var number in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.ThrowsExactly<InvalidDataException>(() => new MetricComposition([new(CompositionKind.Bar, "x", "0", number, 100)]));
    }

    [TestMethod]
    public void RejectWrongJsonTypesInvalidUnicodeAndExcessiveDepth()
    {
        string[] invalid =
        [
            "{",
            "{\"version\":1,\"rows\":null}",
            "{\"version\":1,\"rows\":[null]}",
            "{\"version\":1,\"rows\":[{\"kind\":0,\"id\":\"x\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"text\",\"id\":\"x\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"\\uD800\",\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":3,\"format\":\"0\"}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"x\",\"format\":null}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Bar\",\"id\":\"x\",\"format\":\"0\",\"min\":null,\"max\":100}]}",
            "{\"version\":1,\"rows\":[{\"kind\":\"Ring\",\"id\":\"x\",\"format\":\"0\",\"min\":0,\"max\":1e999}]}",
            "{\"version\":1,\"rows\":[[[[[[[]]]]]]]}"
        ];
        foreach (var json in invalid)
            Assert.ThrowsExactly<InvalidDataException>(() => MetricComposition.Parse(Encoding.UTF8.GetBytes(json)), json);
        byte[] prefix = Encoding.UTF8.GetBytes("{\"version\":1,\"rows\":[{\"kind\":\"Text\",\"id\":\"");
        byte[] suffix = Encoding.UTF8.GetBytes("\",\"format\":\"0\"}]}");
        Assert.ThrowsExactly<InvalidDataException>(() => MetricComposition.Parse([.. prefix, 0xff, .. suffix]));
    }

    private sealed class NoBillingNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new AssertFailedException("The descriptor inventory must not make requests.");
    }
}
