#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class AppThemeTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void HighContrastHasEveryBrushInSystemColours()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Cerith.sln"))) folder = folder.Parent!;
        var themes = XDocument.Load(Path.Combine(folder.FullName, "src", "Cerith.WidgetHost", "App.xaml")).Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary.ThemeDictionaries").Elements()
            .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!);
        string[] Keys(string theme) => [.. themes[theme].Elements().Select(e => (string)e.Attribute(Xaml + "Key")!).Order()];

        CollectionAssert.AreEqual(Keys("Light"), Keys("HighContrast"));
        CollectionAssert.AreEqual(Keys("Dark"), Keys("HighContrast"));
        foreach (var color in themes["HighContrast"].Descendants().Attributes("Color"))
            Assert.IsTrue(color.Value == "Transparent" || color.Value.StartsWith("{ThemeResource SystemColor", StringComparison.Ordinal), color.Value);
    }
}
