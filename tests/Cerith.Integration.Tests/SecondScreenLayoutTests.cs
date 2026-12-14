#nullable enable
using System;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class SecondScreenLayoutTests
{
    [TestMethod]
    public void SameWidthCanFeatureBesideOrAboveWithoutLosingTheFirstMetric()
    {
        var wide = SecondScreenLayout.Measure(1000, 480, 4);
        var tall = SecondScreenLayout.Measure(1000, 1720, 4);
        Assert.IsTrue(wide.Beside);
        Assert.IsFalse(tall.Beside);
        Assert.IsTrue(tall.PrimaryWidth > wide.PrimaryWidth);
        Assert.IsTrue(tall.PrimarySize > wide.PrimarySize);
        Assert.IsFalse(SecondScreenLayout.Measure(1000, 480, 1).Beside);
        Assert.AreEqual(0, SecondScreenLayout.Measure(1000, 480, 1).Columns);
    }

    [TestMethod]
    public void AvailableSpaceAndDensityDetermineSupportingColumns()
    {
        var single = SecondScreenLayout.Measure(320, 220, 16);
        var wall = SecondScreenLayout.Measure(1880, 960, 16);
        Assert.AreEqual(1, single.Columns);
        Assert.IsTrue(wall.Columns >= 2);
        Assert.IsTrue(wall.PrimarySize > single.PrimarySize);
        Assert.IsTrue(wall.Columns > SecondScreenLayout.Measure(1880, 960, 4).Columns);
        Assert.IsTrue(SecondScreenLayout.Measure(8000, 2000, 2).Width < 1800);
    }

    [TestMethod]
    public void TallPanelAlignsEveryReadingOnOneColumn()
    {
        var portrait = SecondScreenLayout.Measure(680, 1028, 4);
        Assert.AreEqual(1, portrait.Columns);
        Assert.AreEqual(portrait.PrimaryWidth, portrait.ShelfWidth);
        Assert.AreEqual(656d, portrait.Width);
    }

    [TestMethod]
    public void ShortStackPrioritizesTheNextReadingOverTheMainTrace()
    {
        Assert.IsFalse(SecondScreenLayout.Measure(320, 238, 4).ShowLeadTrace);
        Assert.IsTrue(SecondScreenLayout.Measure(380, 362, 4).ShowLeadTrace);
        Assert.IsTrue(SecondScreenLayout.Measure(320, 238, 1).ShowLeadTrace);
        Assert.IsTrue(SecondScreenLayout.Measure(1000, 238, 4).ShowLeadTrace);
    }

    [TestMethod]
    public void WidthIsBoundedAtCommonSizesAndDpiIncludingPortrait()
    {
        foreach (var (w, h) in new[] { (360, 340), (420, 464), (1080, 1920), (1920, 1080), (2560, 1440), (3440, 1440) })
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        foreach (int count in new[] { 1, 2, 4, 9, 16 })
        {
            double width = Math.Max(320, w / scale - 40);
            var layout = SecondScreenLayout.Measure(width, Math.Max(200, h / scale - 112), count);
            Assert.IsTrue(layout.Width <= width && layout.Width >= layout.PrimaryWidth);
            Assert.IsTrue(layout.PrimarySize > layout.OtherSize);
            Assert.IsTrue(layout.Columns <= count - 1);
            if (count > 1)
            {
                Assert.IsTrue(layout.Columns > 0);
                var ceiling = !layout.Beside && layout.Columns == 1 ? layout.PrimaryWidth : 560;
                Assert.IsTrue(layout.OtherWidth >= 240 && layout.OtherWidth <= ceiling);
            }
        }
    }

    [TestMethod]
    public void LongPreciseValuesCanShrinkButNeverChangeTheConfiguredFormat()
    {
        double ordinary = SecondScreenLayout.ValueSize(160, 740, "100.0", " %");
        Assert.AreEqual(ordinary, SecondScreenLayout.ValueSize(160, 740, "0.0", " %"));
        Assert.AreEqual(160d, ordinary);
        Assert.IsTrue(SecondScreenLayout.ValueSize(160, 740, "99.99999999999999", " %") < ordinary);
        Assert.IsTrue(SecondScreenLayout.ValueSize(68, 308, new string('9', 160), " requests") >= 20);
    }
}
