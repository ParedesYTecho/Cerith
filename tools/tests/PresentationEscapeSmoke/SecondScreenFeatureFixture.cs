#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Cerith.WidgetHost;

// Only a hidden Window and the production pane: never construct the production
// MainWindow, connect a pipe, grant permission, write settings or activate a window.
public partial class App : Application
{
    private readonly List<string> _checks = [];
    private Window? _fixture;
    private static readonly (string Id, string Name, string Unit, double Value)[] Samples = [
        ("game.fps.display.interval", "Display rate", "FPS", 144),
        ("game.frametime.display.interval.max", "Longest display interval", "ms", 23.48),
        ("game.frametime.display.interval", "Mean display interval", "ms", 6.94),
        ("game.fps.display.p01", "FPS P1", "FPS", 96)];


    private async Task<int> VerifyFeaturedReading(bool capture)
    {
        string? output = capture ? Directory.CreateTempSubdirectory("Cerith-FeatureSmoke-").FullName : null;
        using var limit = new Timer(_ => Environment.Exit(4), null, 60000, Timeout.Infinite);
        try
        {
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var size in new[] { new Size(1080, 620), new Size(320, 260) })
            foreach (int count in new[] { 1, 4 })
                await Verify(size, theme, count, output);
        }
        catch (Exception ex) { _checks.Add($"FAIL: {ex}"); }
        var failed = _checks.Where(c => c.StartsWith("FAIL:", StringComparison.Ordinal)).ToArray();
        if (output != null) File.WriteAllLines(Path.Combine(output, "observations.txt"), _checks);
        Console.WriteLine($"{(failed.Length == 0 ? "PASS" : "FAIL")} {_checks.Count - failed.Length}/{_checks.Count}; {output}");
        foreach (var line in failed) Console.Error.WriteLine(line);
        return failed.Length == 0 ? 0 : 1;
    }

    private async Task Verify(Size size, ElementTheme theme, int count, string? output)
    {
        var tag = $"{theme}-{size.Width}x{size.Height}-{count}";
        var pane = new SecondScreenPane();
        var root = new Grid { RequestedTheme = theme, Width = size.Width, Height = size.Height };
        var book = (ResourceDictionary)Resources.ThemeDictionaries[theme.ToString()];
        root.Background = (Brush)book["CerithSurfaceBrush"];
        root.Children.Add(pane);
        var window = _fixture ??= new Window();
        window.Content = root;
        var rows = Samples.Take(count).Select(s => new CompositionRow(CompositionKind.Text, s.Id, s.Unit == "ms" ? "0.00" : "0")).ToArray();
        var subs = MetricSubscription.ForDistinctMetrics(rows.Select(r => new MetricId(r.Id)), new MetricConnectionAttempt(), "fixture-never-connected");
        for (int i = 0; i < count; i++) Seed(subs[i], Samples[i].Name, Samples[i].Unit, Samples[i].Value);
        pane.Bind(new MetricComposition(rows), subs, true);
        await Layout();
        var viewport = (ScrollViewer)pane.FindName("Viewport");
        var featured = (Border)pane.FindName("Featured");
        var shelf = (Grid)pane.FindName("Shelf");
        var choices = pane.FindName("FeaturePrompt") as TextBlock;
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(viewport);
        bool OffersChoice() => choices != null && choices.ActualHeight > 0 && choices.Visibility == Visibility.Visible
            && ((FrameworkElement)choices.Parent).Visibility == Visibility.Visible;
        Check(!window.AppWindow.IsVisible, "never visible");
        var caption = pane.FindName("LeadCaption") as TextBlock;
        bool inlineHint = caption?.Visibility == Visibility.Visible
            && caption.Text.Contains("select", StringComparison.OrdinalIgnoreCase);
        Check((OffersChoice() || inlineHint) == (count > 1), "visible selection instruction only when options exist");
        Check(peer.GetName().Contains(Samples[0].Name, StringComparison.Ordinal), "current main reading named on entry");
        Check((peer.GetName() + peer.GetHelpText()).Contains("Escape", StringComparison.Ordinal), "return instruction is discoverable");
        if (output != null && count > 1) await Capture(root, Path.Combine(output, tag + ".png"));
        if (count > 1)
        {
            var button = (Button)shelf.Children[0];
            if (size.Width < 400)
            {
                var first = (MetricReadout)((Border)button.Content).Child;
                var state = (TextBlock)first.FindName("StateText");
                var bottom = state.TransformToVisual(viewport).TransformPoint(new Point(0, state.ActualHeight)).Y;
                Check(state.ActualHeight > 0 && bottom <= viewport.ActualHeight, "first alternate's complete state fits before scrolling");
                viewport.ChangeView(null, viewport.ScrollableHeight, null, true);
                await Layout();
                Check(viewport.VerticalOffset > 0, "stacked options can be scrolled into view");
            }
            else Check(viewport.ScrollableHeight < 1, "all four wide readings fit without scrolling");
            var bp = new ButtonAutomationPeer(button);
            Check(button.IsTabStop && bp.GetName().Contains(Samples[1].Name, StringComparison.Ordinal), "named keyboard-selectable alternate");
            ((IInvokeProvider)bp.GetPattern(PatternInterface.Invoke)).Invoke();
            await Layout();
            Check(AutomationProperties.GetName((DependencyObject)featured.Child).StartsWith(Samples[1].Name, StringComparison.Ordinal), "choice becomes main reading");
            Check(viewport.VerticalOffset < 1, "selected main is in view");
            var focused = FocusManager.GetFocusedElement(root.XamlRoot);
            Check(ReferenceEquals(focused, viewport), $"logical focus moves to viewport (actual: {focused?.GetType().Name ?? "none"})");
            string identity = peer.GetName();
            Check(identity.Contains(Samples[1].Name, StringComparison.Ordinal) && !identity.Contains(Samples[0].Name, StringComparison.Ordinal), "new main reading named after swap");
            Check(bp.GetName().Contains(Samples[0].Name, StringComparison.Ordinal), "former main is offered for switching back");
            Check(!identity.Contains("23.48", StringComparison.Ordinal), "focus name does not contain changing sample");
            Check(AutomationProperties.GetLiveSetting(viewport) == AutomationLiveSetting.Off, "no live sample announcements");
            if (output != null) await Capture(root, Path.Combine(output, tag + "-chosen.png"));
            Seed(subs[1], Samples[1].Name, Samples[1].Unit, 61.25);
            ((MetricReadout)featured.Child).Apply(subs[1]);
            Check(AutomationProperties.GetName((DependencyObject)featured.Child).Contains("61.25", StringComparison.Ordinal)
                && peer.GetName() == identity, "value refresh does not rename the focused viewport");
            Seed(subs[1], "Renamed interval", Samples[1].Unit, 61.25);
            ((MetricReadout)featured.Child).Apply(subs[1]);
            Check(peer.GetName().Contains("Renamed interval", StringComparison.Ordinal), "late descriptor updates the metric name");
            identity = peer.GetName();
            pane.SetListening(false);
            pane.SetListening(true);
            Check(peer.GetName() == identity, "restore keeps selected reading");
            pane.Bind(new MetricComposition(rows), subs, true);
            await Layout();
            Check(peer.GetName().Contains(Samples[0].Name, StringComparison.Ordinal), "rebind resets to first main reading");
        }
        Check(!window.AppWindow.IsVisible, "still hidden after interaction");
        pane.Clear();
        window.Content = null;

        void Check(bool good, string note) => _checks.Add($"{(good ? "OK" : "FAIL")}: {tag}: {note}");
        async Task Layout()
        {
            for (int i = 0; i < 3; i++)
            {
                root.Measure(size);
                root.Arrange(new Rect(0, 0, size.Width, size.Height));
                root.UpdateLayout();
                await Task.Delay(35);
            }
        }
    }

    private static void Seed(MetricSubscription sub, string name, string unit, double value)
    {
        var d = new MetricDescriptor(sub.MetricId, name, "rate", MetricValueKind.Double, unit: unit);
        var s = new MetricSnapshot(sub.MetricId, MetricValue.From(value), DateTimeOffset.UnixEpoch, MetricState.Fresh, MetricConfidence.Measured, "synthetic");
        typeof(MetricSubscription).GetProperty(nameof(sub.Descriptor))!.SetValue(sub, d);
        typeof(MetricSubscription).GetProperty(nameof(sub.Snapshot))!.SetValue(sub, s);
        typeof(MetricSubscription).GetProperty(nameof(sub.ConnectionState))!.SetValue(sub, MetricConnectionState.Connected);
    }

    private static async Task Capture(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        using var reader = DataReader.FromBuffer(await bitmap.GetPixelsAsync());
        var bytes = new byte[checked((int)reader.UnconsumedBufferLength)];
        reader.ReadBytes(bytes);
        if (!Array.Exists(bytes, b => b != 0)) throw new InvalidOperationException("Empty render.");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite);
        using var stream = file.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }
}
