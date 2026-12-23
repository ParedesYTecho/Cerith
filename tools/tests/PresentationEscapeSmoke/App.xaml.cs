#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Cerith.WidgetHost;

public partial class App : Application
{
    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Environment.GetCommandLineArgs() is [_, "--capture-reset-format", "baseline" or "compact"])
        {
            Environment.Exit(await VerifyQuotaPresentation(true, Environment.GetCommandLineArgs()[2]));
            return;
        }
        if (Environment.GetCommandLineArgs() is [_, "--verify-quotas" or "--capture-quotas"])
        {
            Environment.Exit(await VerifyQuotaPresentation(Environment.GetCommandLineArgs()[1] == "--capture-quotas"));
            return;
        }
        if (Environment.GetCommandLineArgs() is [_, "--verify-glance" or "--capture-glance"])
        {
            Environment.Exit(await VerifyGlance(Environment.GetCommandLineArgs()[1] == "--capture-glance"));
            return;
        }
        if (Environment.GetCommandLineArgs() is [_, "--verify-configure" or "--capture-configure"])
        {
            Environment.Exit(await VerifyConfigure(Environment.GetCommandLineArgs()[1] == "--capture-configure"));
            return;
        }
        if (Environment.GetCommandLineArgs() is not [_, "--verify" or "--verify-compact" or "--capture-compact"])
            Environment.Exit(2);
        var mode = Environment.GetCommandLineArgs()[1];
        if (mode != "--verify" && !CompactDesktopGuard.CanRun())
        {
            Console.Error.WriteLine("Compact keyboard checks require a separate, inactive Windows desktop.");
            Environment.Exit(5);
            return;
        }
        var evidence = Directory.CreateTempSubdirectory("Cerith-EscapeSmoke-").FullName;
        using var limit = new Timer(_ => Environment.Exit(4), null, 30000, Timeout.Infinite);
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(evidence, "Cerith"));
            File.WriteAllText(Path.Combine(folder.FullName, "sources.json"),
                """{"version":1,"enabled":["gaming","codex"]}""");
            var policy = SourcePermissions.Load(evidence);
            var fixture = new MainWindow(policy);
            string? shots = mode == "--capture-compact" ? Directory.CreateTempSubdirectory("Cerith-CompactKeyboard-").FullName : null;
            SourcePermissions Saved(string sources)
            {
                File.WriteAllText(Path.Combine(folder.FullName, "sources.json"), sources);
                return SourcePermissions.Load(evidence);
            }
            int checks = mode == "--verify" ? fixture.VerifyPresentationEscape() + fixture.VerifySources(Saved)
                : await fixture.VerifyCompactKeyboard(Seed, Capture, shots);
            if (shots != null) Console.WriteLine(shots);
            Console.WriteLine($"PASS {checks} checks (hidden WinUI surface)");
            Environment.ExitCode = 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
        finally
        {
            File.Delete(Path.Combine(evidence, "Cerith", "sources.json"));
            Directory.Delete(Path.Combine(evidence, "Cerith"));
            Directory.Delete(evidence);
        }
        Environment.Exit(Environment.ExitCode);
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

public sealed partial class MainWindow
{
    // Do not call the product constructor: no tray, Loaded event, profile, service or connections.
    internal MainWindow(SourcePermissions fixture)
    {
        InitializeComponent();
        _scale = 1;
        _workspacePolicy = fixture;
        _workspacePolicyConfirmed = true;
        Install(Prepare(new MetricComposition([
            new(CompositionKind.Text, "game.frametime.display.interval.max", "0.00"),
            new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0")
        ])));
        SetBusy(false);
    }

