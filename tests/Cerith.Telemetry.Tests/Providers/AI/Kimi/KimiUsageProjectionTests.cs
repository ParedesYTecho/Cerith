#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService.Providers.AI.Kimi;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class KimiUsageProjectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);
    private const string Prefix = "ai.kimi-snapshot.quota.";
    private const string Half = """{"limit5h":{"usedRatio":0.5}}""";

    private static string Wrap(string usages) => """{"kind":"ok","quota":{"usages":""" + usages + "}}";

    private static IReadOnlyList<MetricSnapshot> Read(string input, MetricScope? scope = null, int minutesAgo = 2)
    {
        using var document = JsonDocument.Parse(input);
        return KimiUsageProjection.Project(document.RootElement, Now.AddMinutes(-minutesAgo), Now,
            scope ?? new MetricScope());
    }

    [TestMethod]
    public void ReportsOnlyTheSuppliedWindowsAndMonthlyBreakdownWithoutCreatingBalances()
    {
        var points = Read("""
            {"kind":"ok","quota":{"usages":{
              "limit5h":{"usedRatio":0,"resetAt":"2026-12-13T18:00:00.123456+03:00"},
              "monthTotal":{"usedRatio":0.6},"monthCode":{"usedRatio":0.12}},"extraUsage":null}}
            """);
        var byId = points.ToDictionary(p => p.MetricId.Value);
        Assert.AreEqual(4, byId.Count);
        Assert.AreEqual(0m, byId[Prefix + "5h.used_percent"].Value!.Value.AsDecimal());
        Assert.AreEqual(Now.AddHours(4).AddTicks(1234560),
            byId[Prefix + "5h.reset"].Value!.Value.AsDateTimeOffset());
        Assert.AreEqual(60m, byId[Prefix + "month_total.used_percent"].Value!.Value.AsDecimal());
        Assert.AreEqual(12m, byId[Prefix + "month_code_component.used_percent"].Value!.Value.AsDecimal());

        var descriptors = KimiUsageProjection.Descriptors.ToDictionary(d => d.Id);
        Assert.AreEqual(8, descriptors.Count);
        foreach (var p in points)
        {
            Assert.AreEqual("Kimi.Usage.Import.v1", p.Source);
            Assert.AreEqual(MetricState.Stale, p.State);
            Assert.AreEqual(MetricConfidence.Measured, p.Confidence);
            Assert.AreEqual(Now.AddMinutes(-2), p.ObservedAt);
            Assert.AreEqual(descriptors[p.MetricId].ValueKind, p.Value!.Value.Kind);
            if (p.MetricId.Value.Contains(".5h.", StringComparison.Ordinal))
                Assert.AreEqual(TimeSpan.FromHours(5), p.WindowDuration);
            else Assert.IsNull(p.WindowDuration);
        }
    }

    [TestMethod]
    public void ExpiredRowsDisappearWithoutSuppressingAnIndependentWeeklyReading()
    {
        var values = Read(Wrap("""
            {"limit5h":{"usedRatio":0.3,"resetAt":"2026-12-13T11:00:00Z"},
             "limit7d":{"usedRatio":1,"resetAt":"2026-12-19T13:00:01+02:00"},
             "monthTotal":{"usedRatio":1,"resetAt":"2026-12-13T10:59:59Z"},
             "monthCode":{"usedRatio":0.1}}
            """));
        Assert.AreEqual(2, values.Count);
        Assert.IsTrue(values.All(v => v.WindowDuration == TimeSpan.FromDays(7)));
        Assert.AreEqual(100m, values.Single(p => p.MetricId.Value == Prefix + "7d.used_percent")
            .Value!.Value.AsDecimal());
        Assert.AreEqual(0, Read(Wrap("{}")).Count);
    }

    [TestMethod]
    public void ACodeShareIsNotAStandaloneAllowanceAndCannotBorrowATotalReset()
    {
        Assert.AreEqual(0, Read(Wrap("""{"monthCode":{"usedRatio":0.1}}""")).Count);
        var all = Read(Wrap("""
            {"monthTotal":{"usedRatio":0.7,"resetAt":"2026-12-26T14:00:00Z"},
             "monthCode":{"usedRatio":0.3}}
            """));
        Assert.AreEqual(3, all.Count);
        Assert.IsFalse(all.Any(v => v.MetricId.Value == Prefix + "month_code_component.reset"));
        Assert.ThrowsExactly<JsonException>(() => Read(Wrap(Half), minutesAgo: -1));
    }

    [TestMethod]
    public void HistoryKeepsTheDecimalAndSeparatesImportsOnlyWhenTheScopeChanges()
    {
        var descriptors = new MetricRegistry();
        foreach (var d in KimiUsageProjection.Descriptors) Assert.IsTrue(descriptors.TryRegister(d));
        var dir = Directory.CreateTempSubdirectory("cerith-kimi-");
        try
        {
            using var store = HistoryStore.OpenWriter(Path.Combine(dir.FullName, "test.db"), descriptors);
            var first = new MetricScope();
            const string sample = """{"limit5h":{"usedRatio":0.999999999999999999}}""";
            Assert.AreEqual(1, store.Append(Read(Wrap(sample), first, 3)).Written);
            var recorded = store.ReadRaw(new MetricId(Prefix + "5h.used_percent"), Now.AddHours(-1), Now).Single();
            Assert.AreEqual(99.9999999999999999m, recorded.Value!.Value.AsDecimal());
            Assert.AreEqual(MetricState.Stale, recorded.State);
            Assert.AreEqual(1, store.Append(Read(Wrap(Half), first, 2)).Written);
            Assert.AreEqual(1, store.ReadCatalog().Count);
            Assert.AreEqual(1, store.Append(Read(Wrap(Half), new MetricScope(), 1)).Written);
            var series = store.ReadCatalog();
            Assert.AreEqual(2, series.Count);
            Assert.IsTrue(series.All(s => s.Unit == "%" && s.WindowDuration == TimeSpan.FromHours(5)));
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("""{"kind":"error","message":"synthetic-private"}""")]
    [DataRow("""{"kind":"ok","quota":{"usages":{},"extraUsage":{"balanceCents":123}}}""")]
    [DataRow("""{"kind":"ok","kind":"ok","quota":{"usages":{}}}""")]
    [DataRow("""{"kind":"ok","quota":{"usages":{},"usages":{}}}""")]
    [DataRow("""{"kind":"ok","quota":{"usages":{}},"userId":"synthetic-private"}""")]
    public void RejectsErrorsPrivateFieldsWalletsAndAmbiguousWrappers(string sample) =>
        AssertInvalid(sample);

    [TestMethod]
    [DataRow("""{"limit_5h":{"used_ratio":0.4}}""")]
    [DataRow("""{"limit5h":{},"limit\u0035h":{"usedRatio":0.5}}""")]
    [DataRow("""{"limit5h":{"usedRatio":1,"usedRatio":0}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0,"alias":"synthetic-private"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":false}}""")]
    [DataRow("""{"limit5h":{"usedRatio":"0.4"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":-0.1}}""")]
    [DataRow("""{"limit5h":{"usedRatio":1.1}}""")]
    [DataRow("""{"limit5h":{"usedRatio":1e-100}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.0000000000000000001}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.2,"resetAt":"2026-12-13T19:00:00"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.2,"resetAt":"2026-12-13T19:00:00-00:00"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.2,"resetAt":"2026-12-13T19:00:00.1234567Z"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.2,"resetAt":"2026-12-13T24:00:00Z"}}""")]
    [DataRow("""{"limit5h":{"usedRatio":0.2,"resetAt":"\uD800"}}""")]
    [DataRow("""{"monthTotal":{"usedRatio":0.1},"monthCode":{"usedRatio":0.9}}""")]
    [DataRow("""{"monthTotal":{"usedRatio":0.9,"resetAt":"2026-12-26T14:00:00Z"},"monthCode":{"usedRatio":0.1,"resetAt":"2026-12-29T14:00:00Z"}}""")]
    public void RejectsAmbiguityInvalidUnitScaleAndInventedTimezones(string usages) =>
        AssertInvalid(Wrap(usages));

    private static void AssertInvalid(string json)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => Read(json));
        Assert.IsFalse(error.ToString().Contains("synthetic-private", StringComparison.Ordinal));
    }
}
