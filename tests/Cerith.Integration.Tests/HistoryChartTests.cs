using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Cerith.Core;
using Cerith.Core.History;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class HistoryChartTests
{
    private static readonly HistoryMetric IntervalMaximum = new(7, new("game.frametime.display.interval.max"),
        MetricValueKind.Double, "PresentMon", "ms", TimeSpan.FromSeconds(1), false);

    [TestMethod]
    public void LongestIntervalFindsFirstObservedMaximumWithoutFillingGapsOrCrossingGames()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var registry = new MetricRegistry();
        var id = IntervalMaximum.MetricId;
        Assert.IsTrue(registry.TryRegister(new(id, "Longest display interval", "duration", MetricValueKind.Double, unit: "ms")));
        MetricSnapshot App(int ms, string name) => new(HistoryStore.SessionMetric, MetricValue.From(name),
            start.AddMilliseconds(ms), MetricState.Fresh, MetricConfidence.Measured, "Windows");
        MetricSnapshot Interval(int ms, double? value) => new(id, value is double d ? MetricValue.From(d) : null,
            start.AddMilliseconds(ms), value is null ? MetricState.Unavailable : MetricState.Fresh,
            value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, "PresentMon")
            { WindowDuration = TimeSpan.FromSeconds(1) };
        var dir = Directory.CreateTempSubdirectory("cerith-longest-interval-");
        try
        {
            using var store = HistoryStore.OpenWriter(Path.Combine(dir.FullName, "history.db"), registry);
            store.Append([App(0, "One"), Interval(100, 110), Interval(1250, 20), Interval(1500, null),
                Interval(1750, 80), Interval(2000, 80), Interval(2750, 16), App(3000, "Two"), Interval(3000, 140)]);
            var end = start.AddSeconds(4);
            var session = store.ReadRecentSessions(start, end, 5).Single(g => g.Label == "One");
            var metric = store.ReadCatalog(numericOnly: true).Single();
            var detail = store.ReadSessionSeries(session, metric, start.AddSeconds(1), end)!;
            var index = HistoryChart.LongestIntervalIndex(metric, detail);
            Assert.AreEqual(1, index);
            var sample = detail.Series.Points[index!.Value];
            Assert.AreEqual(start.AddMilliseconds(1750), sample.At);
            Assert.AreEqual(80d, sample.Max);
            Assert.IsTrue(sample.BreakBefore);
            Assert.IsNull(new HistoryChart(detail.Series).MatchPinnedTime(start.AddMilliseconds(1700)));
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow(HistoryResolution.Minute)]
    [DataRow(HistoryResolution.Hour)]
    public void LongestIntervalSelectsBucketByMaximumNotMeanAndCannotPinItsStart(HistoryResolution resolution)
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddHours(2);
        var series = new HistorySeries(resolution, [
            new(start, 35, 40, 37, 5),
            new(start.AddHours(1), 20, 80, 21.28, 47, BreakBefore: true)]);
        var detail = new HistorySessionSeries(new(1, "Game", start, end, false), start, end, series);
        Assert.AreEqual(1, HistoryChart.LongestIntervalIndex(IntervalMaximum, detail));
        Assert.IsNull(new HistoryChart(series).MatchPinnedTime(series.Points[1].At));
    }

    [TestMethod]
    public void LongestIntervalNeedsTheRecordedSessionIdentityAndPositiveMeasurements()
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddMinutes(1);
        HistorySessionSeries Selection(params HistorySeriesPoint[] points) =>
            new(new(1, "Game", start, end, false), start, end, new(HistoryResolution.Raw, points));
        var detail = Selection(new HistorySeriesPoint(start, 16, 16, 16));
        Assert.AreEqual(0, HistoryChart.LongestIntervalIndex(IntervalMaximum, detail));
        foreach (var other in new[]
        {
            IntervalMaximum with { MetricId = new("game.frametime.display.interval") },
            IntervalMaximum with { Source = "Windows" }, IntervalMaximum with { Unit = null },
            IntervalMaximum with { Kind = MetricValueKind.Int64 }, IntervalMaximum with { IsLegacy = true },
            IntervalMaximum with { WindowDuration = null }, IntervalMaximum with { WindowDuration = TimeSpan.FromSeconds(10) }
        }) Assert.IsNull(HistoryChart.LongestIntervalIndex(other, detail));
        Assert.IsNull(HistoryChart.LongestIntervalIndex(IntervalMaximum, null));
        Assert.IsNull(HistoryChart.LongestIntervalIndex(IntervalMaximum, Selection()));
        Assert.IsNull(HistoryChart.LongestIntervalIndex(IntervalMaximum, Selection(
            new(start.AddMilliseconds(-1), 200, 200, 200), new(start, 30, 30, 30, 0), new(end, 120, 120, 120))));
        foreach (var invalid in new[] { -1d, 0d, double.NaN, double.PositiveInfinity })
        {
            var readings = Selection(new HistorySeriesPoint(start, invalid, invalid, invalid));
            Assert.IsNull(HistoryChart.LongestIntervalIndex(IntervalMaximum, readings));
        }
    }

    [TestMethod]
    public void PinUsesActualRawSamplesWithReproducibleTiesAndNoExtrapolation()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(start, 15, 15, 15), new(start.AddSeconds(1), 80, 80, 80), new(start.AddSeconds(3), 20, 20, 20)
        ]));
        Assert.AreEqual(0, chart.MatchPinnedTime(start.AddMilliseconds(500)));
        Assert.AreEqual(1, chart.MatchPinnedTime(start.AddMilliseconds(950)));
        Assert.AreEqual(1, chart.MatchPinnedTime(start.AddSeconds(2)));
        Assert.AreEqual(2, chart.MatchPinnedTime(start.AddMilliseconds(2100)));
        Assert.AreEqual(2, chart.MatchPinnedTime(start.AddSeconds(3)));
        Assert.IsNull(chart.MatchPinnedTime(start.AddMilliseconds(-1)));
        Assert.IsNull(chart.MatchPinnedTime(start.AddMilliseconds(3001)));
        StringAssert.Contains(chart.DescribePinnedTime(start.AddMilliseconds(950), "ms"), "+50 ms");
        StringAssert.Contains(chart.DescribePinnedTime(start.AddMilliseconds(1050), "ms"), "-50 ms");
        StringAssert.Contains(chart.DescribePinnedTime(start.AddSeconds(3), "ms"), "Same stored timestamp");
    }

    [TestMethod]
    public void ExplicitAndInferredGapsRejectNearbySamplesButNotAnExactObservation()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(start, 15, 15, 15), new(start.AddSeconds(1), 23, 23, 23, BreakBefore: true),
            new(start.AddMilliseconds(3001), 80, 80, 80)
        ]));
        Assert.IsNull(chart.MatchPinnedTime(start.AddMilliseconds(950)));
        Assert.IsNull(chart.MatchPinnedTime(start.AddMilliseconds(1050)));
        Assert.IsNull(chart.MatchPinnedTime(start.AddSeconds(3)));
        Assert.AreEqual(1, chart.MatchPinnedTime(start.AddSeconds(1)));
        Assert.AreEqual(2, chart.MatchPinnedTime(start.AddMilliseconds(3001)));
    }

    [TestMethod]
    [DataRow(HistoryResolution.Minute)]
    [DataRow(HistoryResolution.Hour)]
    public void PinDoesNotConfuseAClippedBucketStartWithASample(HistoryResolution resolution)
    {
        var at = DateTimeOffset.UnixEpoch.AddMilliseconds(1111);
        var chart = new HistoryChart(new(resolution, [new(at, 10, 40, 25, 2)]));
        Assert.IsNull(chart.MatchPinnedTime(at));
        StringAssert.Contains(chart.DescribePinnedTime(at, "ms"), "Only bucket summaries");
    }

    [TestMethod]
    public void PinKeepsOriginalUtcInstantAndDoesNotApplyToANewSessionWithSameName()
    {
        var time = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(2));
        var secondOccurrence = new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1));
        var game = new HistorySessionHeader(1, "Game", time.AddMinutes(-3), time.AddMinutes(2), IsOpen: true);
        var pin = new HistoryTimePin(game, time);
        Assert.IsTrue(pin.IsFor(game with { Boundary = game.Boundary.AddMinutes(1), IsOpen = false }));
        Assert.IsFalse(pin.IsFor(game with { Id = 2 }));
        Assert.IsFalse(pin.IsFor(game with { Start = secondOccurrence }));
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(time.AddMilliseconds(-250), 10, 10, 10), new(time.AddMilliseconds(100), 12, 12, 12),
            new(secondOccurrence, 99, 99, 99)
        ]));
        Assert.AreEqual(1, chart.MatchPinnedTime(pin.At));
        Assert.AreEqual(0, chart.MatchPinnedTime(pin.At.AddMilliseconds(-100)));
        Assert.AreEqual(time.UtcDateTime, pin.At.UtcDateTime);
    }

    [TestMethod]
    public void PreviewRejectsBadPointsBeyondTheVisibleEight()
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddSeconds(10);
        var points = Enumerable.Range(0, 10)
            .Select(i => new HistorySeriesPoint(start.AddSeconds(i), i, i, i)).ToArray();
        var ninth = points[8];
        foreach (var invalid in new[]
        {
            ninth with { Average = double.NaN },
            ninth with { Min = double.NegativeInfinity },
            ninth with { Max = double.PositiveInfinity },
            ninth with { Count = 0 },
            ninth with { Count = 2 },
            ninth with { Min = 7 },
            ninth with { At = start.AddMilliseconds(-1) },
            ninth with { At = end },
            ninth with { At = points[7].At },
            ninth with { At = points[7].At.AddTicks(1) },
            ninth with { At = start.AddSeconds(6) }
        })
        {
            points[8] = invalid;
            var chart = new HistoryChart(new(HistoryResolution.Raw, points));
            Assert.IsNull(chart.PreviewCsv(start, end), invalid.ToString());
            Assert.IsNull(chart.ProjectChartCsv(start, end), invalid.ToString());
        }
    }

    [TestMethod]
    public void PreviewRefusesAnOversizeProjectionRatherThanSilentlyTruncating()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, Enumerable.Range(0, 10_001)
            .Select(i => new HistorySeriesPoint(start.AddMilliseconds(i), i, i, i)).ToArray()));
        Assert.IsNull(chart.PreviewCsv(start, start.AddMinutes(1)));
        Assert.IsNull(chart.ProjectChartCsv(start, start.AddMinutes(1)));
    }

    [TestMethod]
    public void ProjectionRejectsAnUnknownLevelOrInvertedBucket()
    {
        var start = DateTimeOffset.UnixEpoch;
        var unknown = new HistoryChart(new((HistoryResolution)42, [new(start, 1, 1, 1)]));
        var inverted = new HistoryChart(new(HistoryResolution.Hour, [new(start, 10, 5, 7, 3)]));
        Assert.IsNull(unknown.ProjectChartCsv(start, start.AddHours(1)));
        Assert.IsNull(inverted.ProjectChartCsv(start, start.AddHours(1)));
    }

    [TestMethod]
    [DataRow(HistoryResolution.Minute)]
    [DataRow(HistoryResolution.Hour)]
    public void AggregateBeyondPreviewRejectsImpossibleMeansButKeepsRoundingNoise(HistoryResolution resolution)
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddHours(9);
        var points = Enumerable.Range(0, 9)
            .Select(i => new HistorySeriesPoint(start.AddHours(i), 1, 2, 1.5, 2)).ToArray();
        foreach (var mean in new[] { 99d, -1d })
        {
            points[8] = points[8] with { Average = mean };
            var invalid = new HistoryChart(new(resolution, points));
            Assert.IsNull(invalid.PreviewCsv(start, end));
            Assert.IsNull(invalid.ProjectChartCsv(start, end));
        }

        var rounded = (0.1 + 0.1 + 0.1) / 3;
        points[8] = new(start.AddHours(8), 0.1, 0.1, rounded, 3);
        var chart = new HistoryChart(new(resolution, points));
        Assert.IsNotNull(chart.PreviewCsv(start, end));
        StringAssert.EndsWith(chart.ProjectChartCsv(start, end), ",3,,0.10000000000000002,0.1,0.1");
    }

    [TestMethod]
    public void FullProjectionAtTheLimitKeepsLargeFiniteNumbersAndFitsWithinTwoMiB()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Minute, Enumerable.Range(0, 10_000)
            .Select(i => new HistorySeriesPoint(start.AddMinutes(i), double.MinValue, double.MaxValue,
                -1.2345678901234567E+300, 12345678901234)).ToArray()));
        var csv = chart.ProjectChartCsv(start, start.AddMinutes(10_000));
        Assert.IsNotNull(csv);
        Assert.IsTrue(Encoding.UTF8.GetByteCount(csv) <= 2 * 1024 * 1024);
        Assert.AreEqual(10_001, csv.Split("\r\n").Length);
        StringAssert.EndsWith(csv, ",minute,0,12345678901234,,-1.2345678901234567E+300,-1.7976931348623157E+308,1.7976931348623157E+308");
    }

    [TestMethod]
    public void ProjectionMatchesPreviewAndPreservesGapsAcrossTheRepeatedLocalHour()
    {
        var before = new DateTimeOffset(2026, 10, 25, 2, 30, 0, 123, TimeSpan.FromHours(2));
        var after = before.ToOffset(TimeSpan.FromHours(1)).AddHours(1);
        var points = Enumerable.Range(0, 8)
            .Select(i => new HistorySeriesPoint(before.AddSeconds(i), i, i, i)).ToArray();
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            .. points, new(after, -5, -5, -5), new(after.AddSeconds(1), 0, 0, 0, BreakBefore: true)
        ]));
        var from = before.AddTicks(4567);
        var to = after.AddSeconds(2);
        var preview = chart.PreviewCsv(from, to);
        Assert.IsNotNull(preview);
        Assert.AreEqual(preview.Value.Csv +
            "\r\nchart.v1,2026-10-25T01:30:00.123Z,raw,1,1,-5,,," +
            "\r\nchart.v1,2026-10-25T01:30:01.123Z,raw,1,1,0,,,", chart.ProjectChartCsv(from, to));
        Assert.IsNull(chart.ProjectChartCsv(from.AddMilliseconds(1), to));
        Assert.IsNull(chart.ProjectChartCsv(from, after.AddSeconds(1).AddTicks(123)));
    }

    [TestMethod]
    public void PreviewShowsOnlyTheFirstEightPointsInUtcWithInvariantNumbersAndExplicitGaps()
    {
        var before = new DateTimeOffset(2026, 10, 25, 2, 30, 0, 123, TimeSpan.FromHours(2));
        var chart = new HistoryChart(new(HistoryResolution.Raw, Enumerable.Range(0, 10)
            .Select(i => new HistorySeriesPoint(before.AddHours(i), -1.5, -1.5, -1.5)).ToArray()));
        var preview = chart.PreviewCsv(before, before.AddHours(10));
        Assert.IsNotNull(preview);
        var lines = preview.Value.Csv.Split("\r\n");
        Assert.AreEqual(8, preview.Value.Shown);
        Assert.AreEqual(9, lines.Length);
        Assert.AreEqual("schema,at_utc,level,after_gap,samples,value,mean,min,max", lines[0]);
        Assert.AreEqual("chart.v1,2026-10-25T00:30:00.123Z,raw,0,1,-1.5,,,", lines[1]);
        Assert.AreEqual("chart.v1,2026-10-25T01:30:00.123Z,raw,1,1,-1.5,,,", lines[2]);
        Assert.AreEqual("chart.v1,2026-10-25T07:30:00.123Z,raw,1,1,-1.5,,,", lines[^1]);
    }

    [TestMethod]
    public void PreviewDefinesBucketColumnsAndRejectsOutOfRangeOrInvalidData()
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddMinutes(2);
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(start, 1, 4, 2.5, 6), new(start.AddMinutes(1), 1, 1, 1)
        ]));
        var preview = chart.PreviewCsv(start, end);
        Assert.IsNotNull(preview);
        Assert.AreEqual(2, preview.Value.Shown);
        StringAssert.Contains(preview.Value.Csv, ",minute,0,6,,2.5,1,4\r\n");
        StringAssert.EndsWith(preview.Value.Csv, ",minute,0,1,,1,1,1");
        Assert.IsNull(chart.PreviewCsv(start.AddMilliseconds(1), end));
        Assert.IsNull(chart.PreviewCsv(start, start.AddMinutes(1)));

        var invalid = new HistoryChart(new(HistoryResolution.Hour, [
            new(start, 0, double.PositiveInfinity, 1)
        ]));
        Assert.IsNull(invalid.PreviewCsv(start, end));
    }

    [TestMethod]
    public void PreviewMatchesMillisecondStoreBoundsForPartialBuckets()
    {
        var cut = new DateTimeOffset(2026, 10, 25, 12, 1, 2, 123, TimeSpan.Zero);
        var from = cut.AddTicks(4567);
        var to = from.AddHours(6);
        var first = new HistoryChart(new(HistoryResolution.Minute, [new(cut, 1, 3, 2, 5)]));
        var preview = first.PreviewCsv(from, to);
        Assert.IsNotNull(preview);
        StringAssert.Contains(preview.Value.Csv, "2026-10-25T12:01:02.123Z,minute");
        Assert.IsNull(first.PreviewCsv(from.AddMilliseconds(1), to));

        var atEnd = new HistoryChart(new(HistoryResolution.Raw, [new(cut.AddHours(6), 7, 7, 7)]));
        Assert.IsNull(atEnd.PreviewCsv(from, to));
    }

    [TestMethod]
    public void UserNumberFormatsCannotInjectFormulaCellsIntoThePreview()
    {
        var original = CultureInfo.CurrentCulture;
        var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        custom.NumberFormat.NegativeSign = "=SYNTHETIC,";
        custom.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = custom;
            var start = DateTimeOffset.UnixEpoch;
            var chart = new HistoryChart(new(HistoryResolution.Hour, [
                new(start, -5, 1, -2.25, 4, BreakBefore: true)
            ]));
            var preview = chart.PreviewCsv(start, start.AddHours(1));
            Assert.IsNotNull(preview);
            Assert.AreEqual("chart.v1,1970-01-01T00:00:00.000Z,hour,1,4,,-2.25,-5,1", preview.Value.Csv.Split("\r\n")[1]);
            Assert.AreEqual(preview.Value.Csv, chart.ProjectChartCsv(start, start.AddHours(1)));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [TestMethod]
    public void RepeatedLocalTimesKeepTheirDistinctOffsetsAndShowTheGap()
    {
        var before = new DateTimeOffset(2026, 10, 25, 0, 30, 0, 123, TimeSpan.Zero);
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(before, 42, 42, 42), new(before.AddHours(1), 55, 55, 55)
        ]));
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
        var first = chart.DescribePoint(0, "FPS", zone);
        var second = chart.DescribePoint(1, "FPS", zone);
        StringAssert.Contains(first, "2026-10-25 02:30:00.123 UTC+02:00");
        StringAssert.Contains(second, "2026-10-25 02:30:00.123 UTC+01:00");
        StringAssert.Contains(first, "1/2");
        StringAssert.Contains(second, "2/2");
        StringAssert.Contains(first, "FPS");
        Assert.IsFalse(first.Contains("gap"));
        StringAssert.Contains(second, "after gap");
    }

    [TestMethod]
    public void BucketReadoutDistinguishesPointOrdinalFromSampleCountAndDoesNotInventAUnit()
    {
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(DateTimeOffset.UnixEpoch, 3, 10, 5, 37)
        ]));
        var readout = chart.DescribePoint(0, null, TimeZoneInfo.Utc);
        foreach (var label in new[] { "1/1", "minute", "mean 5", "min 3", "max 10", "37 samples", "unit unknown" })
            StringAssert.Contains(readout, label);

        var sparse = new HistoryChart(new(HistoryResolution.Hour, [
            new(DateTimeOffset.UnixEpoch, 40, 40, 40)
        ]));
        var single = sparse.DescribePoint(0, "ms", TimeZoneInfo.Utc);
        StringAssert.Contains(single, "hour");
        StringAssert.Contains(single, "ms");
        StringAssert.Contains(single, "1 sample");
        Assert.IsFalse(single.Contains("1 samples"));
    }

    [TestMethod]
    public void RecordedSlowdownIdentifiesTheVisibleExtremesAndProjectsTheSameSessionToCsv()
    {
        var start = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero);
        var fps = new MetricId("game.fps.display");
        var frameTime = new MetricId("game.frametime.display");
        var registry = new MetricRegistry();
        Assert.IsTrue(registry.TryRegister(new(fps, "Displayed FPS", "rate", MetricValueKind.Double, unit: "FPS")));
        Assert.IsTrue(registry.TryRegister(new(frameTime, "Displayed frame time", "duration", MetricValueKind.Double, unit: "ms")));
        MetricSnapshot App(string name, int second) =>
            new(HistoryStore.SessionMetric, MetricValue.From(name), start.AddSeconds(second),
                MetricState.Fresh, MetricConfidence.Measured, "Windows");
        MetricSnapshot Sample(MetricId id, double? value, int second) =>
            new(id, value is double number ? MetricValue.From(number) : null, start.AddSeconds(second),
                value is null ? MetricState.Unavailable : MetricState.Fresh,
                value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, "PresentMon");

        var dir = Directory.CreateTempSubdirectory("cerith-slowdown-");
        try
        {
            var path = Path.Combine(dir.FullName, "history.db");
            using (var writer = HistoryStore.OpenWriter(path, registry))
                writer.Append([App("game-a", 1), Sample(fps, 60, 1), Sample(frameTime, 16, 1),
                    Sample(fps, 25, 2), Sample(frameTime, 40, 2),
                    Sample(fps, null, 3), Sample(frameTime, null, 3),
                    Sample(fps, 60, 4), Sample(frameTime, 16, 4),
                    App("game-b", 5), Sample(fps, 10, 5), Sample(frameTime, 100, 5)]);

            using var reader = HistoryStore.OpenReader(path);
            var end = start.AddSeconds(6);
            var game = reader.ReadRecentSessions(start, end, 5).Single(item => item.Label == "game-a");
            foreach (var (id, unit, baseline, slowdown, extreme) in new[]
            {
                (fps, "FPS", 60, 25, "Lowest in view"),
                (frameTime, "ms", 16, 40, "Highest in view")
            })
            {
                var metric = reader.ReadCatalog(numericOnly: true).Single(item => item.MetricId == id);
                var detail = reader.ReadSessionSeries(game, metric, start, end);
                Assert.IsNotNull(detail);
                Assert.AreEqual(unit, metric.Unit);
                var chart = new HistoryChart(detail.Series);
                StringAssert.Contains(chart.DescribePoint(1, metric.Unit, TimeZoneInfo.Utc), extreme);
                StringAssert.Contains(chart.DescribePoint(2, metric.Unit, TimeZoneInfo.Utc), "after gap");
                var csv = chart.ProjectChartCsv(detail.From, detail.ToExclusive);
                Assert.AreEqual(
                    "schema,at_utc,level,after_gap,samples,value,mean,min,max\r\n" +
                    $"chart.v1,2026-10-25T00:00:01.000Z,raw,0,1,{baseline},,,\r\n" +
                    $"chart.v1,2026-10-25T00:00:02.000Z,raw,0,1,{slowdown},,,\r\n" +
                    $"chart.v1,2026-10-25T00:00:04.000Z,raw,1,1,{baseline},,,", csv);
                Assert.AreEqual(csv, chart.PreviewCsv(detail.From, detail.ToExclusive)?.Csv);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    public void PinComparesRecentRecordedSeriesButNotAcrossAGapOrSessionHandoff()
    {
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var frame = new MetricId("game.frametime.display.interval");
        var gpu = new MetricId("gpu.0.usage");
        var registry = new MetricRegistry();
        Assert.IsTrue(registry.TryRegister(new(frame, "Display interval mean", "duration", MetricValueKind.Double, unit: "ms")));
        Assert.IsTrue(registry.TryRegister(new(gpu, "GPU use", "percentage", MetricValueKind.Double, unit: "%")));
        MetricSnapshot App(int ms, string name) =>
            new(HistoryStore.SessionMetric, MetricValue.From(name), start.AddMilliseconds(ms),
                MetricState.Fresh, MetricConfidence.Measured, "Windows");
        MetricSnapshot Sample(MetricId id, double? value, int ms, string source) =>
            new(id, value is double number ? MetricValue.From(number) : null, start.AddMilliseconds(ms),
                value is null ? MetricState.Unavailable : MetricState.Fresh,
                value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, source);
        var dir = Directory.CreateTempSubdirectory("cerith-history-pinned-");
        try
        {
            var path = Path.Combine(dir.FullName, "history.db");
            using (var writer = HistoryStore.OpenWriter(path, registry))
                writer.Append([App(0, "ExampleGame"),
                    Sample(frame, 80, 950, "PresentMon"), Sample(gpu, 25, 1000, "LibreHardwareMonitor"),
                    Sample(frame, 40, 1750, "PresentMon"), Sample(gpu, 90, 1800, "LibreHardwareMonitor"),
                    Sample(gpu, null, 2200, "LibreHardwareMonitor"), Sample(frame, 50, 2250, "PresentMon"),
                    Sample(gpu, 15, 2400, "LibreHardwareMonitor"), Sample(frame, 16, 2800, "PresentMon"),
                    App(3000, "OtherGame"), Sample(gpu, 100, 3000, "LibreHardwareMonitor")]);
            using var reader = HistoryStore.OpenReader(path);
            var end = start.AddSeconds(5);
            var game = reader.ReadRecentSessions(start, end, 5).Single(item => item.Label == "ExampleGame");
            var catalog = reader.ReadCatalog(numericOnly: true);
            var frames = reader.ReadSessionSeries(game, catalog.Single(item => item.MetricId == frame), start, end)!;
            var pin = new HistoryTimePin(game, frames.Series.Points[1].At);
            var other = reader.ReadSessionSeries(game, catalog.Single(item => item.MetricId == gpu), start, end)!;
            var chart = new HistoryChart(other.Series);
            Assert.AreEqual(start.AddMilliseconds(1750), pin.At);
            StringAssert.Contains(chart.DescribePinnedTime(pin.At, "%"), "90");
            StringAssert.Contains(chart.DescribePinnedTime(pin.At, "%"), "+50 ms");
            Assert.IsNull(chart.MatchPinnedTime(frames.Series.Points[2].At));
            Assert.IsNull(chart.MatchPinnedTime(frames.Series.Points[3].At));
            Assert.IsFalse(other.Series.Points.Any(point => point.Average == 100));
        }
        finally { dir.Delete(recursive: true); }
    }

    [TestMethod]
    public void BucketCanContainBothExtremesWhileInteriorAndFlatReadingsGetNoMarker()
    {
        var at = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(at, 10, 40, 25, 2), new(at.AddMinutes(1), 20, 25, 22.5, 2)
        ]));
        var first = chart.DescribePoint(0, "ms", TimeZoneInfo.Utc);
        StringAssert.Contains(first, "minute bucket");
        StringAssert.Contains(first, "Contains view minimum and maximum");
        Assert.IsFalse(chart.DescribePoint(1, "ms", TimeZoneInfo.Utc).Contains("view"));

        var flat = new HistoryChart(new(HistoryResolution.Raw, [
            new(at, 10, 10, 10), new(at.AddSeconds(1), 10, 10, 10)
        ]));
        Assert.IsFalse(flat.DescribePoint(1, "ms", TimeZoneInfo.Utc).Contains("view"));
    }

    [TestMethod]
    public void WeightsBySamplesPreservesExtremesAndSplitsMissingMinutes()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Minute, [
            new(start, 0, 40, 20, 3), new(start.AddMinutes(1), 60, 60, 60),
            new(start.AddMinutes(4), 40, 40, 40)
        ]));
        Assert.AreEqual(32d, chart.Mean, 0.0001);
        Assert.AreEqual((5L, 0d, 60d), (chart.Count, chart.Minimum, chart.Maximum));
        Assert.AreEqual(2, chart.Segments.Count);
        Assert.AreEqual(0..2, chart.Segments[0]);
        Assert.AreEqual(2..3, chart.Segments[1]);
        Assert.AreEqual(1, chart.Nearest(start.AddSeconds(50)));
        Assert.AreEqual(2, chart.Nearest(start.AddDays(1)));
    }

    [TestMethod]
    public void FirstReadingAfterAMissingStateReportsTheGapWithoutAnEmptySegment()
    {
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(DateTimeOffset.UnixEpoch, 4, 4, 4, BreakBefore: true)
        ]));

        StringAssert.Contains(chart.DescribePoint(0, "ms", TimeZoneInfo.Utc), "after gap");
        Assert.AreEqual(1, chart.Segments.Count);
        Assert.AreEqual(0..1, chart.Segments[0]);
    }

    [TestMethod]
    public void BreaksAtMissingStatesAndLongRawSilence()
    {
        var start = DateTimeOffset.UnixEpoch;
        var chart = new HistoryChart(new(HistoryResolution.Raw, [
            new(start, 1, 1, 1), new(start.AddSeconds(1), 2, 2, 2, BreakBefore: true),
            new(start.AddSeconds(2), 3, 3, 3), new(start.AddMinutes(1), 4, 4, 4)
        ]));
        Assert.AreEqual(3, chart.Segments.Count);
        Assert.AreEqual(1..3, chart.Segments[1]);
        StringAssert.Contains(chart.DescribePoint(1, "ms", TimeZoneInfo.Utc), "after gap");
        Assert.IsFalse(chart.DescribePoint(2, "ms", TimeZoneInfo.Utc).Contains("gap"));
    }
}
