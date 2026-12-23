#nullable enable
using System;
using System.Linq;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class CardLayoutTests
{
    // A game, the PC and a graphics card, then four AI sources.
    private static readonly double[] Cards = [125, 92, 128, 156, 96, 96, 40];
    // The same cards with the larger numbers of the dashboard.
    private static readonly double[] Large = [142, 122, 176, 171, 104, 104, 40];

    [TestMethod]
    [DataRow(200, 1)]
    [DataRow(619, 1)]
    [DataRow(620, 2)]
    [DataRow(936, 3)]
    public void TheWidgetKeepsTheSizeOfItsCardsAndAddsColumnsAsTheyFit(double width, int columns)
    {
        var layout = CardLayout.Fit(width, 0, Cards);
        Assert.AreEqual((columns, 1d), (layout.Columns.Count, layout.Scale));
        Assert.AreEqual(Cards.Length, layout.Columns.Sum());
    }

    [TestMethod]
    public void ColumnsKeepTheReadingOrderAndEndAsLevelAsItAllows()
    {
        CollectionAssert.AreEqual(new[] { 3, 4 }, CardLayout.Fit(620, 0, Cards).Columns.ToArray());
        CollectionAssert.AreEqual(new[] { 1, 3 }, CardLayout.Fit(620, 0, new double[] { 300, 90, 90, 90 }).Columns.ToArray());
        // The column with one tall card sets the height; the gaps count.
        Assert.AreEqual(300, CardLayout.Tallest([300, 90, 90, 90], [1, 3]));
        Assert.AreEqual(286, CardLayout.Tallest([200, 90, 90, 90], [1, 3]));
    }

    [TestMethod]
    public void TheDashboardFillsItsRoomWithoutCuttingACard()
    {
        for (double width = 320; width <= 3840; width += 176)
            for (double height = 240; height <= 2100; height += 124)
            {
                var layout = CardLayout.Fit(width, height, Large);
                var where = $"{width}x{height}: {string.Join('+', layout.Columns)} at {layout.Scale}";
                Assert.AreEqual(Large.Length, layout.Columns.Sum(), where);
                Assert.IsTrue(layout.Scale is >= 1 and <= 4, where);
                Assert.IsTrue(CardLayout.Width(layout.Columns.Count, layout.ColumnWidth) * layout.Scale <= width, where);
                if (layout.Scale > 1) Assert.IsTrue(CardLayout.Tallest(Large, layout.Columns) * layout.Scale <= height, where);
                Assert.IsTrue(layout.ColumnWidth <= 620, "a value stays near its label; " + where);
                // Several columns are there only because one would leave the cards smaller.
                if (layout.Scale > 1 && layout.Columns.Count > 1)
                    Assert.IsTrue(layout.Scale > Math.Min(width / CardLayout.RoomyWidth, height / CardLayout.Tallest(Large, [Large.Length])), where);
            }
    }

    [TestMethod]
    public void TheShapeOfTheDisplayDecidesTheColumns()
    {
        CollectionAssert.AreEqual(new[] { 7 }, CardLayout.Fit(1040, 1826, Large).Columns.ToArray(), "upright");
        CollectionAssert.AreEqual(new[] { 3, 4 }, CardLayout.Fit(1880, 986, Large).Columns.ToArray(), "wide");
        CollectionAssert.AreEqual(new[] { 3, 4 }, CardLayout.Fit(3800, 2106, Large).Columns.ToArray(), "4K at 100% scaling");
        Assert.IsTrue(CardLayout.Fit(3800, 400, Large).Columns.Count > 2, "a strip");
        // With few cards, two columns would be somewhat larger but leave half of the window empty.
        foreach (var (width, height) in new[] { (1140d, 640d), (1880d, 986d) })
            CollectionAssert.AreEqual(new[] { 5 }, CardLayout.Fit(width, height, new double[] { 122, 176, 40, 104, 40 }).Columns.ToArray(), "few cards");
    }

    [TestMethod]
    public void WithoutRoomTheCardsKeepTheirSizeAndThePaneScrolls()
    {
        var layout = CardLayout.Fit(364, 458, Cards);
        Assert.AreEqual((1, 1d), (layout.Columns.Count, layout.Scale));
        Assert.IsTrue(CardLayout.Tallest(Cards, layout.Columns) > 458);
        Assert.AreEqual(1d, CardLayout.Fit(1140, 640, Array.Empty<double>()).Scale, "no cards yet");
    }
}
