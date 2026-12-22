#nullable enable

using System;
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
            "CPU (%)", "Codex · 5\u00a0h left (%)", "RAM (%) · GlobalMemoryStatusEx", "RAM (%) · LibreHardwareMonitor",
            "FPS (legacy) · older record · #10", "FPS (legacy) · older record · #11"
        }, names);
    }
}
