#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.TelemetryService.Providers.AI.DeepSeek;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class DeepSeekBalanceProjectionTests
{
    private const string Prefix = "ai.deepseek-balance-import.balance.";
    private const string Both = """
        {"balance_infos":[{"currency":"CNY","total_balance":"0"},
                          {"currency":"USD","total_balance":"1.23000000000000001"}]}
        """;
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 11, 0, 0, TimeSpan.Zero);

    private static IReadOnlyList<MetricSnapshot> Read(string payload, MetricScope? scope = null,
        DateTimeOffset? captured = null)
    {
        using var document = JsonDocument.Parse(payload);
        return DeepSeekBalanceProjection.Project(document.RootElement, captured ?? Now.AddSeconds(-5), Now,
            scope ?? new MetricScope());
    }

    [TestMethod]
    public void ReportsOnlyTheSuppliedTotalsAsUnverifiedMoney()
    {
        var descriptors = DeepSeekBalanceProjection.Descriptors.ToDictionary(d => d.Id);
        var values = Read(Both);
        Assert.AreEqual(2, descriptors.Count);
        Assert.AreEqual(2, values.Count);
        foreach (var point in values)
        {
            var descriptor = descriptors[point.MetricId];
            Assert.AreEqual("balance", descriptor.SemanticType);
            Assert.AreEqual(MetricValueKind.Decimal, descriptor.ValueKind);
            Assert.AreEqual("DeepSeek.Balance.Import.v1", point.Source);
            Assert.AreEqual(Now.AddSeconds(-5), point.ObservedAt);
            Assert.AreEqual(MetricState.Stale, point.State);
            Assert.AreEqual(MetricConfidence.Unknown, point.Confidence);
            Assert.IsNull(point.WindowDuration);
            Assert.AreEqual(Prefix + descriptor.Unit!.ToLowerInvariant() + ".total", point.MetricId.Value);
        }

        Assert.AreEqual(0m, values.Single(p => p.MetricId.Value == Prefix + "cny.total").Value!.Value.AsDecimal());
        Assert.AreEqual(1.23000000000000001m,
            values.Single(p => p.MetricId.Value == Prefix + "usd.total").Value!.Value.AsDecimal());
    }

    [TestMethod]
    public void MissingCurrencyStaysAbsentAndSignAndSmallestAcceptedFractionSurvive()
    {
        var values = Read("""{"balance_infos":[{"currency":"USD","total_balance":"-0.000000000000000000000001"}]}""");
        Assert.AreEqual(Prefix + "usd.total", values.Single().MetricId.Value);
        Assert.AreEqual(-0.000000000000000000000001m, values.Single().Value!.Value.AsDecimal());
        Assert.ThrowsExactly<JsonException>(() => Read(Both, captured: Now.AddTicks(1)));
        Assert.ThrowsExactly<JsonException>(() => Read(Both, captured: Now.ToOffset(TimeSpan.FromHours(1))));
    }

    [TestMethod]
    public void RawHistoryPreservesDecimalsSeparatelyAcrossCurrencyReorderingAndOwnerChanges()
    {
        var registry = new MetricRegistry();
        foreach (var d in DeepSeekBalanceProjection.Descriptors) Assert.IsTrue(registry.TryRegister(d));
        var dir = Directory.CreateTempSubdirectory("cerith-deepseek-");
        try
        {
            using var store = HistoryStore.OpenWriter(Path.Combine(dir.FullName, "test.db"), registry);
            var first = new MetricScope();
            Assert.AreEqual(2, store.Append(Read(Both, first)).Written);
            var reversed = Read("""
                {"balance_infos":[{"currency":"USD","total_balance":"0.02"},{"currency":"CNY","total_balance":"999"}]}
                """, first, Now.AddSeconds(-3));
            Assert.AreEqual(2, store.Append(reversed).Written);
            Assert.AreEqual(2, store.ReadCatalog().Count);
            var usd = store.ReadRaw(new MetricId(Prefix + "usd.total"), Now.AddMinutes(-1), Now);
            CollectionAssert.AreEqual(new[] { 1.23000000000000001m, 0.02m },
                usd.Select(p => p.Value!.Value.AsDecimal()).ToArray());
            Assert.IsTrue(usd.All(p => p.State == MetricState.Stale));
            Assert.AreEqual(2, store.Append(Read(Both, new MetricScope(), Now.AddSeconds(-1))).Written);
            var all = store.ReadCatalog();
            Assert.AreEqual(4, all.Count);
            Assert.IsTrue(all.GroupBy(m => m.MetricId).All(g => g.Count() == 2));
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("""{"balance_infos":[]}""")]
    [DataRow("""{"balance_infos":[null]}""")]
    [DataRow("""{"balance_infos":[{"currency":"USD","total_balance":"0"},{"currency":"USD","total_balance":"1"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"EUR","total_balance":"1"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"usd","total_balance":"1"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"USD","total_balance":0}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"USD","granted_balance":"1","topped_up_balance":"2"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"USD","total_balance":"1","private":"test-canary"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"USD","total_balance":"1"}],"is_available":true}""")]
    [DataRow("""{"balance_infos":[],"balance_inf\u006fs":[{"currency":"USD","total_balance":"1"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"CNY","currenc\u0079":"USD","total_balance":"1"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"CNY","total_balance":"-1","total_balance":"0"}]}""")]
    [DataRow("""{"balance_infos":[{"currency":"CNY","total_balance":"\uD800"}]}""")]
    public void RejectsUnknownAmbiguousAndUnreducedPayloads(string sample)
    {
        var error = Assert.ThrowsExactly<JsonException>(() => Read(sample));
        Assert.IsFalse(error.ToString().Contains("test-canary", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("1e2")]
    [DataRow("0.0000000000000000000000001")]
    [DataRow("123456789012345678901234.56789")]
    [DataRow("1234567890123456789012345")]
    [DataRow("1.")]
    [DataRow(".1")]
    [DataRow(" 1")]
    [DataRow("+4")]
    [DataRow("1,2")]
    [DataRow("1\0")]
    public void RejectsNonCanonicalAndPotentiallyRoundedAmounts(string amount) =>
        Assert.ThrowsExactly<JsonException>(() => Read(JsonSerializer.Serialize(new
            { balance_infos = new[] { new { currency = "USD", total_balance = amount } } })));
}