    internal int VerifyPresentationEscape()
    {
        foreach (var overflow in new[] { true, false })
        {
            ShowOverview();
            OverviewPanel.MinHeight = overflow ? 600 : 0;
            Root.Measure(new Windows.Foundation.Size(344, 331));
            Root.Arrange(new Windows.Foundation.Rect(0, 0, 344, 331));
            Root.UpdateLayout();
            ShowOverview();
            if (OverviewScroll.IsTabStop != overflow || (OverviewScroll.ScrollableHeight > 0) != overflow)
                throw new InvalidOperationException("The keyboard reaches the overview only while it scrolls.");
        }
        int checks = 0;
        void Require(bool pass, [CallerArgumentExpression(nameof(pass))] string? assertion = null)
        {
            if (!pass) throw new InvalidOperationException($"Failed: {assertion}");
            checks++;
        }
        bool Escape(bool repeat = false) => HandlePresentationEscape(repeat, () => false);
        foreach (var space in new[] { WidgetWorkspace.Game, WidgetWorkspace.Ai })
        {
            ChangeWorkspace(space);
            var readers = _subscriptions;
            var bounds = (AppWindow.Position, AppWindow.Size);
            ToggleCompact();
            Require(_compact && _workspace == space);
            CompactPinButton.IsChecked = true;
            if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = true;
            Require(HandlePresentationEscape(false, () => true) && _compact);
            Require(!Escape(true) && _compact);
            SetBusy(true);
            Require(!Escape() && _compact);
            SetBusy(false);
            Require(Escape() && !_compact && NormalShell.Visibility == Visibility.Visible);
            Require((AppWindow.Position, AppWindow.Size).Equals(bounds));
            Require(CompactPinButton.IsChecked == false && AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: false });
            Require(CompactReturnTarget == CompactButton && CompactReturnTarget.IsEnabled && CompactReturnTarget.IsTabStop);
            Require(!Escape());
            Require(TrySetDashboard(true) && OnDashboard);
            Require(HandlePresentationEscape(false, () => true) && OnDashboard);
            Require(!Escape(true) && OnDashboard);
            Require(Escape() && !OnDashboard);
            Require(_workspace == space && ReferenceEquals(readers, _subscriptions));
        }
        // Compact opens where the widget is, whole and no taller, until the user gives it a place of its own.
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.MoveAndResize(new(work.X + 40, work.Y + work.Height - 60, 380, 345));
        ToggleCompact();
        Require(AppWindow.Position.X == work.X + 40 && AppWindow.Size.Height <= 345);
        // The invisible border of the window lies outside.
        Require(AppWindow.Position.Y + AppWindow.Size.Height == work.Y + work.Height + (int)(7 * _scale));
        ToggleCompact();
        AppWindow.Move(new(work.X + 90, work.Y + 10));
        ToggleCompact();
        Require(AppWindow.Position.Equals(new PointInt32(work.X + 90, work.Y + 10)));
        var own = new PointInt32(work.X + 200, work.Y + 60);
        AppWindow.Move(own);
        ToggleCompact();
        Require(AppWindow.Position.Equals(new PointInt32(work.X + 90, work.Y + 10)));
        ToggleCompact();
        Require(AppWindow.Position.Equals(own));
        AppWindow.Resize(new(480, 300));
        var chosen = AppWindow.Size;
        ToggleCompact();
        ToggleCompact();
        Require(_compact && AppWindow.Size.Equals(chosen));
        // The next start opens as this one was left.
        CompactPinButton.IsChecked = true;
        var left = WindowToSave()!;
        ToggleCompact();
        ChangeWorkspace(WidgetWorkspace.Game);
        (_compactBounds, _compactSized, _saved) = (null, false, WindowStateStore.Parse(WindowStateStore.Serialize(left)));
        RestoreView();
        Require(_compact && _workspace == WidgetWorkspace.Ai && WorkspacePicker.SelectedWorkspace == WidgetWorkspace.Ai);
        Require(CompactPinButton.IsChecked == true && AppWindow.Presenter is OverlappedPresenter { IsAlwaysOnTop: true });
        Require(AppWindow.Position.Equals(own) && AppWindow.Size.Equals(chosen));
        Require(WindowToSave() == left);
        // A warning needs the widget. The next start still opens Compact, with its pin.
        Warn("Synthetic warning");
        RestoreCompact();
        Require(!_compact && StorageWarning.Visibility == Visibility.Visible && WindowToSave() == left);
        StorageWarning.Visibility = Visibility.Collapsed;
        RestoreCompact();
        Require(_compact && WindowToSave() == left);
        // The dashboard left open comes back in its own place, and the widget keeps the one it had.
        ToggleCompact();
        var widget = (AppWindow.Position, AppWindow.Size);
        Require(TrySetDashboard(true));
        AppWindow.MoveAndResize(new(work.X + 30, work.Y + 20, 700, 500));
        var dashboard = (AppWindow.Position, AppWindow.Size);
        var open = WindowStateStore.Parse(WindowStateStore.Serialize(WindowToSave()!))!;
        Require(open is { Dashboard: true, DashboardPlace.Width: 700 } && open.Width == widget.Size.Width && open.X == widget.Position.X);
        SetDashboard(false);
        AppWindow.Move(new(work.X + 5, work.Y + 5));
        (_dashboardBounds, _normalBounds, _saved) = (null, null, open);
        PlaceAtStart();
        RestoreView();
        Require(OnDashboard && (AppWindow.Position, AppWindow.Size).Equals(dashboard) && WindowToSave() == open);
        SetDashboard(false);
        Require((AppWindow.Position, AppWindow.Size).Equals(widget) && WindowToSave() is { Dashboard: false, DashboardPlace.Width: 700 });
        ToggleCompact();
        Selector.Visibility = Visibility.Visible;
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        Selector.Visibility = Visibility.Collapsed;
        QuotaPreview.Visibility = Visibility.Visible;
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        QuotaPreview.Visibility = Visibility.Collapsed;
        _dialog = new CompositionDialog(_active, _ => throw new IOException());
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        _dialog = null;
        _workspacePolicy = null;
        UpdateWorkspaceViews();
        Require(!CompactButton.IsEnabled && SourcesButton.IsEnabled);
        Require(Escape() && !_compact);
        Require(CompactReturnTarget == SourcesButton && CompactReturnTarget.IsEnabled && CompactReturnTarget.IsTabStop);
        Require(SourceIntro.Visibility == Visibility.Visible && WorkspaceAction is { Visibility: Visibility.Visible, IsEnabled: true, Content: "Choose sources" });
        Require(!AppWindow.IsVisible && _tray is null && _readTask.IsCompleted);
        _closing = true;
        _compositionStop?.Dispose();
        return checks;
    }

    // Sources is the consent of the user: nothing that is on is out of sight, a draft is never told as a fact,
    // and Save returns exactly what the boxes show.
    internal int VerifySources(Func<string, SourcePermissions> load)
    {
        int checks = 0;
        void Require(bool pass, string what)
        {
            if (!pass) throw new InvalidOperationException($"Failed: {what}");
            checks++;
        }
        T Part<T>(string name) => (T)Selector.FindName(name);
        string Footer() => Part<TextBlock>("Summary").Text;
        string[]? saved = null;
        Selector.Completed += ids => saved = ids;
        Selector.Visibility = Visibility.Visible;
        var groups = new[] { "PcChoices", "AiChoices", "MoreAiChoices", "ImportChoices" }.Select(Part<StackPanel>).ToArray();
        var rows = groups.SelectMany(group => group.Children.Cast<StackPanel>().Select(row =>
            (Group: group.Name, Row: row, Box: (CheckBox)row.Children[0], Id: AutomationProperties.GetAutomationId(row.Children[0])["Source-".Length..]))).ToArray();
        Require(rows.Select(r => r.Id).Order().SequenceEqual(SourcePermissions.Supported.Order()), "every source has one row");
        foreach (var on in new[] { [], ["zcode"], ["kimi-snapshot", "history"], ["antigravity", "claude-callback"], SourcePermissions.Supported.ToArray() })
        {
            Selector.Open(load($$"""{"version":1,"enabled":[{{string.Join(',', on.Select(id => $"\"{id}\""))}}]}"""), confirmed: true, atAi: on.Length == 1);
            var scene = $"with {(on.Length > 2 ? "every source" : string.Join(" and ", on.DefaultIfEmpty("nothing")))} on";
            foreach (var (group, row, box, id) in rows)
            {
                var inSight = row.Visibility == Visibility.Visible &&
                    (group switch { "MoreAiChoices" => "MoreAi", "ImportChoices" => "Imports", _ => null } is not { } fold || Part<Expander>(fold).IsExpanded);
                if (box.IsChecked != on.Contains(id) || box.IsChecked == true && !inSight || id == "antigravity" && inSight != on.Contains(id))
                    throw new InvalidOperationException($"Failed: {id} {scene}");
                if (row.Children.OfType<Expander>().SingleOrDefault() is { } guide)
                    Require(guide.Visibility == Visibility.Visible == on.Contains(id), $"the guide of {id} {scene}");
            }
            Selector.UpdateLayout();
            var top = Part<TextBlock>(on.Length == 1 ? "AiTitle" : "Consent").TransformToVisual(Part<ScrollViewer>("Scroll")).TransformPoint(default).Y;
            Require(top is >= 0 and < 20, $"it opens at the right place {scene}: {top}");
            Require(Footer() == (on.Length switch { 0 => "No sources on · Not recording", 1 => "1 source on · Not recording", 2 when on.Contains("history") => "1 source on · Recording history",
                2 => "1 source on · Not recording", _ => $"{on.Length - 2} sources on · Recording history" }), $"the footer {scene}: {Footer()}");
            typeof(SourceSelector).GetMethod("OnSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Selector, [this, null]);
            Require(saved!.Order().SequenceEqual(on.Order()), $"Save returns the same choices {scene}");
        }
        Selector.Open(load("""{"version":1,"enabled":["history"]}"""), confirmed: true);
        foreach (var (id, footer) in new[] { ("codex", "After saving: 1 source on · Recording history"), ("history", "After saving: 1 source on · Not recording"),
            ("codex", "After saving: No sources on · Not recording"), ("history", "No sources on · Recording history") })
        {
            new CheckBoxAutomationPeer(rows.Single(r => r.Id == id).Box).Toggle();
            Require(Footer() == footer, $"the footer after changing {id}: {Footer()}");
        }
        // Searching hides rows and never a choice.
        Selector.Open(load("""{"version":1,"enabled":["hardware"]}"""), confirmed: true);
        var search = Part<TextBox>("Search");
        void Type(string text)
        {
            search.Text = text;
            // A window that was never shown delivers TextChanged late.
            typeof(SourceSelector).GetMethod("Filter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Selector, null);
        }
        string[] Found() => rows.Where(r => r.Row.Visibility == Visibility.Visible).Select(r => r.Id).Order().ToArray();
        var (more, imports) = (Part<Expander>("MoreAi"), Part<Expander>("Imports"));
        Require(AutomationProperties.GetName(search) == "Search sources" && !more.IsExpanded && !imports.IsExpanded, "a named search over folded lists");
        Type("KIRO");
        Require(Found().SequenceEqual(new[] { "kiro" }) && more is { IsExpanded: true, Visibility: Visibility.Visible } &&
            imports.Visibility == Visibility.Collapsed && Part<TextBlock>("PcTitle").Visibility == Visibility.Collapsed &&
            Part<TextBlock>("AiConsent").Visibility == Visibility.Visible, "a name opens its list and leaves empty groups out");
        new CheckBoxAutomationPeer(rows.Single(r => r.Id == "kiro").Box).Toggle();
        Type("through PresentMon");
        Require(Found().SequenceEqual(new[] { "gaming" }) && more.Visibility == Visibility.Collapsed &&
            Part<TextBlock>("AiTitle").Visibility == Visibility.Collapsed, "what a source reads is searched too");
        Type("no such source");
        Require(Found().Length == 0 && Part<TextBlock>("NoMatches").Visibility == Visibility.Visible, "it says when nothing fits");
        typeof(SourceSelector).GetMethod("OnSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Selector, [this, null]);
        Require(saved!.Order().SequenceEqual(new[] { "hardware", "kiro" }), "hidden choices are saved");
        Type("");
        Require(Found().Length == rows.Length - 1 && Part<TextBlock>("NoMatches").Visibility == Visibility.Collapsed &&
            more.IsExpanded && !imports.IsExpanded, "clearing restores the lists, with what was chosen in sight");
        Type("kiro");
        void Escape() => typeof(SourceSelector).GetMethod("Escape", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Selector, null);
        saved = [];
        Escape();
        Require(search.Text == "" && saved is { Length: 0 } && Found().Length == rows.Length - 1, "Escape empties the search first");
        Escape();
        Require(saved is null, "and then leaves the page");
        Type("kiro");
        Selector.Open(load("""{"version":1,"enabled":["hardware"]}"""), confirmed: true);
        Require(search.Text == "" && Found().Length == rows.Length - 1 && !more.IsExpanded, "it opens without a search");
        Selector.Open(load("{"), confirmed: false);
        Require(rows.All(r => !r.Box.IsEnabled) && !Part<Button>("Save").IsEnabled && Part<TextBlock>("PolicyNote").Visibility == Visibility.Visible,
            "a file that cannot be read is explained and never overwritten");
        Selector.Visibility = Visibility.Collapsed;
        // A source without a card leaves the page empty, and must not look as if it were off.
        _workspacePolicy = load("""{"version":1,"enabled":["opencode-activity"]}""");
        _workspacePolicyConfirmed = true;
        _workspace = WidgetWorkspace.Ai;
        UpdateWorkspaceViews();
        Require(SourceIntro.Visibility == Visibility.Visible && WorkspaceTitle.Text == "One more step" && WorkspaceAction.Content is "Configure metrics",
            $"an AI source without a card: {WorkspaceTitle.Text}");
        // The next start opens its view at once. Its rows, all that Compact would show, come with the saved layout.
        _closing = false;
        _workspacePolicy = load("""{"version":1,"enabled":["hardware","opencode-activity"]}""");
        _workspace = WidgetWorkspace.Game;
        _saved = new(0, 0, 420, 520, Compact: true, Ai: true);
        RestoreView();
        Require(_workspace == WidgetWorkspace.Ai && !_compact, "the view of a source without a card comes back");
        Install(Prepare(new MetricComposition([new(CompositionKind.Text, "ai.opencode.activity.latest.tokens.input", "0")])));
        RestoreCompact();
        Require(_compact, "Compact comes back with the saved layout");
        ToggleCompact();
        // A place comes back as it was while it is whole on its display, and is brought inside when it is not.
        // The invisible border of a snapped window lies outside, and it keeps its edge.
        var work = DisplayArea.Primary.WorkArea;
        var border = (int)(7 * _scale);
        foreach (var (x, height, kept) in new[] { (30, 560, true), (-border, 560, true), (-100, 560, false), (-400, 560, false), (100, work.Height + 200, false) })
        {
            _saved = new(work.X + x, work.Y + 40, 440, height, false);
            PlaceAtStart();
            var at = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
            Require(kept ? at.Equals(new RectInt32(work.X + x, work.Y + 40, 440, height))
                : at.X >= work.X - border && at.Y >= work.Y && at.Width == 440 && at.Height == Math.Min(height, work.Height + border), $"a saved place at {x}, {height} high");
        }
        _closing = true;
        _compositionStop?.Dispose();
        return checks;
    }
}
