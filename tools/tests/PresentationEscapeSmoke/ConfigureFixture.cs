#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public partial class App
{
    // The editor without its dialog frame, in a window that stays hidden. Every metric here is invented.
    private static async Task<int> VerifyConfigure(bool capture)
    {
        using var limit = new Timer(_ => Environment.Exit(4), null, 60000, Timeout.Infinite);
        var output = capture ? Directory.CreateTempSubdirectory("Cerith-Configure-").FullName : null;
        int checks = 0;
        void Require(bool pass, string what)
        {
            if (!pass) throw new InvalidOperationException($"Failed: {what}");
            checks++;
        }
        MetricDescriptor[] service =
        [
            .. new[] { ("cpu.total.usage", "%"), ("ram.usage", "%"), ("system.battery.charge", "%"), ("gpu.0.usage", "%"),
                ("gpu.0.temperature.core", "°C"), ("gpu.0.vram.used.bytes", "B"), ("storage.10.usage", "%"), ("storage.2.usage", "%"),
                ("game.fps.display.interval", "FPS"), ("game.fps.display", "FPS") }
                .Select(m => new MetricDescriptor(new(m.Item1), "Synthetic " + m.Item1, "synthetic", MetricValueKind.Double, unit: m.Item2)),
            new(new("ai.codex.quota.primary.remaining"), "Codex Primary Quota Remaining", "quota_remaining", MetricValueKind.Double, unit: "%")
        ];
        try
        {
            // A brush read from code keeps the theme of the app; the captures need the one of each scene.
            var root = (Grid)Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource ContentDialogBackground}' />");
            var window = new Window { Content = root };
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var width in new[] { 404, 344 })
            {
                var answer = new TaskCompletionSource<IReadOnlyList<MetricDescriptor>>();
                var dialog = new CompositionDialog(MetricComposition.Default, _ => answer.Task);
                var content = (FrameworkElement)dialog.Content;
                dialog.Content = null;
                root.Children.Clear();
                root.Children.Add(content);
                root.RequestedTheme = theme;
                (root.Width, root.Height, content.Margin) = (width, 600, new Thickness(24, 12, 24, 12));
                // Taking the content out of the dialog also takes it out of the scope of FindName.
                T Find<T>(string name) => (T)typeof(CompositionDialog).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                var (metric, id, rows, note) = (Find<ComboBox>("MetricField"), Find<TextBox>("IdField"), Find<ListView>("RowsList"), Find<TextBlock>("MetricNote"));
                await Layout();
                Require(rows.Items.Count == MetricComposition.Default.Rows.Length && (string)rows.Items[0] == "1. CPU" && metric.SelectedItem is "CPU",
                    "the layout is named before the service answers");

                var offered = dialog.OfferAsync(_ => answer.Task);
                id.Text = "custom.source.reading";
                await Layout();
                answer.SetResult(service);
                await offered;
                Require(id.Text == "custom.source.reading" && metric.SelectedIndex == -1 && rows.SelectedIndex == 0, "a late list keeps what is being typed");

                var names = metric.Items.Cast<string>().ToList();
                Require(names.Contains("GPU temperature") && names.IndexOf("Storage 2 used") is > 0 and var two && names[two + 1] == "Storage 10 used" &&
                    !names.Contains("FPS (legacy)"), "names in card order, without retired metrics");
                Require(note.Text == "From your enabled sources." && names.Contains("Codex · Primary left"), "the widget's own names, from the sources");
                metric.SelectedIndex = names.IndexOf("Codex · Primary left");
                await Layout();
                Require(note.Text.Contains("on its card", StringComparison.Ordinal), "a quota that has its card says so");
                metric.SelectedIndex = names.IndexOf("Battery");
                await Layout();
                Require(id.Text == "system.battery.charge" && (string)rows.Items[0] == "1. Battery" && Find<ComboBox>("FormatField").SelectedIndex == 0,
                    "choosing a name fills the exact ID, the row and its decimals");
                Require(!Find<Expander>("Advanced").IsExpanded, "the exact ID stays folded until it is needed");
                await Save("default");

                Click("OnAdd");
                Require(rows.SelectedIndex == 1 && rows.Items.Count == MetricComposition.Default.Rows.Length + 1, "a new row goes after the chosen one");
                metric.IsDropDownOpen = false;
                metric.SelectedIndex = names.IndexOf("GPU temperature");
                Find<ComboBox>("KindField").SelectedIndex = (int)CompositionKind.Bar;
                await Layout();
                Require(Find<TextBox>("MaximumField").Header is "Maximum (°C)", "a range says its unit");
                Find<TextBox>("MaximumField").Text = "hot";
                Click("OnDown");
                await Layout();
                var problem = Find<TextBlock>("ValidationMessage");
                var place = problem.TransformToVisual(root).TransformBounds(new Rect(0, 0, problem.ActualWidth, problem.ActualHeight));
                Require(problem.Visibility == Visibility.Visible && place.Height > 0 && place.Bottom <= 600 && Find<Expander>("Advanced").IsExpanded &&
                    rows.SelectedIndex == 1, "a wrong range is explained in sight, beside the fields that hold it");
                await Save("problem");
                await dialog.OfferAsync(_ => throw new IOException());
                Require(note.Text == "From your enabled sources.", "a later silence does not undo a list that already arrived");

                foreach (var failure in new Exception[] { new IOException(), new InvalidDataException(), new OperationCanceledException() })
                {
                    var alone = new CompositionDialog(MetricComposition.Default, _ => throw failure);
                    await alone.OfferAsync(_ => throw failure);
                    Require(Note(alone).Contains("did not answer", StringComparison.Ordinal), "a service that stops is explained");
                    await alone.OfferAsync(_ => Task.FromResult<IReadOnlyList<MetricDescriptor>>([]));
                    Require(Note(alone).Contains("no metrics yet", StringComparison.Ordinal), "a service without sources is explained");
                    await alone.OfferAsync(_ => Task.FromResult<IReadOnlyList<MetricDescriptor>>(service));
                    Require(Note(alone) == "From your enabled sources.", "asking again completes the list");
                }

                static string Note(CompositionDialog dialog) => ((TextBlock)typeof(CompositionDialog)
                    .GetField("MetricNote", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!).Text;
                void Click(string handler) => typeof(CompositionDialog).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(dialog, [dialog, new RoutedEventArgs()]);

                async Task Layout()
                {
                    for (int i = 0; i < 3; i++)
                    {
                        root.Measure(new Size(width, 600));
                        root.Arrange(new Rect(0, 0, width, 600));
                        root.UpdateLayout();
                        await Task.Delay(35);
                    }
                }
                Task Save(string name) => output is null ? Task.CompletedTask
                    : Capture(root, Path.Combine(output, $"{name}-{theme}-{width}.png"));
            }
            // Nothing else holds the hidden window, and WinUI tears its content down when it is collected.
            GC.KeepAlive(window);
            Console.WriteLine($"PASS {checks} checks; {output}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
