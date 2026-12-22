#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class MetricPresentationTests
{
    private static readonly MetricDescriptor PercentDescriptor =
        new(new MetricId("example.percent"), "Example percentage", "percentage", MetricValueKind.Double, unit: "%");
    private static readonly MetricPresentationSpec Percent =
        new(PercentDescriptor.Id, "0.0");

    [TestMethod]
    public async Task ReportedWindowFollowsEachSampleNotTheSlotOrFirstDescriptor()
    {
        using var bus = new MetricBus(1);
        var registry = new MetricRegistry();
        var id = new MetricId("ai.example.quota.primary.remaining");
        registry.TryRegister(new(id, "Primary remaining", "quota_remaining", MetricValueKind.Double, unit: "%"));
        var spec = new MetricPresentationSpec(id, "0");
        var trend = new MetricSparklineSequence(new(spec, 0, 100));
        var name = $"cerith-test-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = new NamedPipeMetricServer(name, bus, registry).RunAsync(stop.Token);
        try
        {
            await using var client = new NamedPipeMetricClient(name);
            await client.ConnectAsync(id, stop.Token);
            await using var reader = client.ReadSnapshotsAsync(stop.Token).GetAsyncEnumerator();
            var scope = new MetricScope();
            var time = DateTimeOffset.UnixEpoch;
            await Check(TimeSpan.FromHours(5), "Fresh · 5\u00a0h\u00a0window", 1);
            await Check(TimeSpan.FromHours(5), "Fresh · 5\u00a0h\u00a0window", 2);
            await Check(TimeSpan.FromDays(7), "Fresh · 7\u00a0d\u00a0window", 1);
            await Check(null, "Fresh", 1);

            async Task Check(TimeSpan? duration, string expected, int retained)
            {
                time = time.AddSeconds(1);
                await bus.PublishAsync(new MetricSnapshot(id, MetricValue.From(62d), time, MetricState.Fresh,
                    MetricConfidence.Measured, "Example") { Scope = scope, WindowDuration = duration }, stop.Token);
                Assert.IsTrue(await reader.MoveNextAsync());
                var sample = reader.Current;
                Assert.IsNull(sample.Scope);
                Assert.AreEqual(duration, sample.WindowDuration);
                var result = MetricPresentation.Create(spec, client.Descriptor, sample);
                Assert.AreEqual("62 %", result.ValueText);
                Assert.AreEqual(expected, result.StateText);
                trend.Apply(client.Descriptor, sample);
                Assert.AreEqual(retained, trend.Samples.Count);
            }
        }
        finally
        {
            stop.Cancel();
            await server.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [TestMethod]
    public async Task LegacyV2SnapshotHasNoWindowAndMalformedTicksAreRejected()
    {
        static MemoryStream Frame(string payload)
        {
            var bytes = new byte[sizeof(int) + Encoding.UTF8.GetByteCount(payload)];
            BinaryPrimitives.WriteInt32BigEndian(bytes, Encoding.UTF8.GetBytes(payload, bytes.AsSpan(sizeof(int))));
            return new MemoryStream(bytes);
        }

        const string fields = """
            "Version":2,"Kind":"snapshot","MetricId":"ai.example.primary","ObservedAt":"2026-01-01T00:00:00Z","State":2,"Confidence":0
            """;
        using var original = Frame("{" + fields + "}");
        var legacy = await MetricIpcProtocol.ReadSnapshotAsync(original);
        Assert.IsNull(legacy.WindowDuration);
        using var wire = new MemoryStream();
        await MetricIpcProtocol.WriteSnapshotAsync(wire, legacy);
        Assert.IsFalse(Encoding.UTF8.GetString(wire.ToArray()).Contains("WindowTicks", StringComparison.Ordinal));
        var zero = new MetricSnapshot(legacy.MetricId, null, legacy.ObservedAt, legacy.State, legacy.Confidence)
            { WindowDuration = TimeSpan.Zero };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MetricIpcProtocol.WriteSnapshotAsync(wire, zero));
        foreach (var ticks in new[] { "0", "-1", "3.5", "\"x\"", "9223372036854775808" })
        {
            using var invalid = Frame("{" + fields + ",\"WindowTicks\":" + ticks + "}");
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MetricIpcProtocol.ReadSnapshotAsync(invalid));
        }
    }

    [TestMethod]
    [DataRow("route_unsupported", "Error · Unsupported connection")]
    [DataRow("history_disabled", "Error · Could not open history")]
    [DataRow("rate_limited", "Error · Rate limit reached")]
    public void ExplainCommonFailuresWithoutInventingValues(string code, string expected)
    {
        var result = MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Error, MetricConfidence.Unknown, null, "source", code));
        Assert.AreEqual(expected, result.StateText);
        Assert.AreEqual("—", result.ValueText);
    }

    [TestMethod]
    [DataRow("cache_expired", "Cached reading expired")]
    [DataRow("reset_elapsed", "Reported reset time passed")]
    public void ValidCodexWithdrawalExplainsWhyButNeverDisplaysAValue(string code, string expected)
    {
        foreach (var idValue in new[]
        {
            "ai.codex.quota.primary.remaining", "ai.codex.quota.secondary.remaining",
            "ai.codex.quota.primary.reset", "ai.codex.quota.secondary.reset"
        })
        {
            var id = new MetricId(idValue);
            var view = MetricPresentation.Create(new(id, "0.0"), null,
                new(id, null, DateTimeOffset.UnixEpoch, MetricState.Unavailable, MetricConfidence.Unknown,
                    "Codex.Usage.ReadOnly.v1", code));

            Assert.AreEqual(expected, view.StateText, idValue);
            Assert.AreEqual("—", view.ValueText);
            Assert.AreEqual(MetricState.Unavailable, view.State);
            Assert.AreEqual("Unknown", view.ConfidenceText);
        }
    }

    [TestMethod]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1", null, MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1", "reset_elapsed_extra", MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.Other.v1", "reset_elapsed", MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.primary.remaining.other", "Codex.Usage.ReadOnly.v1", "cache_expired", MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.ordinary_usage_allowed", "Codex.Usage.ReadOnly.v1", "reset_elapsed", MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.banked_resets.available", "Codex.Usage.ReadOnly.v1", "cache_expired", MetricState.Unavailable, "Unavailable")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1", "reset_elapsed", MetricState.Error, "Error · reset_elapsed")]
    [DataRow("ai.codex.quota.secondary.reset", "Codex.Usage.ReadOnly.v1", "source_disagreement", MetricState.Fresh, "Fresh")]
    [DataRow("ai.codex.quota.primary.remaining", "Codex.Usage.ReadOnly.v1", "offline", MetricState.Stale, "Stale")]
    public void UnrelatedCodexStatusesKeepTheirOwnMeaning(string idValue, string source, string? code,
        MetricState state, string expected)
    {
        var id = new MetricId(idValue);
        MetricValue? value = state switch
        {
            MetricState.Fresh => MetricValue.From(DateTimeOffset.UnixEpoch.AddDays(1)),
            MetricState.Stale => MetricValue.From(0d),
            _ => null
        };
        var view = MetricPresentation.Create(new(id, "0.0"), null,
            new(id, value, DateTimeOffset.UnixEpoch, state,
                value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown, source, code));

        Assert.AreEqual(expected, view.StateText);
        Assert.AreEqual(state, view.State);
        if (!value.HasValue) Assert.AreEqual("—", view.ValueText);
        if (state == MetricState.Stale) Assert.AreEqual("0.0", view.ValueText);
        if (state == MetricState.Fresh) Assert.AreNotEqual("—", view.ValueText);
    }

    [TestMethod]
    public void ResetShowsLocalInstantWithOffsetAndRetainsExactWindowOnStaleReading()
    {
        var reset = new DateTimeOffset(2026, 10, 25, 1, 15, 23, TimeSpan.Zero);
        var id = new MetricId("ai.example.reset");
        var result = MetricPresentation.Create(new(id, "0"), new(id, "Reset", "timestamp", MetricValueKind.DateTimeOffset),
            new MetricSnapshot(id, MetricValue.From(reset), reset.AddHours(-1), MetricState.Stale, MetricConfidence.Measured)
            { WindowDuration = TimeSpan.FromMinutes(90) });
        Assert.AreEqual(reset.ToLocalTime().ToString("d MMM yyyy HH:mm:ss zzz"), result.ValueText);
        Assert.AreEqual("Stale · 90\u00a0min\u00a0window", result.StateText);
        Assert.IsNull(result.ValueDetails, "Generic timestamps retain the default presentation.");
    }

    [TestMethod]
    public void ReportedResetUsesLocalDayAndKeepsExactTimeSeparateFromReceiptAge()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var spanish = System.Globalization.CultureInfo.GetCultureInfo("es-ES");
        var observed = new DateTimeOffset(2026, 12, 31, 22, 59, 0, TimeSpan.Zero);
        var reset = new DateTimeOffset(2026, 12, 31, 23, 10, 23, TimeSpan.Zero).AddTicks(123);
        var id = new MetricId("ai.codex.quota.primary.reset");
        var descriptor = new MetricDescriptor(id, "Codex reset", "timestamp", MetricValueKind.DateTimeOffset);
        var spec = new MetricPresentationSpec(id, "0.00", MetricPresentationStyle.QuotaReset);
        var sample = new MetricSnapshot(id, MetricValue.From(reset), observed, MetricState.Stale, MetricConfidence.Measured)
            { WindowDuration = TimeSpan.FromHours(5) };

        var view = MetricPresentation.Create(spec, descriptor, sample, zone, spanish);
        var month = spanish.DateTimeFormat.MonthGenitiveNames[0];
        var shortMonth = spanish.DateTimeFormat.AbbreviatedMonthGenitiveNames[0];
        Assert.AreEqual($"1 {shortMonth} 2027, 00:10:23", view.ValueText);
        Assert.AreEqual($"1 {month} 2027 00:10:23.0000123 UTC+01:00", view.ValueDetails);
        Assert.AreEqual("Stale · 5\u00a0h\u00a0window", view.StateText);

        var next = new MetricSnapshot(id, MetricValue.From(reset.AddTicks(1)), observed, MetricState.Stale, MetricConfidence.Measured)
            { WindowDuration = TimeSpan.FromHours(5) };
        var changed = MetricPresentation.Create(spec, descriptor, next, zone, spanish);
        Assert.AreEqual(view.ValueText, changed.ValueText);
        Assert.AreNotEqual(view, changed, "The accessible exact time must not be skipped when the short text is unchanged.");

        var withdrawn = MetricPresentation.Create(spec, descriptor,
            new(id, null, observed, MetricState.Unavailable, MetricConfidence.Unknown), zone, spanish);
        Assert.AreEqual("—", withdrawn.ValueText);
        Assert.IsNull(withdrawn.ValueDetails);
    }

    [TestMethod]
    [DataRow(0, "+02:00", "ai.claude-callback.quota.five_hour.reset")]
    [DataRow(1, "+01:00", "ai.antigravity-callback.quota.gemini-weekly.reset")]
    public void ReportedResetDisambiguatesRepeatedLocalHour(int utcHour, string offset, string metricId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var english = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        var reset = new DateTimeOffset(2026, 10, 25, utcHour, 15, 0, TimeSpan.Zero);
        var id = new MetricId(metricId);
        var descriptor = new MetricDescriptor(id, "Reset", "timestamp", MetricValueKind.DateTimeOffset);
        var snapshot = new MetricSnapshot(id, MetricValue.From(reset), reset.AddHours(-1),
            MetricState.Fresh, MetricConfidence.Measured);
        var view = MetricPresentation.Create(new(id, "0.00", MetricPresentationStyle.QuotaReset),
            descriptor, snapshot, zone, english);
        Assert.AreEqual($"25 Oct, 02:15 {offset}", view.ValueText);
        Assert.AreEqual($"25 October 2026 02:15:00 UTC{offset}", view.ValueDetails);
    }

    [TestMethod]
    public void OnlyDeclaredQuotaResetRowsOptIntoCompactFormatting()
    {
        var codex = QuotaPreset.Added([], ["codex"]).Single();
        var cursor = QuotaPreset.Added([], ["cursor"]).Single();
        var qoder = QuotaPreset.Added([], ["qoder-cn"]).Single();
        Assert.AreEqual(2, Enumerable.Range(0, codex.Composition.Rows.Length).Count(codex.IsResetRow));
        Assert.AreEqual(1, Enumerable.Range(0, cursor.Composition.Rows.Length).Count(cursor.IsResetRow));
        Assert.IsFalse(Enumerable.Range(0, qoder.Composition.Rows.Length).Any(qoder.IsResetRow));
    }

    [TestMethod]
    public void DurationInSecondsIsNotAClockWithASecondsSuffixOrAnotherWindowLabel()
    {
        var id = new MetricId("ai.example.duration");
        var duration = TimeSpan.FromSeconds(18000.125);
        var result = MetricPresentation.Create(new(id, "0"), new(id, "Duration", "quota_duration", MetricValueKind.TimeSpan, unit: "s"),
            new MetricSnapshot(id, MetricValue.From(duration), DateTimeOffset.UnixEpoch, MetricState.Fresh, MetricConfidence.Measured)
            { WindowDuration = duration });
        Assert.AreEqual("18000.125 s", result.ValueText);
        Assert.AreEqual("Fresh", result.StateText);
    }

    [TestMethod]
    public void FreshNonZeroPresentsValueAndMeasuredConfidence()
    {
        var result = Present(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(42.25));
        Assert.AreEqual("42.3 %", result.ValueText);
        Assert.AreEqual("Fresh", result.StateText);
        Assert.AreEqual("Measured", result.ConfidenceText);
    }

    [TestMethod]
    public void FreshRealZeroRemainsZero()
    {
        var result = Present(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(0d));
        Assert.AreEqual("0.0 %", result.ValueText);
    }

    [TestMethod]
    [DataRow("codex", "quota_remaining", "Codex.Usage.ReadOnly.v1", MetricState.Fresh)]
    [DataRow("github-copilot", "quota_percent_remaining", "GitHubCopilot.GhCli.ReadOnly.v1", MetricState.Stale)]
    public void NativeQuotaPreviewDoesNotRoundAwayTheLastFraction(string grant, string semantic,
        string source, MetricState state)
    {
        var row = QuotaPreset.Added([], [grant])[0].Composition.Rows[0];
        var id = new MetricId(row.Id);
        var descriptor = new MetricDescriptor(id, "Remaining", semantic, MetricValueKind.Double, unit: "%");
        foreach (var (amount, expected) in new[]
        {
            (0d, "0.00 %"), (0.001d, "0.001 %"), (42.348d, "42.35 %"),
            (99.999d, "99.999 %"), (100d, "100.00 %")
        })
        {
            var sample = new MetricSnapshot(id, MetricValue.From(amount), DateTimeOffset.UnixEpoch, state,
                MetricConfidence.Measured, source);
            var reading = MetricPresentation.Create(new(id, row.Format), descriptor, sample);
            Assert.AreEqual(expected, reading.ValueText);
            Assert.AreEqual(state, reading.State);
            Assert.AreEqual(state.ToString(), reading.StateText);
            Assert.AreEqual("Measured", reading.ConfidenceText);
        }
    }

    [TestMethod]
    public void NativeComplementHidesSubtractionNoiseWithoutLosingTinyRemainders()
    {
        var row = QuotaPreset.Added([], ["codex"])[0].Composition.Rows[0];
        var id = new MetricId(row.Id);
        var descriptor = new MetricDescriptor(id, "Remaining", "quota_remaining", MetricValueKind.Double, unit: "%");
        string Read(double amount) => MetricPresentation.Create(new(id, row.Format), descriptor,
            new(id, MetricValue.From(amount), DateTimeOffset.UnixEpoch, MetricState.Fresh, MetricConfidence.Measured,
                "Codex.Usage.ReadOnly.v1")).ValueText;

        Assert.AreEqual("0.001 %", Read(100d - 99.999d));
        Assert.AreEqual("1E-06 %", Read(100d - 99.999999d));
        foreach (var amount in new[] { double.Epsilon, 1e-100, Math.BitDecrement(100d) })
            Assert.AreEqual(amount, double.Parse(Read(amount)[..^2], System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void OnlyQuotaPercentagesOverridePrecisionAtTheBoundary()
    {
        var id = new MetricId("ai.example.meter");
        string Read(string semantic, string? unit, MetricValue value) =>
            MetricPresentation.Create(new(id, "0.00"), new(id, "Meter", semantic, value.Kind, unit: unit),
                new(id, value, DateTimeOffset.UnixEpoch, MetricState.Fresh, MetricConfidence.Measured)).ValueText;

        Assert.AreEqual("99.999 %", Read("quota_used", "%", MetricValue.From(99.999d)));
        Assert.AreEqual("0.000000000000001 %", Read("quota_used_percent", "%", MetricValue.From(0.000000000000001m)));
        Assert.AreEqual("0.00 Credits", Read("quota_remaining", "Credits", MetricValue.From(0.001d)));
        Assert.AreEqual("1.00", Read("quota_remaining_count", null, MetricValue.From(1L)));
        Assert.AreEqual("0.00 %", Read("percentage", "%", MetricValue.From(0.001d)));
    }

    [TestMethod]
    public void StaleRetainsLastValueAndEstimatedConfidence()
    {
        var result = Present(MetricState.Stale, MetricConfidence.Estimated, MetricValue.From(8d));
        Assert.AreEqual("8.0 %", result.ValueText);
        Assert.AreEqual("Stale", result.StateText);
        Assert.AreEqual("Estimated", result.ConfidenceText);
    }

    [TestMethod]
    [DataRow(MetricState.Unavailable, "Unavailable")]
    [DataRow(MetricState.Stopped, "Stopped")]
    public void ValuelessStatesNeverBecomeZero(MetricState state, string expected)
    {
        var result = Present(state, MetricConfidence.Unknown, null);
        Assert.AreEqual("—", result.ValueText);
        Assert.AreEqual(expected, result.StateText);
        Assert.AreEqual("Unknown", result.ConfidenceText);
    }

    [TestMethod]
    public void ErrorIsValuelessAndKeepsSanitizedCode()
    {
        var result = MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Error, MetricConfidence.Unknown, null, "source", "provider_failure"));
        Assert.AreEqual("—", result.ValueText);
        Assert.AreEqual("Error · provider_failure", result.StateText);
    }

    [TestMethod]
    public void UnlimitedDoesNotBecomePercentage()
    {
        var result = Present(MetricState.Unlimited, MetricConfidence.Unknown, null);
        Assert.AreEqual("Unlimited", result.ValueText);
        Assert.AreEqual("Unlimited", result.StateText);
    }

    [TestMethod]
    [DataRow(MetricConfidence.Measured, "Measured")]
    [DataRow(MetricConfidence.Estimated, "Estimated")]
    [DataRow(MetricConfidence.Unknown, "Unknown")]
    public void ValueConfidenceRemainsVisible(MetricConfidence confidence, string expected)
    {
        Assert.AreEqual(expected, Present(MetricState.Fresh, confidence, MetricValue.From(1d)).ConfidenceText);
    }

    [TestMethod]
    public void SourceDoesNotAffectPresentation()
    {
        var first = MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(72d), "ProviderA"));
        var second = MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(72d), "ProviderB"));
        Assert.AreEqual(first, second);
    }

    [TestMethod]
    public void MismatchedMetricIdIsRejected()
    {
        var snapshot = new MetricSnapshot(new MetricId("other.metric"), MetricValue.From(1d), DateTimeOffset.UtcNow,
            MetricState.Fresh, MetricConfidence.Measured);
        Assert.Throws<InvalidDataException>(() => MetricPresentation.Create(Percent, PercentDescriptor, snapshot));
    }

    [TestMethod]
    public void DescriptorOwnsUnitAndValueKindWhileFormatStaysInPresentation()
    {
        var result = Present(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(42.25));
        Assert.AreEqual("42.3 %", result.ValueText);
        Assert.Throws<InvalidDataException>(() => MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(42L), "source")));
    }

    [TestMethod]
    public void MissingDescriptorDoesNotInventSemanticMetadata()
    {
        var result = MetricPresentation.Create(new MetricPresentationSpec(new MetricId("unknown.metric"), "0.0"),
            null, new MetricSnapshot(new MetricId("unknown.metric"), MetricValue.From(2d), DateTimeOffset.UtcNow,
                MetricState.Fresh, MetricConfidence.Measured));
        Assert.AreEqual("2.0", result.ValueText);
    }

    [TestMethod]
    public void ReconnectedDescriptorFreePeerDoesNotReusePreviousUnitOrValueKind()
    {
        var previous = MetricPresentation.Create(Percent, PercentDescriptor,
            Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(2d), "source"));
        var current = MetricPresentation.Create(Percent, null,
            Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(42L), "source"));

        Assert.AreEqual("2.0 %", previous.ValueText);
        Assert.AreEqual("42.0", current.ValueText);
    }

    [TestMethod]
    [DataRow(MetricState.Fresh, 0d, 0d)]
    [DataRow(MetricState.Fresh, 42d, 0.42)]
    [DataRow(MetricState.Fresh, 100d, 1d)]
    [DataRow(MetricState.Stale, 8d, 0.08)]
    public void BarRetainsFiniteValueStateAndConfidence(MetricState state, double value, double fill)
    {
        var snapshot = Snapshot(state, MetricConfidence.Estimated, MetricValue.From(value), "any-provider");
        var result = MetricRangePresentation.Create(new(Percent, 0, 100), PercentDescriptor, snapshot);
        Assert.AreEqual(fill, result.FillFraction);
        Assert.AreEqual("", result.RangeState);
        var text = MetricPresentation.Create(Percent, PercentDescriptor, snapshot);
        Assert.AreEqual(state.ToString(), text.StateText);
        Assert.AreEqual("Estimated", text.ConfidenceText);
        Assert.AreEqual(value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %", text.ValueText);
    }

    [TestMethod]
    [DataRow(MetricState.Unavailable)]
    [DataRow(MetricState.Stopped)]
    [DataRow(MetricState.Error)]
    [DataRow(MetricState.Unlimited)]
    public void BarNeverShowsNumericFillForValuelessStates(MetricState state)
    {
        var snapshot = Snapshot(state, MetricConfidence.Unknown, null, "source",
            state == MetricState.Error ? "provider_failure" : null);
        var result = MetricRangePresentation.Create(new(Percent, 0, 100), PercentDescriptor, snapshot);
        Assert.IsNull(result.FillFraction);
        Assert.AreEqual("", result.RangeState);
        var text = MetricPresentation.Create(Percent, PercentDescriptor, snapshot);
        Assert.AreEqual(state == MetricState.Unlimited ? "Unlimited" : "—", text.ValueText);
        Assert.AreEqual("Unknown", text.ConfidenceText);
    }

    [TestMethod]
    [DataRow(-1d, "Below range")]
    [DataRow(120d, "Above range")]
    public void BarSuppressesOverflowFillAndPreservesActualValue(double value, string rangeState)
    {
        var snapshot = Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(value), "source");
        var result = MetricRangePresentation.Create(new(Percent, 0, 100), PercentDescriptor, snapshot);
        Assert.IsNull(result.FillFraction);
        Assert.AreEqual(rangeState, result.RangeState);
        Assert.AreEqual(value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %",
            MetricPresentation.Create(Percent, PercentDescriptor, snapshot).ValueText);
    }

    [TestMethod]
    public void BarRangeIsExplicitAndIndependentOfSourceUnitAndMetricId()
    {
        var spec = new MetricPresentationSpec(new("arbitrary.id"), "0.0");
        var descriptor = new MetricDescriptor(spec.MetricId, "Temperature", "temperature", MetricValueKind.Double, unit: "°C");
        var a = new MetricSnapshot(spec.MetricId, MetricValue.From(10d), DateTimeOffset.UtcNow,
            MetricState.Fresh, MetricConfidence.Measured, "ProviderA");
        var b = new MetricSnapshot(spec.MetricId, MetricValue.From(10d), DateTimeOffset.UtcNow,
            MetricState.Fresh, MetricConfidence.Measured, "ProviderB");
        Assert.AreEqual(0.75, MetricRangePresentation.Create(new(spec, -20, 20), descriptor, a).FillFraction);
        Assert.AreEqual(MetricRangePresentation.Create(new(spec, -20, 20), descriptor, a),
            MetricRangePresentation.Create(new(spec, -20, 20), descriptor, b));
        Assert.AreEqual(0.1, MetricRangePresentation.Create(new(spec, 0, 100), null, a).FillFraction);
        Assert.AreEqual("10.0", MetricPresentation.Create(spec, null, a).ValueText);
        var range = new MetricRangeSpec(spec, -20.5, 20.5);
        Assert.AreEqual("Range -20.5–20.5 °C",
            MetricRangePresentation.FormatRange(range, descriptor, MetricRangePresentation.Create(range, descriptor, a)));
        Assert.AreEqual("Range -20.5–20.5",
            MetricRangePresentation.FormatRange(range, null, MetricRangePresentation.Create(range, null, a)));
        var outside = new MetricRangeSpec(spec, 0, 5);
        Assert.AreEqual("Range 0–5 °C · Above range",
            MetricRangePresentation.FormatRange(outside, descriptor, MetricRangePresentation.Create(outside, descriptor, a)));
    }

    [TestMethod]
    [DataRow(0d, 0d)]
    [DataRow(100d, 0d)]
    [DataRow(double.NaN, 100d)]
    [DataRow(0d, double.PositiveInfinity)]
    [DataRow(-double.MaxValue, double.MaxValue)]
    public void BarRejectsInvalidConfiguredRange(double minimum, double maximum) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MetricRangeSpec(Percent, minimum, maximum));

    [TestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.NegativeInfinity)]
    public void BarSuppressesNonFiniteFill(double value)
    {
        var snapshot = Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(value), "source");
        Assert.IsNull(MetricRangePresentation.Create(new(Percent, 0, 100), PercentDescriptor, snapshot).FillFraction);
    }

    [TestMethod]
    public void BarSupportsNumericKindsAndRejectsDescriptorMismatch()
    {
        var integer = Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From(25L), "source");
        Assert.AreEqual(0.25, MetricRangePresentation.Create(new(Percent, 0, 100), null, integer).FillFraction);
        var fraction = Snapshot(MetricState.Stale, MetricConfidence.Estimated, MetricValue.From(25.5m), "source");
        Assert.AreEqual(0.255, MetricRangePresentation.Create(new(Percent, 0, 100), null, fraction).FillFraction);
        Assert.Throws<InvalidDataException>(() => MetricRangePresentation.Create(new(Percent, 0, 100), PercentDescriptor, integer));
        var text = Snapshot(MetricState.Fresh, MetricConfidence.Measured, MetricValue.From("reported text"), "source");
        Assert.IsNull(MetricRangePresentation.Create(new(Percent, 0, 100), null, text).FillFraction);
        Assert.AreEqual("reported text", MetricPresentation.Create(Percent, null, text).ValueText);
    }

    [TestMethod]
    public void BothPresentationsStartWithoutInventedSnapshotOrFill()
    {
        var subscription = new MetricSubscription(Percent.MetricId, new(), "unused");
        Assert.AreEqual("Connecting", MetricPresentation.Create(Percent, subscription).StateText);
        Assert.AreEqual("No snapshot", MetricPresentation.Create(Percent, subscription).ConfidenceText);
        Assert.IsNull(MetricRangePresentation.Create(new(Percent, 0, 100), null, subscription.Snapshot).FillFraction);
    }

    private static MetricPresentationResult Present(MetricState state, MetricConfidence confidence, MetricValue? value) =>
        MetricPresentation.Create(Percent, PercentDescriptor, Snapshot(state, confidence, value, "source"));

    private static MetricSnapshot Snapshot(MetricState state, MetricConfidence confidence, MetricValue? value,
        string? source, string? errorCode = null) =>
        new(Percent.MetricId, value, DateTimeOffset.UtcNow, state, confidence, source, errorCode);
}
