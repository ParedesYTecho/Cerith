#nullable enable

using System;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ThresholdPreviewTests
{
    private static readonly MetricDescriptor Percent =
        new(new MetricId("example.load"), "Load", "percentage", MetricValueKind.Double, unit: "%");
    private readonly ThresholdPreview _preview = new(Percent.Id, 80);
    private static DateTimeOffset At(double s) => DateTimeOffset.UnixEpoch.AddSeconds(s);
    private string Read(double seconds, double value = 80, double? elapsed = null, double? now = null, string source = "a") =>
        _preview.Observe(Percent, new(Percent.Id, MetricValue.From(value), At(seconds), MetricState.Fresh,
            MetricConfidence.Measured, source), At(now ?? seconds), TimeSpan.FromSeconds(elapsed ?? seconds));

    [TestMethod]
    public void HoldHysteresisAndCooldownUseBoundariesNotFrameCounts()
    {
        Read(0);
        Read(1);
        Read(3);
        Assert.AreEqual("Holding. 4 of 5 s.", Read(4.99));
        Assert.AreEqual("Matched. Hold completed.", Read(5));
        Assert.AreEqual("Matched. Still above the clear level.", Read(6, 75.01));
        Assert.AreEqual("Cooling down. 28 s left.", Read(7, 75));
        Assert.AreEqual("Cooling down. 27 s left.", Read(8));
        Assert.IsTrue(_preview.Expire(At(11), TimeSpan.FromSeconds(11)));
        Assert.AreEqual("Cooling down. 1 s left.", Read(34.9));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(35));
        Read(37);
        Read(39);
        Assert.AreEqual("Matched. Hold completed.", Read(40));
    }

    [TestMethod]
    public void LateFrameCannotBeatExpiryWhenTheUiTimerIsDelayed()
    {
        static string Replay(bool tick)
        {
            var preview = new ThresholdPreview(Percent.Id, 80);
            string Observe(double at, double now) => preview.Observe(Percent,
                new(Percent.Id, MetricValue.From(80d), At(at), MetricState.Fresh, MetricConfidence.Measured),
                At(now), TimeSpan.FromSeconds(now));

            for (int i = 0; i <= 3; i++) Observe(i * 1.5, i * 1.6);
            // The previous sample is 2.1 s old, despite delivery gaps of at most 1.8 s.
            if (tick) Assert.IsTrue(preview.Expire(At(6.6), TimeSpan.FromSeconds(6.6)));
            return Observe(6, 6.6);
        }

        Assert.AreEqual("Holding. 0 of 5 s.", Replay(true));
        Assert.AreEqual(Replay(true), Replay(false));
    }

    [TestMethod]
    public void HoldNeedsBothSourceAndDeliveryTime()
    {
        for (int i = 0; i <= 5; i++)
            Assert.StartsWith("Holding.", Read(i, elapsed: i * .8));
        Assert.StartsWith("Matched.", Read(6, elapsed: 5));
        var preview = new ThresholdPreview(Percent.Id, 80);
        for (int i = 0; i <= 5; i++)
            Assert.StartsWith("Holding.", preview.Observe(Percent,
                new(Percent.Id, MetricValue.From(80d), At(i * .8), MetricState.Fresh, MetricConfidence.Measured),
                At(i), TimeSpan.FromSeconds(i)));
    }

    [TestMethod]
    [DataRow(MetricState.Stale)]
    [DataRow(MetricState.Stopped)]
    [DataRow(MetricState.Unavailable)]
    [DataRow(MetricState.Unlimited)]
    [DataRow(MetricState.Error)]
    public void NonFreshStatesExplainTheBreakAndNeverMatch(MetricState state)
    {
        Read(0); Read(2); Read(4);
        var sample = new MetricSnapshot(Percent.Id, state == MetricState.Stale ? MetricValue.From(100d) : null,
            At(4), state, MetricConfidence.Unknown);
        Assert.StartsWith(state.ToString(), _preview.Observe(Percent, sample, At(5), TimeSpan.FromSeconds(5)));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(6));
    }

    [TestMethod]
    public void ZeroIsMeasuredButInvalidOrEstimatedValuesAreNotEvidence()
    {
        Assert.StartsWith("Ready.", Read(0, 0));
        Assert.StartsWith("Invalid", Read(1, double.NaN));
        Assert.StartsWith("Invalid", Read(2, 100.1));
        Assert.StartsWith("Estimated", _preview.Observe(Percent,
            new(Percent.Id, MetricValue.From(99d), At(3), MetricState.Fresh, MetricConfidence.Estimated),
            At(3), TimeSpan.FromSeconds(3)));
        Assert.StartsWith("Reading outside", Read(4, now: 3.99));
        Assert.StartsWith("Reading outside", Read(5, now: 7.01));
        Assert.StartsWith("Waiting", _preview.Observe(Percent, null, At(8), TimeSpan.FromSeconds(8)));
    }

    [TestMethod]
    public void GapsDisconnectsSourceSwitchesAndClockStepsBreakContinuity()
    {
        Read(0); Read(2); Read(4);
        Assert.AreEqual("Holding. 0 of 5 s.", Read(5, source: "other"));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(6));
        Read(7);
        Assert.StartsWith("Repeated", Read(7));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(8));
        Assert.StartsWith("Repeated", Read(7, elapsed: 9));
        Read(10);
        Assert.AreEqual("Holding. 0 of 5 s.", Read(13, elapsed: 11));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(14, elapsed: 14));
        Read(16);
        Assert.IsFalse(_preview.Expire(At(18), TimeSpan.FromSeconds(18)));
        Assert.IsTrue(_preview.Expire(At(18.001), TimeSpan.FromSeconds(18.001)));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(3600));
        Read(3601);
        _preview.Observe(null, null, At(3602), TimeSpan.FromSeconds(3602));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(3603));
        Assert.StartsWith("Ready", Read(3604, 79.99));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(3605));
    }

    [TestMethod]
    public void ChangingOrLosingTheReportedWindowDoesNotCompleteOrExtendAMatch()
    {
        string Sample(int s, int? hours) => _preview.Observe(Percent,
            new(Percent.Id, MetricValue.From(80d), At(s), MetricState.Fresh, MetricConfidence.Measured)
            {
                WindowDuration = hours is { } h ? TimeSpan.FromHours(h) : null
            }, At(s), TimeSpan.FromSeconds(s));

        Sample(0, 5); Sample(2, 5); Sample(4, 5);
        Assert.AreEqual("Holding. 0 of 5 s.", Sample(5, 168));
        Sample(7, 168); Sample(9, 168);
        Assert.AreEqual("Holding. 0 of 5 s.", Sample(10, null));
        Sample(12, null); Sample(14, null);
        Assert.AreEqual("Holding. 0 of 5 s.", Sample(15, 5));
        Sample(17, 5); Sample(19, 5);
        Assert.AreEqual("Matched. Hold completed.", Sample(20, 5));
        Assert.AreEqual("Cooling down. 29 s left.", Sample(21, 168));
    }

    [TestMethod]
    public void OvernightSilenceChecksBothObservationAndDeliveryInLocalTime()
    {
        var plusOne = TimeZoneInfo.CreateCustomTimeZone("Example", TimeSpan.FromHours(1), "Example", "Example");
        var preview = new ThresholdPreview(Percent.Id, 80, new(new(22, 0), new(7, 30), plusOne));
        var start = At(21 * 3600);
        var end = start.AddHours(9.5);
        string Sample(DateTimeOffset at, int lag = 0) => preview.Observe(Percent,
            new(Percent.Id, MetricValue.From(80d), at, MetricState.Fresh, MetricConfidence.Measured),
            at.AddSeconds(lag), at.AddSeconds(lag) - At(0));

        for (int i = -6; i < -1; i++) Assert.StartsWith("Holding.", Sample(start.AddSeconds(i)));
        // An earlier sample delivered exactly at quiet start cannot finish the hold.
        Assert.StartsWith("Quiet hours.", Sample(start.AddSeconds(-1), lag: 1));
        Assert.IsFalse(preview.HasEvidence);
        Assert.StartsWith("Quiet hours.", Sample(start));
        Assert.StartsWith("Quiet hours.", Sample(start.AddHours(4)));
        Assert.StartsWith("Quiet hours.", Sample(end.AddSeconds(-1), lag: 1));
        Assert.AreEqual("Holding. 0 of 5 s.", Sample(end));
        for (int i = 1; i < 5; i++) Sample(end.AddSeconds(i));
        Assert.AreEqual("Matched. Hold completed.", Sample(end.AddSeconds(5)));
    }

    [TestMethod]
    public void QuietStartClearsAMatchEvenWithoutFreshInputOrATimelyTick()
    {
        foreach (bool tick in new[] { true, false })
        {
            var preview = new ThresholdPreview(Percent.Id, 80, new(new(1, 0), new(2, 0), TimeZoneInfo.Utc));
            string Sample(int s) => preview.Observe(Percent,
                new(Percent.Id, MetricValue.From(80d), At(s), MetricState.Fresh, MetricConfidence.Measured),
                At(s), TimeSpan.FromSeconds(s));
            for (int i = 3594; i < 3599; i++) Sample(i);
            Assert.StartsWith("Matched.", Sample(3599));
            if (tick)
            {
                Assert.IsTrue(preview.Expire(At(3600), TimeSpan.FromSeconds(3600)));
                Assert.IsFalse(preview.HasEvidence);
            }
            Assert.StartsWith("Quiet hours.", Sample(3600));
            Assert.IsFalse(preview.HasEvidence);
            Assert.AreEqual("Holding. 0 of 5 s.", Sample(7200));
        }
    }

    [TestMethod]
    public void LocalQuietHoursApplyToBothRepeatedHoursAndNotToASkippedHour()
    {
        // A synthetic time zone: local 02:00 jumps to 03:00 in March, and repeats in October.
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(DateTime.MinValue.AddHours(2), 3, 29),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(DateTime.MinValue.AddHours(3), 10, 25));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Example", TimeSpan.FromHours(1),
            "Example", "Example", "Example DST", [rule]);
        var preview = new ThresholdPreview(Percent.Id, 80, new(new(2, 0), new(3, 0), zone));
        string Sample(int m, int d, int h)
        {
            var at = new DateTimeOffset(2026, m, d, h, 0, 0, TimeSpan.Zero);
            return preview.Observe(Percent,
                new(Percent.Id, MetricValue.From(80d), at, MetricState.Fresh, MetricConfidence.Measured), at, at - At(0));
        }
        Assert.StartsWith("Holding.", Sample(3, 29, 0));
        Assert.StartsWith("Holding.", Sample(3, 29, 1));
        Assert.StartsWith("Quiet hours.", Sample(10, 25, 0));
        Assert.StartsWith("Quiet hours.", Sample(10, 25, 1));
        Assert.StartsWith("Holding.", Sample(10, 25, 2));
    }

    [TestMethod]
    public void EqualQuietBoundsAreInvalidAndDisabledSilenceDoesNotSuppressReadings()
    {
        Assert.Throws<ArgumentException>(() => new ThresholdPreview(Percent.Id, 80,
            new(new(8, 0), new(8, 0), TimeZoneInfo.Utc)));
        for (int i = 0; i < 5; i++) Read(i);
        Assert.AreEqual("Matched. Hold completed.", Read(5));
    }

    [TestMethod]
    public void ChecksCompatibilityAndStartsEachNewPreviewEmpty()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThresholdPreview(Percent.Id, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThresholdPreview(Percent.Id, 101));
        var other = new MetricDescriptor(new MetricId("example.other"), "Load", "percentage", MetricValueKind.Double, unit: "%");
        Assert.IsFalse(ThresholdPreview.Supports(null));
        Assert.IsFalse(ThresholdPreview.Supports(new(Percent.Id, "Load", "percentage", MetricValueKind.Double, unit: "V")));
        Assert.IsFalse(ThresholdPreview.Supports(new(Percent.Id, "Rate", "rate", MetricValueKind.Double, unit: "%")));
        Read(0); Read(2); Read(4);
        var sample = new MetricSnapshot(Percent.Id, MetricValue.From(80d), At(5), MetricState.Fresh, MetricConfidence.Measured);
        Assert.StartsWith("Incompatible", _preview.Observe(other, sample, At(5), TimeSpan.FromSeconds(5)));
        Assert.AreEqual("Holding. 0 of 5 s.", Read(6));
        var reopened = new ThresholdPreview(Percent.Id, 80);
        Assert.AreEqual("Holding. 0 of 5 s.", reopened.Observe(Percent, sample, At(5), TimeSpan.Zero));
    }
}
