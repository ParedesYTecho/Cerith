#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class ThresholdPresetTests
{
    private static readonly MetricId Load = new("cpu.load");
    private readonly string _local = Directory.CreateTempSubdirectory("cerith-thresholds-").FullName;
    private string FileName => Path.Combine(_local, "Cerith", "threshold-preview.json");

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_local, recursive: true);

    [TestMethod]
    public void OnlyExplicitSavePersistsAndReopeningHasNoEvidenceOrCooldown()
    {
        var empty = ThresholdPresets.Load(_local)!;
        Assert.IsNull(empty.Find(Load));
        var preset = new ThresholdPreset(85, 44, 13);
        var preview = preset.Start(Load);
        var descriptor = new MetricDescriptor(Load, "label-canary", "percentage", MetricValueKind.Double, unit: "%");
        var noon = new DateTimeOffset(2026, 2, 5, 12, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 2, 5, 12, 0, 0)));
        string Read(ThresholdPreview session, int second)
        {
            var at = noon.AddSeconds(second);
            return session.Observe(descriptor, new(Load, MetricValue.From(93d), at, MetricState.Fresh,
                MetricConfidence.Measured, "source-canary"), at, TimeSpan.FromSeconds(second));
        }
        for (int i = 0; i < 5; i++) Read(preview, i);
        Assert.StartsWith("Matched.", Read(preview, 5));
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(FileName)));
        empty.Save(Load, preset);

        var reopened = ThresholdPresets.Load(_local)!.Find(Load);
        Assert.AreEqual(preset, reopened);
        var fresh = reopened!.Start(Load);
        Assert.IsFalse(fresh.HasEvidence);
        Assert.AreEqual("Holding. 0 of 5 s.", Read(fresh, 6));
        Assert.IsTrue(fresh.IsQuiet(noon.AddHours(10)));
        Assert.IsTrue(fresh.IsQuiet(noon.AddHours(-6)));
        Assert.IsFalse(fresh.IsQuiet(noon.AddHours(-5.5)));
        Assert.IsTrue(JsonElement.DeepEquals(
            JsonSerializer.Deserialize<JsonElement>("""{"version":1,"presets":{"cpu.load":{"threshold":85,"from":44,"until":13}}}"""),
            JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(FileName))));
        Assert.IsFalse(File.Exists(Path.Combine(_local, "Cerith", "sources.json")));
    }

    [TestMethod]
    public void ReplaceAndForgetOnlyChangeTheExactMetric()
    {
        var other = new MetricId("CPU.load");
        var first = ThresholdPresets.Load(_local)!.Save(Load, new(5, 47, 0));
        var second = first.Save(other, new(100));
        var third = second.Save(Load, new(50));
        Assert.AreEqual(new ThresholdPreset(50), ThresholdPresets.Load(_local)!.Find(Load));
        third.Save(Load, null);
        var restored = ThresholdPresets.Load(_local)!;
        Assert.IsNull(restored.Find(Load));
        Assert.AreEqual(new ThresholdPreset(100), restored.Find(other));
        restored.Save(other, null);
        Assert.IsNull(ThresholdPresets.Load(_local)!.Find(other));
    }

    [TestMethod]
    [DataRow(4, null, null)]
    [DataRow(101, null, null)]
    [DataRow(80, 4, 4)]
    [DataRow(80, null, 2)]
    [DataRow(80, 0, null)]
    [DataRow(80, -1, 0)]
    [DataRow(80, 0, 48)]
    public void InvalidDraftCannotBeSavedOrStarted(int level, int? from, int? until)
    {
        var draft = new ThresholdPreset(level, from, until);
        var empty = ThresholdPresets.Load(_local)!;
        Assert.Throws<InvalidDataException>(() => empty.Save(Load, draft));
        Assert.Throws<InvalidDataException>(() => draft.Start(Load));
        Assert.IsFalse(File.Exists(FileName));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("""{"version":2,"presets":{}}""")]
    [DataRow("""{"version":1,"presets":{},"alert":true}""")]
    [DataRow("""{"version":1,"presets":{"a":{"threshold":80},"a":{"threshold":90}}}""")]
    [DataRow("""{"version":1,"presets":{"a":{"threshold":90,"threshold":81}}}""")]
    [DataRow("""{"version":1,"presets":{"a":{"threshold":90,"from":2}}}""")]
    [DataRow("""{"version":1,"presets":{"a":{"threshold":90,"alert":true}}}""")]
    [DataRow("""{"version":1,"presets":{"":{"threshold":90}}}""")]
    [DataRow("""{"version":1,"presets":{"a\u0000b":{"threshold":90}}}""")]
    [DataRow("""{"version":1,"presets":{"cpu.load":{"threshold":85},"cpu\u002eload":{"threshold":90}}}""")]
    [DataRow("""{"version":1,"presets":{"a":null}}""")]
    [DataRow("""{"version":1,"presets":{"a":{"threshold":102}}}""")]
    public void InvalidOrNewerStorageIsNotReplaced(string json)
    {
        var before = ThresholdPresets.Load(_local)!;
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        File.WriteAllText(FileName, json);
        Assert.IsNull(ThresholdPresets.Load(_local));
        Assert.Throws<IOException>(() => before.Save(Load, new(80)));
        Assert.AreEqual(json, File.ReadAllText(FileName));
    }

    [TestMethod]
    public void StaleEditorsCannotReplaceAnotherSaveAndBusyWriterBlocksPublication()
    {
        var before = ThresholdPresets.Load(_local)!;
        var saved = before.Save(Load, new(95));
        Assert.Throws<IOException>(() => before.Save(Load, new(80)));
        var newer = saved.Save(Load, new(90));
        Assert.Throws<IOException>(() => saved.Save(Load, null));
        using (File.Open(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => newer.Save(Load, new(75)));
        Assert.AreEqual(new ThresholdPreset(90), ThresholdPresets.Load(_local)!.Find(Load));
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(FileName)!, "*.tmp"));
    }

    [TestMethod]
    public void FullStorageRejectsNewKeysWithoutEvictingAnotherMetric()
    {
        var records = new Dictionary<string, object>();
        for (int i = 0; i < 64; i++) records.Add($"metric.{i}", new { threshold = 50 });
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var json = JsonSerializer.Serialize(new { version = 1, presets = records });
        File.WriteAllText(FileName, json);
        var full = ThresholdPresets.Load(_local)!;
        Assert.Throws<InvalidDataException>(() => full.Save(Load, new(80)));
        Assert.AreEqual(json, File.ReadAllText(FileName));
        full.Save(new MetricId("metric.0"), null).Save(Load, new(80));
        Assert.AreEqual(new ThresholdPreset(50), ThresholdPresets.Load(_local)!.Find(new MetricId("metric.63")));
    }

    [TestMethod]
    public void UnexpectedLockDirectoryIsNotOpenedAsAFile()
    {
        var before = ThresholdPresets.Load(_local)!;
        Directory.CreateDirectory(FileName + ".lock");
        Assert.Throws<InvalidDataException>(() => before.Save(Load, new(80)));
        Assert.IsTrue(Directory.Exists(FileName + ".lock"));
        Assert.IsFalse(File.Exists(FileName));
    }

    [TestMethod]
    public void BoundTheInputAndRejectRelativeStorage()
    {
        Assert.IsNull(ThresholdPresets.Load("relative"));
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var json = """{"version":1,"presets":{}}""".PadRight(65537);
        File.WriteAllText(FileName, json);
        Assert.IsNull(ThresholdPresets.Load(_local));
        Assert.AreEqual(json, File.ReadAllText(FileName));
    }
}
