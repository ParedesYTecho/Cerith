#nullable enable
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using Cerith.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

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
        if (Environment.GetCommandLineArgs() is [_, "--verify-feature" or "--capture-feature"])
        {
            Environment.Exit(await VerifyFeaturedReading(Environment.GetCommandLineArgs()[1] == "--capture-feature"));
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
            int checks = mode == "--verify" ? fixture.VerifyPresentationEscape()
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
        Root.Measure(new Windows.Foundation.Size(344, 331));
        Root.Arrange(new Windows.Foundation.Rect(0, 0, 344, 331));
        var row = _overview[0];
        row.MinHeight = 600;
        ShowOverviewPage();
        if (OverviewNavigation.Visibility != Visibility.Visible || !OverviewScroll.IsTabStop ||
            PreviousButton.Visibility != Visibility.Collapsed || NextButton.Visibility != Visibility.Collapsed ||
            !PageText.Text.Contains("Scroll for details", StringComparison.Ordinal))
            throw new InvalidOperationException("Single overflowing metric lacks scroll guidance.");
        row.MinHeight = 0;
        ShowOverviewPage();
        if (OverviewNavigation.Visibility != Visibility.Collapsed || OverviewScroll.IsTabStop)
            throw new InvalidOperationException("Scroll guidance stayed visible after the metric fit.");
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
            Require(TrySetScreen(true) && OnScreen);
            Require(HandlePresentationEscape(false, () => true) && OnScreen);
            Require(!Escape(true) && OnScreen);
            Require(Escape() && !OnScreen);
            Require(_workspace == space && ReferenceEquals(readers, _subscriptions));
        }
        ToggleCompact();
        Selector.Visibility = Visibility.Visible;
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        Selector.Visibility = Visibility.Collapsed;
        QuotaPreview.Visibility = Visibility.Visible;
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        QuotaPreview.Visibility = Visibility.Collapsed;
        _dialog = new CompositionDialog(_active);
        Require(HandlePresentationEscape(false, () => true) && _compact);
        Require(!Escape() && _compact);
        _dialog = null;
        _workspacePolicy = null;
        UpdateWorkspaceViews();
        Require(!CompactButton.IsEnabled && SourcesButton.IsEnabled);
        Require(Escape() && !_compact);
        Require(CompactReturnTarget == SourcesButton && CompactReturnTarget.IsEnabled && CompactReturnTarget.IsTabStop);
        Require(!AppWindow.IsVisible && _tray is null && _readTask.IsCompleted);
        _closing = true;
        _compositionStop?.Dispose();
        return checks;
    }
}
