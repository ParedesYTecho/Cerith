#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class MetricLabelsTests
{
    [TestMethod]
    [DataRow("cpu.total.usage", "CPU Total Usage", 0, "CPU")]
    [DataRow("game.fps.display.interval", "Display interval rate", 0, "FPS")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex Primary Quota Remaining", 5 * 60, "Codex · 5\u00a0h left")]
    [DataRow("ai.codex.quota.secondary.reset", "Codex Secondary Reset At", 7 * 24 * 60, "Codex · weekly reset")]
    [DataRow("ai.opencode-go.quota.monthly.used", "OpenCode Go monthly used", 30 * 24 * 60, "OpenCode Go · monthly used")]
    [DataRow("ai.claude-callback.quota.five_hour.remaining", "Claude Plan 5h Remaining", 5 * 60, "Claude Code · 5\u00a0h left")]
    public void ShortensKnownNames(string id, string displayName, int windowMinutes, string expected)
    {
        TimeSpan? window = windowMinutes > 0 ? TimeSpan.FromMinutes(windowMinutes) : null;
        Assert.AreEqual(expected, MetricLabels.For(new MetricId(id), displayName, window));
    }

    [TestMethod]
    public void KeepsTheSourceNameWithoutAReportedWindow()
    {
        Assert.AreEqual("Codex Primary Quota Remaining",
            MetricLabels.For(new MetricId("ai.codex.quota.primary.remaining"), "Codex Primary Quota Remaining", null));
        Assert.AreEqual("Codex Banked Resets Available",
            MetricLabels.For(new MetricId("ai.codex.quota.banked_resets.available"), "Codex Banked Resets Available",
                TimeSpan.FromHours(5)));
        Assert.AreEqual("unknown.metric", MetricLabels.For(new MetricId("unknown.metric"), null, null));
    }

    [TestMethod]
    public void OnlyNewUnreportedIdsNeedConfirmation()
    {
        MetricDescriptor[] reported = [new(new("cerith.history.dropped"), "Drops", "counter", MetricValueKind.Int64)];
        var used = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) { "network.1.usage" };
        Assert.IsFalse(MetricLabels.NeedsConfirmation("network.1.usage", [], used));
        Assert.IsFalse(MetricLabels.NeedsConfirmation("cerith.history.dropped", reported, used));
        Assert.IsTrue(MetricLabels.NeedsConfirmation("Cerith.history.dropped", reported, used));
        Assert.IsTrue(MetricLabels.NeedsConfirmation("cpu.total.usgae", [], used));
    }

    [TestMethod]
    public void ThePickerOffersWhatTheServiceReportsAndWhatTheLayoutHasByUniqueNames()
    {
        MetricDescriptor Reported(string id, string name) => new(new(id), name, "synthetic", MetricValueKind.Double);
        var offered = MetricLabels.ForPicker(
            [
                Reported("ai.kiro.credits.bonus.remaining", "Kiro Bonus Credits Remaining"), Reported("storage.10.usage", "Storage 10 Usage"),
                Reported("storage.2.usage", "Storage 2 Usage"), Reported("game.fps.display", "Legacy Displayed FPS"),
                Reported("cerith.history.dropped", "History drops"), Reported("custom.b", "Pump"), Reported("custom.a", "Pump"),
                Reported("ram.usage", "RAM Usage"), Reported("ram.usage", "RAM Usage again"), Reported("gpu.0.temperature.core", "GPU 0 Core Temperature"),
                Reported("network.7.usage", "Ethernet usage"), Reported("ai.claude-callback.quota.five_hour.remaining", "Claude Plan 5h Remaining")
            ],
            // The layout keeps a retired metric and one whose source is off; both must stay selectable.
            ["ram.usage", "game.frametime.display", "ai.codex.quota.primary.remaining", "network.8.usage"]);

        CollectionAssert.AreEqual(new[]
        {
            ("ram.usage", "RAM"), ("gpu.0.temperature.core", "GPU temperature"),
            ("storage.2.usage", "Storage 2 used"), ("storage.10.usage", "Storage 10 used"),
            ("game.frametime.display", "Frame time (legacy)"),
            ("ai.claude-callback.quota.five_hour.remaining", "Claude Code · 5\u00a0h left"),
            ("ai.codex.quota.primary.remaining", "Codex · Primary left"), ("ai.kiro.credits.bonus.remaining", "Kiro Bonus Credits Remaining"),
            ("network.7.usage", "Ethernet usage"), ("network.8.usage", "Network 8 usage"),
            ("custom.a", "Pump · custom.a"), ("custom.b", "Pump · custom.b")
        }, offered);
    }

    [TestMethod]
    [DataRow("gpu.0.usage", "LibreHardwareMonitor")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1")]
    public void RefreshKeepsTheOriginalSeriesWhenASecondIdentityChangesItsLabel(string name, string source)
    {
        var dir = Directory.CreateTempSubdirectory("cerith-selection-");
        try
        {
            var path = Path.Combine(dir.FullName, "history.db");
            var at = DateTimeOffset.UnixEpoch;
            void Record(double value)
            {
                using var store = HistoryStore.OpenWriter(path);
                var sample = new MetricSnapshot(new(name), MetricValue.From(value), at,
                    MetricState.Fresh, MetricConfidence.Measured, source)
                { Scope = name.StartsWith("ai.", StringComparison.Ordinal) ? new MetricScope() : null };
                Assert.AreEqual(1, store.Append([sample]).Written);
            }

            Record(30);
            HistoryMetric selected;
            using (var original = HistoryStore.OpenReader(path))
                selected = original.ReadCatalog(true).Single();
            Record(85);
            using var reader = HistoryStore.OpenReader(path);
            var catalog = reader.ReadCatalog(true);
            var index = ImportedHistory.SeriesIndex(catalog, selected);
            Assert.AreEqual(1, index);
            StringAssert.StartsWith(MetricLabels.ForSeries(catalog)[index], $"#{selected.SeriesId} · ");
            var point = reader.ReadRaw(selected.MetricId, at, at.AddMinutes(1), seriesId: catalog[index].SeriesId).Single();
            Assert.AreEqual(30d, point.Value!.Value.AsDouble());
            Assert.AreEqual(-1, ImportedHistory.SeriesIndex([catalog[0]], selected));
            Assert.AreEqual(-1, ImportedHistory.SeriesIndex([selected with { IsLegacy = true }], selected));
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    public void HistoryNamesAreReadableAndUnique()
    {
        HistoryMetric Series(long id, string metric, string? source, string? unit, int windowMinutes = 0, bool legacy = false) =>
            new(id, new MetricId(metric), MetricValueKind.Double, source, unit,
                windowMinutes > 0 ? TimeSpan.FromMinutes(windowMinutes) : null, legacy);
        var names = MetricLabels.ForSeries([
            Series(156, "cpu.total.usage", "GetSystemTimes", "%"),
            Series(7, "ai.codex.quota.primary.remaining", "Codex", "%", 300),
            Series(8, "ram.usage", "GlobalMemoryStatusEx", "%"),
            Series(9, "ram.usage", "LibreHardwareMonitor", "%"),
            Series(10, "game.fps.display", null, null, legacy: true),
            Series(11, "game.fps.display", null, null, legacy: true)]);
        CollectionAssert.AreEqual(new[]
        {
            "CPU (%)", "Codex · 5\u00a0h left (%)", "#8 · RAM (%) · GlobalMemoryStatusEx", "#9 · RAM (%) · LibreHardwareMonitor",
            "#10 · FPS (legacy) · older record", "#11 · FPS (legacy) · older record"
        }, names);
    }
}
