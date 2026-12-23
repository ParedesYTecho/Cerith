#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Cerith.WidgetHost;

public partial class App
{
    private async Task<int> VerifyGlance(bool capture)
    {
        using var limit = new Timer(_ => Environment.Exit(4), null, 60000, Timeout.Infinite);
        var profile = Directory.CreateTempSubdirectory("Cerith-GlancePolicy-");
        var output = capture ? Directory.CreateTempSubdirectory("Cerith-Glance-").FullName : null;
        try
        {
            var folder = profile.CreateSubdirectory("Cerith");
            SourcePermissions Policy(string sources)
            {
                File.WriteAllText(System.IO.Path.Combine(folder.FullName, "sources.json"), $$"""{"version":1,"enabled":[{{sources}}]}""");
                return SourcePermissions.Load(profile.FullName);
            }
            const string ai = "\"codex\",\"claude-desktop\",\"claude-callback\",\"antigravity-callback\"";
            var window = new MainWindow(Policy("\"hardware\"," + ai));
            int checks = await window.VerifyGlance(Policy("\"hardware\",\"gaming\"," + ai),
                Policy("\"hardware\",\"gaming\",\"codex\",\"claude-desktop\""), Policy("\"claude-callback\""), Capture, output);
            Console.WriteLine($"PASS {checks} checks; {output}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { profile.Delete(recursive: true); }
    }
}

public sealed partial class MainWindow
{
    // The window stays hidden, so the product never starts its own readers: every value here is invented.
    internal async Task<int> VerifyGlance(SourcePermissions gaming, SourcePermissions few, SourcePermissions claudeOnly, Func<FrameworkElement, string, Task> capture, string? output)
    {
        int checks = 0;
        void Require(bool pass, string what)
        {
            if (!pass) throw new InvalidOperationException($"Failed: {what}");
            checks++;
        }
        _readTask = new TaskCompletionSource().Task;
        Install(Prepare(MetricComposition.Default));
        ChangeWorkspace(WidgetWorkspace.Ai);
        WorkspacePicker.SelectWorkspace(WidgetWorkspace.Ai);
        foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
        foreach (var size in new[] { new Size(404, 512), new Size(344, 331), new Size(760, 640) })
        {
            Root.RequestedTheme = theme;
            (Root.Width, Root.Height) = (size.Width, size.Height);
            var readings = Quotas();
            foreach (var (readout, subscription) in _installed!.Overview) readout.Apply(subscription);
            await Layout();
            RenderGlance(readings);
            await Layout();
            var tag = $"{theme}-{size.Width}x{size.Height}";
            Require(!AppWindow.IsVisible && _glanceStop is null, "hidden, no readers");
            Require(OverviewPanel.Children.OfType<QuotaCard>().Count() == 4 && OverviewPanel.Children.Count == 4,
                "one card per enabled source; the layout's Codex row is not repeated");
            Require(!((QuotaCard)OverviewPanel.Children[^1]).HasReadings, "a source without readings goes last");
            var codex = (Grid)((QuotaCard)OverviewPanel.Children.Single(c => ((TextBlock)((QuotaCard)c).FindName("Title")).Text == "Codex"))
                .FindName("Meters");
            Require(codex.Children.Count == 2 && AutomationProperties.GetName(codex.Children[0]).Contains("resets in 2", StringComparison.Ordinal),
                "accessible countdown");
            Require(OverviewPanel.Children.Cast<QuotaCard>().Count(c => ((Button)c.FindName("Refresh")).Visibility == Visibility.Visible) == 2,
                "only the two client sources can be refreshed by hand");
            Require(OverviewPanel.Children.Cast<QuotaCard>().SelectMany(c => ((Grid)c.FindName("Meters")).Children.Cast<QuotaMeter>())
                .Count(m => ((TextBlock)m.FindName("LabelText")).Text.EndsWith(" · low", StringComparison.Ordinal)) == 2, "low allowances are named");
            // The longest message at the smallest size.
            OverviewPanel.Children.Cast<QuotaCard>().Single(c => ((TextBlock)c.FindName("Title")).Text == "Antigravity CLI")
                .Say(size.Width == 344 ? ClientReading.Explain(5, "Antigravity CLI") : null);
            await Layout();
            Require(OverviewScroll.IsTabStop == OverviewScroll.ScrollableHeight > 0, "keyboard scrolling only when needed");
            ScreenReader("widget");
            if (output is not null) await capture(Root, System.IO.Path.Combine(output, tag + ".png"));
            if (OverviewScroll.ScrollableHeight > 0)
            {
                OverviewScroll.ChangeView(null, OverviewScroll.ScrollableHeight, null, true);
                await Layout();
                if (output is not null) await capture(Root, System.IO.Path.Combine(output, tag + "-end.png"));
                OverviewScroll.ChangeView(null, 0, null, true);
            }

            async Task Layout()
            {
                for (int i = 0; i < 3; i++)
                {
                    Root.Measure(size);
                    Root.Arrange(new Rect(0, 0, size.Width, size.Height));
                    Root.UpdateLayout();
                    ShowOverview();
                    await Task.Delay(35);
                }
            }
        }
        await Compact("AI", "Claude Code", "Antigravity CLI", "Codex", "Claude Desktop");
        AsksByItself();
        ChangeWorkspace(WidgetWorkspace.Game);
        WorkspacePicker.SelectWorkspace(WidgetWorkspace.Game);
        foreach (var scene in new[] { "off", "idle", "playing", "few" })
        {
            var playing = scene == "playing";
            _workspacePolicy = scene switch { "off" => _workspacePolicy, "few" => few, _ => gaming };
            for (int second = 0; second < 40; second++)
                foreach (var reading in _subscriptions) SeedPc(reading, second, playing);
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var size in new[] { new Size(404, 512), new Size(344, 331), new Size(760, 640) })
            {
                Root.RequestedTheme = theme;
                (Root.Width, Root.Height) = (size.Width, size.Height);
                for (int i = 0; i < 3; i++)
                {
                    Root.Measure(size);
                    Root.Arrange(new Rect(0, 0, size.Width, size.Height));
                    Root.UpdateLayout();
                    ShowOverview();
                    await Task.Delay(35);
                }
                var titles = OverviewPanel.Children.Cast<QuotaCard>().Select(card => ((TextBlock)card.FindName("Title")).Text);
                Require(titles.SequenceEqual(playing ? new[] { "Example Game", "PC", "GPU" } : new[] { "PC", "GPU", "Game" }), "one card per part");
                Require(((TextBlock)((QuotaCard)OverviewPanel.Children[2]).FindName("StateText")).Text ==
                    (scene switch { "off" => "Off in Sources", "playing" => "", _ => "No full-screen game" }), "the last card says what it knows");
                Require(OverviewMore.Visibility == Visibility.Visible == OverviewScroll.ScrollableHeight > 1, "a fade marks what is below");
                Require(OverviewPanel.Children.Cast<QuotaCard>().SelectMany(card => ((Grid)card.FindName("Meters")).Children.Cast<QuotaMeter>())
                    .Count(m => (Grid)m.FindName("Trend") is { Visibility: Visibility.Visible, Opacity: 1 } && ((Polyline)m.FindName("Trace")).Points.Count == 40) == 3,
                    "CPU, RAM and GPU use keep their recent line");
                if (scene != "off")
                {
                    var pc = (Grid)OverviewPanel.Children.Cast<QuotaCard>().Single(c => ((TextBlock)c.FindName("Title")).Text == "PC").FindName("Meters");
                    Require(pc.Children.Count == 2 && AutomationProperties.GetName(pc.Children[1]).Contains(playing ? "19.4 of 31.9 GB" : "12.1 of 31.9 GB", StringComparison.Ordinal),
                        "RAM says how much of it is used");
                }
                if (output is not null) await capture(Root, System.IO.Path.Combine(output, $"Gaming-{scene}-{theme}-{size.Width}x{size.Height}.png"));
            }
            if (scene == "off") continue;
            if (scene != "few") await Compact("Gaming-" + scene, playing ? ["Example Game", "PC", "GPU"] : ["PC", "GPU", "Game"]);
            SetDashboard(true);
            // Without a pointer the hidden window would draw the keyboard focus over the captures.
            BackButton.Focus(FocusState.Pointer);
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var size in new[] { new Size(1180, 720), new Size(1920, 1040), new Size(1080, 1880), new Size(404, 512), new Size(344, 331) })
            {
                Root.RequestedTheme = theme;
                (Root.Width, Root.Height) = (size.Width, size.Height);
                var quotas = Quotas();
                for (int i = 0; i < 4; i++)
                {
                    Root.Measure(size);
                    Root.Arrange(new Rect(0, 0, size.Width, size.Height));
                    Root.UpdateLayout();
                    ShowOverview();
                    RenderGlance(quotas);
                    await Task.Delay(35);
                }
                Require(_glanceStop is null && OverviewPanel.Children.Count == (scene == "few" ? 5 : 7), "every part and every source, without readers");
                var large = size.Width > 1000;
                Require(large == OverviewPanel.Zoom >= 1.2 && (!large || OverviewScroll.ScrollableHeight < 1), "the cards grow to fill a large window and scroll in a small one");
                var places = OverviewPanel.Children.Select(card => card.TransformToVisual(OverviewViewport)
                    .TransformBounds(new Rect(0, 0, card.ActualSize.X, card.ActualSize.Y))).ToArray();
                Require(places.All(p => p.Left >= 0 && p.Right <= OverviewViewport.ActualWidth + 0.5 && (!large || p.Bottom <= OverviewViewport.ActualHeight + 0.5)),
                    $"no card is cut at {size.Width}x{size.Height}, zoom {OverviewPanel.Zoom}");
                ScreenReader("dashboard");
                Require(places.Zip(places.Skip(1)).All(p => p.Second.Top >= p.First.Bottom || p.Second.Left >= p.First.Right), "cards are read column by column");
                if (output is not null) await capture(Root, System.IO.Path.Combine(output, $"Dashboard-{scene}-{theme}-{size.Width}x{size.Height}.png"));
            }
            var asked = (QuotaCard)OverviewPanel.Children[^1];
            var height = asked.DesiredSize.Height;
            asked.ShowProgress("Asking…");
            asked.Measure(new Size(360, double.PositiveInfinity));
            Require(asked.DesiredSize.Height == height, "asking a client keeps the height of its card, and so the scale of the dashboard");
            asked.ShowProgress(null);
            var sizes = Sizes();
            SetDashboard(false);
            ShowOverview();
            Require(sizes.Min() > 18 && Sizes().All(size => size is 18 or 40), "the numbers are larger on the dashboard only");
            DashboardButton.Focus(FocusState.Pointer);
        }
        // An invented client: the hidden window never runs a real one.
        void AsksByItself()
        {
            var card = _glanceCards.Single(c => c.Page.Grant == "claude-callback").Card;
            var (refresh, state, text) = ((Button)card.FindName("Refresh"), (TextBlock)card.FindName("StateText"), (TextBlock)card.FindName("RefreshText"));
            var asks = 0;
            string? answer = "Example problem";
            TaskCompletionSource<string?>? slow = null;
            card.AllowRefresh("Claude Code", () => { asks++; return slow?.Task ?? Task.FromResult<string?>(answer); });
            var readings = Quotas();
            RenderGlance(readings, seen: true);
            Require(asks == 0, "a reading of four minutes ago is not asked for again");
            var claude = readings.Where(r => r.MetricId.Value.StartsWith("ai.claude-callback.", StringComparison.Ordinal)).ToArray();
            foreach (var reading in claude) Expired(reading);
            typeof(MetricSubscription).GetProperty("Snapshot")!.SetValue(claude[0], null);
            RenderGlance(readings, seen: true);
            Require(asks == 0, "it waits until the service has said what it holds");
            Expired(claude[0]);
            RenderGlance(readings);
            Require(asks == 0, "nobody is asked while the display is off");
            RenderGlance(readings, seen: true);
            RenderGlance(readings, seen: true);
            Require(asks == 1 && text.Text == answer, "a card without a reading asks by itself, once, and explains a client that never answered");
            answer = null;
            card.KeepCurrent(DateTimeOffset.UtcNow.AddMinutes(3));
            Require(asks == 2 && text.Visibility == Visibility.Collapsed, "a failure is repeated soon and its answer clears the explanation");
            answer = "Example problem";
            card.KeepCurrent(DateTimeOffset.UtcNow.AddMinutes(31));
            Require(asks == 3 && text.Visibility == Visibility.Collapsed, "one failure between answers says nothing");
            card.KeepCurrent(DateTimeOffset.UtcNow.AddMinutes(3));
            Require(asks == 4 && text.Text == answer, "the second one says what to do");
            slow = new();
            card.KeepCurrent(DateTimeOffset.UtcNow.AddMinutes(61));
            Require(asks == 5 && state.Text == "Asking…" && text.Visibility == Visibility.Collapsed, "an hour later it tries again and says so");
            Press();
            Require(asks == 5, "pressing the button meanwhile does not ask twice");
            slow.SetResult(null);
            slow = null;
            Press();
            Require(asks == 6 && text.Text == answer, "the button asks at once and always answers");
            answer = null;
            Press();
            RenderGlance(Quotas());

            void Press() => ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(refresh)).Invoke();

            static void Expired(MetricSubscription reading) => typeof(MetricSubscription).GetProperty("Snapshot")!.SetValue(reading,
                new MetricSnapshot(reading.MetricId, null, DateTimeOffset.UtcNow, MetricState.Unavailable, MetricConfidence.Unknown,
                    "Claude.StatusLine.Callback.v1", "callback_expired"));
        }
        MetricSubscription[] Quotas()
        {
            var readings = QuotaPages().SelectMany(p => p.Composition.Rows).Select(r => new MetricId(r.Id)).Distinct()
                .Select(id => _subscriptions.FirstOrDefault(s => s.MetricId == id) ??
                    new MetricSubscription(id, new MetricConnectionAttempt(), "fixture-never-connected")).ToArray();
            foreach (var reading in readings) Seed(reading);
            return readings;
        }
        // At the size it opens with, and at the smallest one.
        async Task Compact(string scene, params string[] order)
        {
            var before = OverviewPanel.Children.ToArray();
            ToggleCompact();
            Require(_compact && _glanceStop is null, "compact, without readers");
            var first = AppWindow.Size;
            // Changing the view of a hidden window withdraws the readings that a visible one keeps.
            RenderGlance(Quotas());
            ShowOverview();
            FollowCards();
            Require(scene == "AI" ? AppWindow.Size.Height > first.Height : AppWindow.Size.Equals(first),
                "it opens around the cards of its view and grows with their first readings");
            // A visible window starts one line below the area it reports.
            var opened = new Size(AppWindow.ClientSize.Width / _scale, AppWindow.ClientSize.Height / _scale - 1);
            var limits = (OverlappedPresenter)AppWindow.Presenter;
            var smallest = new Size((limits.PreferredMinimumWidth!.Value - AppWindow.Size.Width + AppWindow.ClientSize.Width) / _scale,
                (limits.PreferredMinimumHeight!.Value - AppWindow.Size.Height + AppWindow.ClientSize.Height) / _scale - 1);
            foreach (var theme in new[] { ElementTheme.Dark, ElementTheme.Light })
            foreach (var size in new[] { opened, smallest })
            {
                Root.RequestedTheme = theme;
                (Root.Width, Root.Height) = (size.Width, size.Height);
                // Without a pointer the hidden window would draw the keyboard focus over the captures.
                ExpandButton.Focus(FocusState.Pointer);
                for (int i = 0; i < 3; i++)
                {
                    Root.Measure(size);
                    Root.Arrange(new Rect(0, 0, size.Width, size.Height));
                    Root.UpdateLayout();
                    ShowOverview();
                    await Task.Delay(35);
                }
                Require(OverviewPanel.Children.Cast<QuotaCard>().Select(card => ((TextBlock)card.FindName("Title")).Text).SequenceEqual(order),
                    "what matters most goes first");
                Require(Header.ActualHeight + Footer.ActualHeight == 0 || Header.Visibility == Visibility.Collapsed && Footer.Visibility == Visibility.Collapsed,
                    "only the cards are left");
                Require(size != opened || OverviewScroll.ScrollableHeight == 0 || OverviewPanel.DesiredSize.Height > 360, "it opens as tall as its cards, within reason");
                Require(OverviewPanel.Children[0].ActualSize.Y <= OverviewViewport.ActualHeight, "the first card is whole even at the smallest size");
                Require(OverviewScroll.IsTabStop == OverviewScroll.ScrollableHeight > 0, "keyboard scrolling only when needed");
                ScreenReader("Compact");
                // The title, the three buttons of Compact and those of Windows fit side by side.
                FitWordmark(TitleDrag.ActualWidth); // A window that was never shown raises no SizeChanged.
                Root.UpdateLayout();
                Rect Span(FrameworkElement element) => element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                Require(CompactViewButton.Visibility == Visibility.Visible && (Wordmark.Visibility == Visibility.Collapsed || Span(Wordmark).Right <= Span(CompactViewButton).Left) &&
                    Span(CompactActions).Right <= size.Width - 144 + 0.5, $"the switch fits at {size.Width}");
                if (output is not null) await capture(Root, System.IO.Path.Combine(output, $"Compact-{scene}-{theme}-{size.Width}x{size.Height}.png"));
            }
            if (scene == "AI")
            {
                // The reading just asked for can bring its card to the front.
                var (_, asked) = _glanceCards.Single(c => c.Page.Grant == "antigravity-callback");
                var refresh = (Button)asked.FindName("Refresh");
                Require(refresh.Focus(FocusState.Keyboard), "its button takes the keyboard");
                asked.Apply(new("Antigravity CLI", MetricState.Fresh, "Fresh",
                    [new("Gemini week", "1", " % left", 1, null, null, MetricState.Fresh, "Fresh", "synthetic", Low: true) { Left = 1 }]));
                ShowOverview();
                Require(ReferenceEquals(OverviewPanel.Children[0], asked) && ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), refresh),
                    "a card keeps the keyboard focus when it changes place");
            }
            Switch();
            var (view, fitted) = (_workspace, AppWindow.Size);
            KeepCompact();
            Require(!_compactSized, "after the switch the window still has the size Compact chose");
            AppWindow.Resize(new(fitted.Width + 40, fitted.Height + 24));
            var chosen = AppWindow.Size;
            Switch();
            Require(_workspace != view && AppWindow.Size.Equals(chosen), "a size chosen by hand stays when the view changes");
            ToggleCompact();
            (_compactBounds, _compactSized) = (null, false); // The next scene opens as a first time.
            ShowOverview();
            Require(!_compact && Header.Visibility == Visibility.Visible && Footer.Visibility == Visibility.Visible &&
                OverviewPanel.Children.ToHashSet().SetEquals(before), "the widget gets its controls back");
            CompactButton.Focus(FocusState.Pointer);

            // Compact changes between Gaming and AI without going back to the widget.
            void Switch()
            {
                var from = _workspace;
                Require(AutomationProperties.GetName(CompactViewButton) == (from == WidgetWorkspace.Ai ? "Show Gaming" : "Show AI") &&
                    CompactViewButton.Focus(FocusState.Keyboard), "the switch names the view it opens");
                OnSwitchView(this, new RoutedEventArgs());
                RenderGlance(Quotas());
                ShowOverview();
                Require(_compact && _workspace != from && WorkspacePicker.SelectedWorkspace == _workspace &&
                    OverviewPanel.Children.Cast<QuotaCard>().Any(c => ((TextBlock)c.FindName("Title")).Text == "Codex") == (_workspace == WidgetWorkspace.Ai),
                    "it shows the cards of the other view");
                Require(ReferenceEquals(FocusManager.GetFocusedElement(Root.XamlRoot), CompactViewButton), "the keyboard stays on the switch");
            }
        }
        double[] Sizes() => OverviewPanel.Children.OfType<QuotaCard>().SelectMany(card => ((Grid)card.FindName("Meters")).Children.Cast<QuotaMeter>())
            .Select(m => ((TextBlock)m.FindName("ValueText")).FontSize).ToArray();
        // Saving a setting stops the readers for a moment.
        (_workspacePolicy, var readers, _readTask) = (claudeOnly, _readTask, Task.CompletedTask);
        Require(QuotaPages().IsEmpty && CanShowDashboard, "someone who only follows Claude Code keeps the dashboard while a setting is saved");
        // The layout keeps the rows of Codex, which is off here. Nothing will ever arrive for them.
        _readTask = readers;
        Install(Prepare(new MetricComposition([.. MetricComposition.Default.Rows,
            new(CompositionKind.Text, "ai.opencode.activity.latest.tokens.input", "0")])));
        ChangeWorkspace(WidgetWorkspace.Ai);
        ShowOverview();
        Require(OverviewPanel.Children.Count == 2 && OverviewPanel.Children[0] is QuotaCard &&
            OverviewPanel.Children[1] is MetricReadout { MetricId.Value: "ai.opencode.activity.latest.tokens.input" },
            "a source that is off does not look as if it were waiting; a row without a card stays");
        _workspacePolicy = claudeOnly;
        UpdateWorkspaceViews();
        Require(CompactViewButton.Visibility == Visibility.Collapsed, "no switch towards a view with nothing to show");
        _workspacePolicy = gaming;
        // A watch can end through the window's lifetime while the window still holds its token source.
        ChangeWorkspace(WidgetWorkspace.Ai);
        using (var lifetime = new CancellationTokenSource())
        {
            _glanceStop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _glance = WatchGlanceAsync(Task.CompletedTask, _workspacePolicy!, [], _subscriptions, _glanceStop);
            lifetime.Cancel();
            await _glance;
            SyncGlance();
        }
        Require(_glanceStop is null, "an ended watch leaves nothing to cancel");
        Require(_glanceCards.All(c => !c.Card.HasReadings), "cards without a reader show no amounts");
        _compositionStop?.Dispose();
        return checks;

        // What a screen reader is given: a name for every button, the title and readings of every card, and no icon glyph.
        void ScreenReader(string view)
        {
            var pending = new Stack<DependencyObject>([Root]);
            while (pending.TryPop(out var element))
            {
                if (element is UIElement { Visibility: Visibility.Collapsed }) continue;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++) pending.Push(VisualTreeHelper.GetChild(element, i));
                if (element is QuotaCard card)
                {
                    var title = (TextBlock)card.FindName("Title");
                    Require(title.Text.Length > 0 && FrameworkElementAutomationPeer.CreatePeerForElement(title).IsControlElement(), $"{view}: a card says what it is");
                    foreach (var meter in ((Grid)card.FindName("Meters")).Children.Cast<QuotaMeter>())
                        Require(AutomationProperties.GetName(meter) is var said && said.Contains(((Run)meter.FindName("ValueRun")).Text,
                            StringComparison.OrdinalIgnoreCase), $"{view}: {title.Text} reads its readings: {AutomationProperties.GetName(meter)}");
                }
                if (element is not FrameworkElement shown || FrameworkElementAutomationPeer.CreatePeerForElement(shown) is not { } peer) continue;
                var name = peer.GetName();
                if (shown is ButtonBase) Require(name.Length > 0, $"{view}: a button without a name, {shown.Name}");
                Require(!peer.IsControlElement() || !name.Any(c => c is >= '\uE000' and <= '\uF8FF'), $"{view}: an icon is read, in {shown.GetType().Name} '{name}'");
            }
        }
    }

    // Invented sensors, one reading per second so the recent lines have a shape.
    private void SeedPc(MetricSubscription reading, int second, bool playing)
    {
        const double GiB = 1024d * 1024 * 1024;
        var wave = Math.Sin(second / 4d) + Math.Sin(second / 1.7) / 2;
        (MetricValue Value, string? Unit, string Semantic)? invented = reading.MetricId.Value switch
        {
            "cpu.total.usage" => (MetricValue.From((playing ? 48 : 12) + 7 * wave), "%", "percentage"),
            "ram.usage" => (MetricValue.From((playing ? 61 : 38) + second / 40d), "%", "percentage"),
            "gpu.0.usage" => (MetricValue.From((playing ? 92 : 8) + 4 * wave), "%", "percentage"),
            "ram.used.bytes" => (MetricValue.From((playing ? 19.4 : 12.1) * GiB), "B", "bytes"),
            "ram.total.bytes" => (MetricValue.From(31.9 * GiB), "B", "bytes"),
            "gpu.0.vram.used.bytes" => (MetricValue.From((playing ? 7.9 : 1.3) * GiB), "B", "bytes"),
            "gpu.0.vram.total.bytes" => (MetricValue.From(12 * GiB), "B", "bytes"),
            "gpu.0.temperature.core" => (MetricValue.From(playing ? 68d : 41), "°C", "temperature"),
            "gpu.0.clock.core" => (MetricValue.From(playing ? 2610d : 420), "MHz", "frequency"),
            "game.session.application" => (MetricValue.From("Example Game"), null, "text"),
            "game.fps.display.interval" => (MetricValue.From(143.6), "FPS", "rate"),
            "game.fps.display.p01" => (MetricValue.From(97.2), "FPS", "rate"),
            "game.frametime.display.interval" => (MetricValue.From(6.96), "ms", "duration"),
            "game.frametime.display.interval.max" => (MetricValue.From(16.7), "ms", "duration"),
            _ => null
        };
        if (invented is not { } sensor) return;
        var game = reading.MetricId.Value.StartsWith("game.", StringComparison.Ordinal);
        var descriptor = new MetricDescriptor(reading.MetricId, "Synthetic " + reading.MetricId.Value, sensor.Semantic, sensor.Value.Kind, unit: sensor.Unit);
        var snapshot = new MetricSnapshot(reading.MetricId, game && !playing ? null : sensor.Value,
            DateTimeOffset.UnixEpoch.AddDays(playing ? 2 : 1).AddSeconds(second), game && !playing ? MetricState.Stopped : MetricState.Fresh,
            game && !playing ? MetricConfidence.Unknown : MetricConfidence.Measured, "synthetic");
        typeof(MetricSubscription).GetProperty(nameof(reading.Descriptor))!.SetValue(reading, descriptor);
        typeof(MetricSubscription).GetProperty(nameof(reading.Snapshot))!.SetValue(reading, snapshot);
        typeof(MetricSubscription).GetProperty(nameof(reading.ConnectionState))!.SetValue(reading, MetricConnectionState.Connected);
        // The product's own handlers must feed the recent lines.
        ((Action<MetricSubscription>)typeof(MetricSubscription).GetField(nameof(reading.Updated), BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(reading)!)(reading);
    }

    private static void Seed(MetricSubscription reading)
    {
        var now = DateTimeOffset.UtcNow;
        var id = reading.MetricId.Value;
        var codex = id.StartsWith("ai.codex.", StringComparison.Ordinal);
        var source = codex ? "Codex.Usage.ReadOnly.v1" : id.StartsWith("ai.claude-callback.", StringComparison.Ordinal)
            ? "Claude.StatusLine.Callback.v1" : id.StartsWith("ai.claude-desktop.", StringComparison.Ordinal)
            ? ClaudeDesktopUsage.Source : id.StartsWith("ai.antigravity-", StringComparison.Ordinal)
            ? "Antigravity.StatusLine.Callback.v1" : "synthetic";
        var weekly = id.Contains("weekly", StringComparison.Ordinal) || id.Contains("seven_day", StringComparison.Ordinal) ||
            id.Contains("secondary", StringComparison.Ordinal);
        MetricValue? value = id switch
        {
            "ai.codex.quota.primary.remaining" => MetricValue.From(77.0),
            "ai.codex.quota.secondary.remaining" => MetricValue.From(42.0),
            "ai.claude-callback.quota.five_hour.remaining" => MetricValue.From(61.0),
            "ai.claude-callback.quota.seven_day.remaining" => MetricValue.From(8.0),
            "ai.antigravity-callback.quota.gemini-5h.remaining" => MetricValue.From(86.0),
            "ai.antigravity-callback.quota.gemini-weekly.remaining" => MetricValue.From(9.0),
            "ai.antigravity-callback.quota.3p-5h.remaining" => MetricValue.From(100.0),
            "ai.antigravity-callback.quota.3p-weekly.remaining_count" => MetricValue.From(12L),
            _ when id.EndsWith(".reset", StringComparison.Ordinal) => MetricValue.From(now + (weekly ? new TimeSpan(3, 4, 10, 30) : new TimeSpan(2, 14, 30))),
            _ => null
        };
        var reset = id.EndsWith(".reset", StringComparison.Ordinal);
        var count = id.EndsWith("_count", StringComparison.Ordinal);
        var desktop = source == ClaudeDesktopUsage.Source;
        var descriptor = new MetricDescriptor(reading.MetricId, "Synthetic " + id, reset ? "timestamp" : "quota_remaining",
            reset ? MetricValueKind.DateTimeOffset : count ? MetricValueKind.Int64 : MetricValueKind.Double, unit: reset || count ? null : "%");
        var snapshot = new MetricSnapshot(reading.MetricId, value, now.AddMinutes(codex ? 0 : -4),
            value is null ? MetricState.Unavailable : codex ? MetricState.Fresh : MetricState.Stale,
            value is null || !codex ? MetricConfidence.Unknown : MetricConfidence.Measured, source, desktop ? "desktop_expired" : null)
            { WindowDuration = weekly ? TimeSpan.FromDays(7) : TimeSpan.FromHours(5) };
        typeof(MetricSubscription).GetProperty(nameof(reading.Descriptor))!.SetValue(reading, descriptor);
        typeof(MetricSubscription).GetProperty(nameof(reading.Snapshot))!.SetValue(reading, snapshot);
        typeof(MetricSubscription).GetProperty(nameof(reading.ConnectionState))!.SetValue(reading, MetricConnectionState.Connected);
    }
}
