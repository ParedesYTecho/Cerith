#nullable enable

using System;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ThresholdAlertTests
{
    private static readonly MetricDescriptor Percent =
        new(new MetricId("example.load"), "CPU Usage", "percentage", MetricValueKind.Double, unit: "%");

    private static DateTimeOffset At(int second) => DateTimeOffset.UnixEpoch.AddSeconds(second);

    private static DateTimeOffset? Read(ThresholdAlert alert, DateTimeOffset at, double value = 80,
        DateTimeOffset? now = null, MetricState state = MetricState.Fresh)
    {
        var received = now ?? at;
        return alert.Observe(Percent, new(Percent.Id, MetricValue.From(value), at, state, MetricConfidence.Measured),
            received, received - DateTimeOffset.UnixEpoch);
    }

    [TestMethod]
    public void AlertIsOffUntilExplicitlyArmedAndNeverUsesEarlierReadings()
    {
        var alert = new ThresholdAlert(Percent.Id);
        for (int i = 0; i <= 5; i++) Assert.IsNull(Read(alert, At(i), value: 100));
        Assert.IsNull(alert.Armed);
        var draft = new ThresholdPreset(80);
        alert.Configure(draft, At(10));
        Assert.AreEqual(draft, alert.Armed);
        Assert.IsNull(Read(alert, At(9), now: At(10)));
        Assert.IsNull(Read(alert, At(10)));
        Assert.IsNull(Read(alert, At(11)));
        Assert.IsNull(Read(alert, At(10), now: At(12)));
        for (int i = 12; i <= 16; i++) Assert.IsNull(Read(alert, At(i)));
        Assert.AreEqual(At(17), Read(alert, At(17)));
    }

    [TestMethod]
    public void LastEvaluationExplainsNonMatchesWithoutReplayingAnAlert()
    {
        var alert = new ThresholdAlert(Percent.Id);
        alert.Configure(new(80), At(0));
        Assert.IsNull(alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(0)));
        Assert.AreEqual("Waiting for a reading.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(1), value: 79));
        Assert.AreEqual("Ready. Below the threshold.", alert.LastEvaluation);
        for (int i = 2; i < 7; i++) Assert.IsNull(Read(alert, At(i)));
        Assert.AreEqual("Holding. 4 of 5 s.", alert.LastEvaluation);
        Assert.AreEqual(At(7), Read(alert, At(7)));
        Assert.AreEqual("Matched. Hold completed.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(8)));
        Assert.AreEqual("Matched. Still above the clear level.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(9), value: 75));
        Assert.AreEqual("Cooling down. 28 s left.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(10), state: MetricState.Stale));
        Assert.AreEqual("Stale. Waiting for fresh data.", alert.LastEvaluation);
        alert.Configure(null, At(11));
        Assert.IsNull(Read(alert, At(12)));
        Assert.IsNull(alert.LastEvaluation);
        alert.Configure(new(95), At(13));
        Assert.IsNull(alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(14)));
        Assert.AreEqual("Ready. Below the threshold.", alert.LastEvaluation);
    }

    [TestMethod]
    public void RepeatedAndMissingUpdatesExplainInterruptedHoldsAtTheSameValue()
    {
        var alert = new ThresholdAlert(Percent.Id);
        alert.Configure(new(80), At(0));
        Assert.IsNull(Read(alert, At(1)));
        Assert.IsNull(Read(alert, At(3)));
        Assert.AreEqual("Holding. 2 of 5 s.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(3), now: At(4)));
        Assert.AreEqual("Repeated or out-of-order reading.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(5)));
        Assert.AreEqual("Holding. 0 of 5 s.", alert.LastEvaluation);
        Assert.IsNull(alert.Observe(Percent, null, At(6), TimeSpan.FromSeconds(6)));
        Assert.AreEqual("Waiting for a reading.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, At(7)));
        Assert.AreEqual("Holding. 0 of 5 s.", alert.LastEvaluation);
    }

    [TestMethod]
    public void EmitsOneAlertPerMatchAndKeepsTheOriginalCooldown()
    {
        var alert = new ThresholdAlert(Percent.Id);
        alert.Configure(new(80), At(0));
        for (int i = 1; i < 6; i++) Assert.IsNull(Read(alert, At(i)));
        Assert.AreEqual(At(6), Read(alert, At(6)));
        Assert.IsNull(Read(alert, At(7), value: 75.01));
        Assert.IsNull(Read(alert, At(8), value: 75));
        for (int i = 9; i <= 40; i++) Assert.IsNull(Read(alert, At(i)));
        Assert.AreEqual(At(41), Read(alert, At(41)));
        Assert.IsNull(Read(alert, At(41), now: At(42)));
        for (int i = 42; i <= 70; i++) Assert.IsNull(Read(alert, At(i)));
    }

    [TestMethod]
    public void StaleOldAndRevokedReadingsCannotFinishOrResumeAHold()
    {
        var alert = new ThresholdAlert(Percent.Id);
        alert.Configure(new(80), At(0));
        foreach (int i in new[] { 1, 3, 5 }) Assert.IsNull(Read(alert, At(i)));
        Assert.IsNull(Read(alert, At(6), now: At(9)));
        foreach (int i in new[] { 10, 12, 14 }) Assert.IsNull(Read(alert, At(i)));
        Assert.IsNull(Read(alert, At(15), state: MetricState.Stale));
        foreach (int i in new[] { 16, 18, 20 }) Assert.IsNull(Read(alert, At(i)));
        Assert.IsNull(alert.Observe(Percent, null, At(21), TimeSpan.FromSeconds(21)));
        Assert.IsNull(Read(alert, At(22)));
        alert.Configure(null, At(23));
        Assert.IsNull(alert.Armed);
        for (int i = 23; i <= 30; i++) Assert.IsNull(Read(alert, At(i)));
        alert.Configure(new(80), At(31));
        for (int i = 32; i <= 36; i++) Assert.IsNull(Read(alert, At(i)));
        Assert.AreEqual(At(37), Read(alert, At(37)));
    }

    [TestMethod]
    public void QuietHoursBreakAnInProgressHoldAndRequireNewEvidenceAfterwards()
    {
        var alert = new ThresholdAlert(Percent.Id);
        var startLocal = new DateTime(2026, 1, 14, 22, 0, 0);
        var endLocal = startLocal.AddHours(9);
        var start = new DateTimeOffset(startLocal, TimeZoneInfo.Local.GetUtcOffset(startLocal));
        var end = new DateTimeOffset(endLocal, TimeZoneInfo.Local.GetUtcOffset(endLocal));
        alert.Configure(new(80, 44, 14), start.AddSeconds(-6));
        for (int i = -5; i < 0; i++) Assert.IsNull(Read(alert, start.AddSeconds(i)));
        Assert.IsNull(Read(alert, start));
        Assert.AreEqual("Quiet hours. Reading skipped.", alert.LastEvaluation);
        Assert.IsNull(Read(alert, end.AddSeconds(-1), now: end));
        for (int i = 0; i < 5; i++) Assert.IsNull(Read(alert, end.AddSeconds(i)));
        Assert.AreEqual(end.AddSeconds(5), Read(alert, end.AddSeconds(5)));
    }
}
