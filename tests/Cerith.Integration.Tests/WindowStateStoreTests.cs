#nullable enable

using System.IO;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class WindowStateStoreTests
{
    [TestMethod]
    public void SavedStateRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "window.json");
        try
        {
            var state = new WindowState(-1200, 40, 420, 620, true, true, true, new(-300, 700, 352, 273, 1.5), true,
                1.25, new(-1900, 0, 1600, 900, 1.25), true, true);
            WindowStateStore.Save(path, state);
            Assert.AreEqual(state, WindowStateStore.Load(path));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }

    [TestMethod]
    public void MissingFileMeansNoState() =>
        Assert.IsNull(WindowStateStore.Load(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "window.json")));

    [TestMethod]
    public void CorruptOrIncompleteJsonMeansNoState()
    {
        Assert.IsNull(WindowStateStore.Parse("{ not json"));
        Assert.IsNull(WindowStateStore.Parse(""));
        Assert.IsNull(WindowStateStore.Parse("""{"X":1,"Y":2}"""));
        Assert.IsNull(WindowStateStore.Parse("""{"X":1,"Y":2,"Width":"wide","Height":5,"Compact":false}"""));
    }

    [TestMethod]
    public void AFileOfAnEarlierVersionKeepsItsPlace() => Assert.AreEqual(new WindowState(-1200, 40, 420, 620, true),
        WindowStateStore.Parse("""{"X":-1200,"Y":40,"Width":420,"Height":620,"Compact":true}"""));

    [TestMethod]
    public void ADamagedPlaceOfCompactCostsOnlyThatPlace()
    {
        var state = new WindowState(0, 0, 420, 620, true, Ai: true, CompactPlace: new(5, 5, 0, 200));
        Assert.AreEqual(state with { CompactPlace = null }, WindowStateStore.Parse(WindowStateStore.Serialize(state)));
    }

    [TestMethod]
    [DataRow(1.0, 420, 520)]
    [DataRow(1.25, 525, 650)]
    [DataRow(1.5, 630, 780)]
    [DataRow(1.75, 735, 910)]
    [DataRow(2.0, 840, 1040)]
    public void APlaceKeepsItsSizeAtTheScaleOfItsDisplay(double scale, int width, int height) => Assert.AreEqual(
        new WindowPlace(100, 80, width, height, scale),
        WindowStateStore.Fit(new(100, 80, 420, 520, 1), new(0, 0, 2560, 1400), scale));

    [TestMethod]
    public void APlaceOfAnEarlierVersionKeepsItsPixels() => Assert.AreEqual(new WindowPlace(100, 80, 420, 520, 2),
        WindowStateStore.Fit(new(100, 80, 420, 520), new(0, 0, 2560, 1400), 2));

    [TestMethod]
    public void APlaceComesBackWholeAndReachable()
    {
        // 420 x 520 at 200% on a 1080p display with its taskbar.
        Assert.AreEqual(new WindowPlace(100, 0, 840, 1032, 2), WindowStateStore.Fit(new(100, 80, 420, 520, 1), new(0, 0, 1920, 1032), 2));
        // A dashboard on a small display.
        Assert.AreEqual(new WindowPlace(100, 0, 1180, 672, 1), WindowStateStore.Fit(new(300, 200, 1770, 1080, 1.5), new(0, 0, 1280, 672), 1));
        // Its display, to the right, is gone.
        Assert.AreEqual(new WindowPlace(1500, 512, 420, 520, 1), WindowStateStore.Fit(new(3000, 900, 420, 520, 1), new(0, 0, 1920, 1032), 1));
        // A display to the left of and above the first one.
        Assert.AreEqual(new WindowPlace(-1920, -200, 420, 520, 1), WindowStateStore.Fit(new(-2400, -900, 420, 520, 1), new(-1920, -200, 1920, 1032), 1));
    }

    [TestMethod]
    public void NonPositiveOrAbsurdSizesAreRejected()
    {
        Assert.IsNull(WindowStateStore.Parse(WindowStateStore.Serialize(new(0, 0, 0, 620, false))));
        Assert.IsNull(WindowStateStore.Parse(WindowStateStore.Serialize(new(0, 0, 420, -5, false))));
        Assert.IsNull(WindowStateStore.Parse(WindowStateStore.Serialize(new(0, 0, 1_000_000, 620, false))));
        Assert.IsNotNull(WindowStateStore.Parse(WindowStateStore.Serialize(new(0, 0, 420, 620, false))));
    }
}
