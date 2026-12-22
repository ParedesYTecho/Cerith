#nullable enable

using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;

namespace Cerith.WidgetHost;

public sealed partial class MainWindow : Window
{
    private const string UnconfirmedSources = "The service has not confirmed these choices. Stop any older version or other session.";
    private readonly MetricCompositionStore _store = new(MetricCompositionStore.DefaultPath);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _compositionStop;
    private MetricSubscription[] _subscriptions = [];
    private Task _readTask = Task.CompletedTask;
    private Task _operation = Task.CompletedTask;
    private Task _supervision = Task.CompletedTask;
    private readonly ServiceSupervisor _supervisor =
        new(ServiceSupervisor.ResolvePath(Environment.GetCommandLineArgs().Skip(1), AppContext.BaseDirectory));
    private MetricComposition _active = MetricComposition.Default;
    private PreparedComposition? _installed;
    private SourcePermissions? _workspacePolicy;
    private bool _workspacePolicyConfirmed;
    private bool _presentMonNeeded;
    private WidgetWorkspace _workspace = WidgetWorkspace.Game;
    private CompositionLoad _baseline = new(CompositionLoadState.Missing, null, null);
    private bool _busy;
    private CompositionDialog? _dialog;
    private SourcePermissions? _editingSources;
    private bool _closing;
    private TrayIcon? _tray;
    private HistoryWindow? _history;
    private double _scale;
    private readonly DisplayArea? _startupDisplay;
    private readonly List<MetricReadout> _overview = [];
    private readonly List<(QuotaPreset Page, QuotaCard Card)> _glanceCards = [];
    private CancellationTokenSource? _glanceStop;
    private (SourcePermissions Policy, MetricSubscription[] Layout)? _glanceFor;
    private Task _glance = Task.CompletedTask;
    private int _page;
    private bool _details;
    private bool _compact;
    private bool _preferCompact;
    private RectInt32? _normalBounds;
    private bool _overviewPending;
    private bool _windowDisplayed;
    private ImmutableArray<(int Start, int Count, bool Fits)> _pages = [];
    private sealed record PreparedComposition(MetricComposition Composition, MetricSubscription[] Subscriptions,
        List<(UIElement Element, MetricSubscription Subscription, Action<MetricSubscription> Apply)> Elements,
        List<(MetricReadout Element, MetricSubscription Subscription)> Overview,
        List<(MetricReadout Element, MetricSubscription Subscription)> Compact,
        WidgetWorkspaceProjection Game, WidgetWorkspaceProjection Ai)
    {
        internal WidgetWorkspaceProjection View(WidgetWorkspace workspace) => workspace == WidgetWorkspace.Game ? Game : Ai;
    }

    private double _wordmarkWidth;

    // Show the wordmark only whole: a narrow window clipped it to "Ceritl". The mark (16 margin, 20 icon, 9 spacing) stays.
    private void FitWordmark(double available)
    {
        if (_wordmarkWidth == 0)
        {
            Wordmark.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _wordmarkWidth = Wordmark.DesiredSize.Width;
        }
        Wordmark.Visibility = available >= 45 + _wordmarkWidth ? Visibility.Visible : Visibility.Collapsed;
    }

    public MainWindow(DisplayArea? startupDisplay = null)
    {
        _startupDisplay = startupDisplay;
        InitializeComponent();
        Selector.Completed += FinishSources;
        _windowDisplayed = WindowDisplayed;
        AppWindow.Changed += OnDisplayChanged;
        WorkspacePicker.Changed += ChangeWorkspace;
        WorkspacePicker.QuotaRequested += OpenQuota;
        OverviewViewport.SizeChanged += (_, _) => ScheduleOverviewPage();
        OverviewNavigation.SizeChanged += (_, _) => ScheduleOverviewPage();
        OverviewPanel.SizeChanged += (_, _) => { if (GlanceShown) ScheduleOverviewPage(); };
        Title = "Cerith";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDrag);
        TitleDrag.SizeChanged += (_, e) => FitWordmark(e.NewSize.Width);
        ApplyCaptionTheme(this);
        Install(Prepare(_active));
        Root.Loaded += OnLoaded;
        AppWindow.Closing += OnClosing;
        _tray = new TrayIcon(this, () => _compact, ToggleCompact, ShowHistory,
            () => (CanSetScreen, OnScreen), TrySetScreen);
    }

    internal static void ApplyCaptionTheme(Window window)
    {
        if (WidgetThemeArguments.TryParse(Environment.GetCommandLineArgs().Skip(1), out var theme))
            window.AppWindow.TitleBar.PreferredTheme = theme switch
            {
                WidgetThemePreference.Light => TitleBarTheme.Light,
                WidgetThemePreference.Dark => TitleBarTheme.Dark,
                _ => TitleBarTheme.UseDefaultAppMode
            };
    }

    private void OnHistory(object sender, RoutedEventArgs args) => ShowHistory();

    private void ShowHistory()
    {
        if (_closing) return;
        if (_history is null)
        {
            _history = new HistoryWindow(AppWindow);
            _history.Closed += (_, _) => _history = null;
        }
        if (_history.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        _history.Activate();
    }

    internal void BringForward()
    {
        if (!_closing) _tray?.Show();
    }

    private void StartSupervision()
    {
        if (File.Exists(_supervisor.ServicePath))
            _supervision = Task.Run(() => _supervisor.RunAsync(_lifetime.Token));
        else if (!SingleInstance.IsRunning(SingleInstance.ServiceName))
            Warn("Telemetry service not found; metrics stay unavailable.");
    }

    private static PreparedComposition Prepare(MetricComposition composition)
    {
        var subscriptions = MetricSubscription.ForDistinctMetrics(composition.Rows.Select(row => new MetricId(row.Id)),
            new MetricConnectionAttempt(), MetricIpcProtocol.LocalPipeName);
        var elements = new List<(UIElement Element, MetricSubscription Subscription, Action<MetricSubscription> Apply)>();
        foreach (var row in composition.Rows)
        {
            var spec = new MetricPresentationSpec(new MetricId(row.Id), row.Format);
            var subscription = subscriptions.Single(item => item.MetricId == spec.MetricId);
            UIElement element;
            Action<MetricSubscription> apply;
            if (row.Kind == CompositionKind.Text)
            {
                var readout = new MetricReadout(spec, offerPreview: true);
                element = readout;
                apply = readout.Apply;
            }
            else
            {
                var range = new MetricRangeSpec(spec, row.Minimum!.Value, row.Maximum!.Value);
                if (row.Kind == CompositionKind.Bar)
                {
                    var bar = new MetricBar(range);
                    element = bar;
                    apply = bar.Apply;
                }
                else if (row.Kind == CompositionKind.Ring)
                {
                    var ring = new MetricRing(range);
                    element = ring;
                    apply = ring.Apply;
                }
                else if (row.Kind == CompositionKind.Sparkline)
                {
                    var sparkline = new MetricSparkline(range);
                    element = sparkline;
                    apply = sparkline.Apply;
                }
                else
                    throw new InvalidOperationException("Unknown composition renderer.");
            }
            elements.Add((element, subscription, apply));
        }
        var overview = composition.OverviewRows().Select(row =>
            (new MetricReadout(new MetricPresentationSpec(new MetricId(row.Id), row.Format), overview: true),
             subscriptions.Single(item => item.MetricId == new MetricId(row.Id)))).ToList();
        var game = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Game);
        var ai = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Ai);
        var compact = game.Compact.Concat(ai.Compact).Select(row =>
            (new MetricReadout(new MetricPresentationSpec(new MetricId(row.Id), row.Format)),
             subscriptions.Single(item => item.MetricId == new MetricId(row.Id)))).ToList();
        return new PreparedComposition(composition, subscriptions, elements, overview, compact, game, ai);
    }

    private void Install(PreparedComposition prepared)
    {
        if (_closing) return;
        _subscriptions = prepared.Subscriptions;
        _compositionStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _active = prepared.Composition;
        _installed = prepared;
        foreach (var (_, subscription, apply) in prepared.Elements)
        {
            subscription.Updated += apply;
            apply(subscription);
        }
        foreach (var (readout, subscription) in prepared.Overview)
        {
            readout.PresentationChanged += RefreshIfCurrent;
            readout.SizeChanged += (_, _) => RefreshIfCurrent();
            subscription.Updated += readout.Apply;
            readout.Apply(subscription);

            void RefreshIfCurrent()
            {
                if (InCurrentWorkspace(subscription)) ScheduleOverviewPage();
            }
        }
        RenderWorkspace();
        if (OnScreen)
        {
            if (CanShowWorkspace) BindScreen();
            else SetScreen(false);
        }
    }

    private bool InCurrentWorkspace(MetricSubscription subscription) =>
        WidgetWorkspaceProjection.ForMetric(subscription.MetricId.Value) == _workspace;

    private bool CanShowWorkspace => _installed?.View(_workspace) is { Details.IsEmpty: false } view &&
        _workspacePolicy?.Enabled.Any(SourceSelector.CountsAsSource) == true &&
        WorkspaceState(view) != WorkspaceViewState.ConfigureMetrics;

    private void ChangeWorkspace(WidgetWorkspace workspace)
    {
        if (_closing || _busy || _compact || OnScreen || _workspace == workspace) return;
        _tray?.DismissPreview();
        _workspace = workspace;
        RenderWorkspace();
    }

    // Keep every reader and its latest snapshot; move only the prepared presentation controls.
    private void RenderWorkspace()
    {
        if (_installed is not { } prepared) return;
        MetricsPanel.Children.Clear();
        OverviewPanel.Children.Clear();
        CompactPanel.Children.Clear();
        _overview.Clear();
        _pages = [];
        _page = 0;
        OverviewNavigation.Visibility = Visibility.Collapsed;
        foreach (var (element, subscription, _) in prepared.Elements)
            if (InCurrentWorkspace(subscription)) MetricsPanel.Children.Add(element);
        foreach (var (readout, subscription) in prepared.Overview)
            if (InCurrentWorkspace(subscription)) _overview.Add(readout);
        foreach (var (readout, subscription) in prepared.Compact)
        {
            subscription.Updated -= readout.Apply;
            if (!InCurrentWorkspace(subscription)) continue;
            subscription.Updated += readout.Apply;
            readout.Apply(subscription);
            CompactPanel.Children.Add(readout);
        }
        DetailsView.ChangeView(null, 0, null, true);
        UpdateWorkspaceViews();
        ScheduleOverviewPage();
    }

    private void ScheduleOverviewPage()
    {
        if (_overviewPending || _closing || !_windowDisplayed || NormalShell.Visibility != Visibility.Visible ||
            _compact || OnScreen || !GlanceShown && (_details || !CanShowWorkspace)) return;
        _overviewPending = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            _overviewPending = false;
            if (!_closing && ScreenVisible) ShowOverviewPage();
        }))
            _overviewPending = false;
    }

    // In AI the overview is one card per enabled quota source, whatever rows the layout has.
    private bool GlanceShown => !OnScreen && !(_details && CanShowWorkspace) && !QuotaPages().IsEmpty;

    private void ShowGlance()
    {
        var pages = QuotaPages();
        if (!_glanceCards.Select(c => c.Page).SequenceEqual(pages))
        {
            _glanceCards.Clear();
            foreach (var page in pages)
            {
                var card = new QuotaCard();
                if (ClientReading.Name(page.Grant) is { } client)
                    card.AllowRefresh(client, () => ClientReading.RequestAsync(_supervisor.ServicePath, page.Grant, client));
                _glanceCards.Add((page, card));
            }
            ClearGlance("Waiting for readings");
        }
        // Layout rows the cards do not cover, such as activity or an import, keep their own readout below.
        var covered = pages.SelectMany(p => p.Composition.Rows).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        // Sources with a reading first; the order changes only when one gains or loses all its readings.
        var content = _glanceCards.OrderBy(c => c.Card.HasReadings ? 0 : 1).Select(c => (UIElement)c.Card)
            .Concat(CanShowWorkspace ? _overview.Where(r => !covered.Contains(r.MetricId.Value)) : Array.Empty<MetricReadout>()).ToArray();
        if (!OverviewPanel.Children.SequenceEqual(content))
        {
            if (!OverviewPanel.Children.OfType<QuotaCard>().Any()) OverviewScroll.ChangeView(null, 0, null, true);
            OverviewPanel.Children.Clear();
            foreach (var element in content) OverviewPanel.Children.Add(element);
        }
        _pages = [];
        OverviewNavigation.Visibility = Visibility.Collapsed;
        OverviewScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        OverviewScroll.UpdateLayout();
        // Cards shrink while readings are withdrawn; keep the focus of someone already reading them.
        OverviewScroll.IsTabStop = OverviewScroll.ScrollableHeight > 0 || OverviewScroll.XamlRoot is { } root &&
            ReferenceEquals(FocusManager.GetFocusedElement(root), OverviewScroll);
    }

    private void ClearGlance(string status)
    {
        foreach (var (page, card) in _glanceCards) card.Apply(GlanceCard.Waiting(page.Label, status));
    }

    private void RenderGlance(MetricSubscription[] readings)
    {
        var byId = readings.ToDictionary(r => r.MetricId.Value, StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var before = _glanceCards.Select(c => c.Card.HasReadings).ToArray();
        foreach (var (page, card) in _glanceCards)
            card.Apply(GlanceCard.Create(page, i => byId.GetValueOrDefault(page.Composition.Rows[i].Id)?.Descriptor,
                i => byId.GetValueOrDefault(page.Composition.Rows[i].Id)?.Snapshot, now));
        if (!before.SequenceEqual(_glanceCards.Select(c => c.Card.HasReadings))) ScheduleOverviewPage();
    }

    // The cards read only while they are on screen. Anything that hides them closes the readers they opened.
    private void SyncGlance()
    {
        bool wanted = !_closing && !_compact && _compositionStop is not null && ScreenVisible && GlanceShown;
        if (wanted && _glanceFor is { } current && ReferenceEquals(current.Policy, _workspacePolicy) &&
            ReferenceEquals(current.Layout, _subscriptions)) return;
        _glanceStop?.Cancel();
        _glanceStop = null;
        _glanceFor = null;
        // Without a reader behind them the old amounts must not stay on the cards.
        ClearGlance("Waiting for readings");
        if (!wanted) return;
        ShowGlance();
        _glanceFor = (_workspacePolicy!, _subscriptions);
        _glanceStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _glance = WatchGlanceAsync(_glance, _workspacePolicy!, QuotaPages(), _subscriptions, _glanceStop);
    }

    private async Task WatchGlanceAsync(Task previous, SourcePermissions saved, ImmutableArray<QuotaPreset> pages,
        MetricSubscription[] layout, CancellationTokenSource stop)
    {
        await previous;
        bool Confirmed() => ReadSources() is { State: SourcePolicyState.Valid } current &&
            current.Enabled.SetEquals(saved.Enabled) && IsConfirmed(saved);
        try
        {
            // The service can restart. Withdraw every reading, then wait until it confirms the same choices.
            while (!await QuotaPreset.WatchAsync(pages, MetricIpcProtocol.LocalPipeName, Confirmed, RenderGlance, stop.Token, layout))
            {
                stop.Token.ThrowIfCancellationRequested();
                bool changed = await Task.Run(() => !ReadSources().Enabled.SetEquals(saved.Enabled), stop.Token);
                ClearGlance(changed ? "Your sources changed. Open Sources to reconnect"
                    : "Waiting for the service to confirm your sources");
                await Task.Delay(TimeSpan.FromSeconds(1), stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!stop.IsCancellationRequested) ClearGlance("Readings could not be displayed");
        }
        finally
        {
            // Closing cancels through the lifetime, so this can end while SyncGlance still holds the source.
            // _glanceFor stays: a failed render must not restart in a loop.
            if (ReferenceEquals(_glanceStop, stop)) _glanceStop = null;
            stop.Dispose();
        }
    }

    private void ShowOverviewPage()
    {
        if (!_closing && !_compact && GlanceShown)
        {
            ShowGlance();
            return;
        }
        if (_closing || _details || _compact || OnScreen || !CanShowWorkspace || OverviewViewport.ActualWidth <= 0) return;
        double width = OverviewViewport.ActualWidth;
        // The star row already excludes the navigation's actual arranged height.
        double availableHeight = Math.Max(0, OverviewViewport.ActualHeight);
        int anchor = _pages.IsEmpty ? 0 : _pages[Math.Clamp(_page, 0, _pages.Length - 1)].Start;
        var heights = new double[_overview.Count];
        var room = new Size(width, availableHeight);
        for (int index = 0; index < _overview.Count; index++)
            heights[index] = _overview[index].MeasureOverview(room);
        _pages = MetricComposition.OverviewPages(heights, availableHeight);
        if (_pages.IsEmpty) return;
        _page = 0;
        while (_page + 1 < _pages.Length && _pages[_page + 1].Start <= anchor) _page++;
        var (start, count, fits) = _pages[_page];
        bool same = OverviewPanel.Children.Count == count;
        for (int i = 0; same && i < count; i++)
            same = ReferenceEquals(OverviewPanel.Children[i], _overview[start + i]);
        if (!same)
        {
            OverviewPanel.Children.Clear();
            for (int i = start; i < start + count; i++) OverviewPanel.Children.Add(_overview[i]);
            OverviewScroll.ChangeView(null, 0, null, true);
        }
        for (int i = start; i < start + count; i++) _overview[i].AlignOverviewValue(!fits);
        OverviewScroll.IsTabStop = !fits;
        OverviewScroll.VerticalScrollBarVisibility = fits ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        string page = $"Page {_page + 1}/{_pages.Length} · Metrics {start + 1}–{start + count}/{_overview.Count}";
        if (!fits) page = $"Page {_page + 1}/{_pages.Length} · Scroll for details";
        if (PageText.Text != page) PageText.Text = page;
        // A single oversized metric still needs a visible keyboard scrolling cue.
        var multiple = _pages.Length > 1;
        OverviewNavigation.Visibility = multiple || !fits ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.Visibility = NextButton.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = _page > 0;
        NextButton.IsEnabled = _page + 1 < _pages.Length;
    }

    private void OnPrevious(object sender, RoutedEventArgs args)
    {
        if (_closing || _details || _page == 0) return;
        _page--;
        ScheduleOverviewPage();
    }
    private void OnNext(object sender, RoutedEventArgs args)
    {
        if (_closing || _details || _page + 1 >= _pages.Length) return;
        _page++;
        ScheduleOverviewPage();
    }
    private void OnToggleDetails(object sender, RoutedEventArgs args) => ToggleDetails();

    private void ToggleDetails()
    {
        if (_closing) return;
        _details = !_details;
        UpdateWorkspaceViews();
        var detailsName = _details ? "Back to overview" : "Composition details";
        AutomationProperties.SetName(DetailsButton, detailsName);
        ToolTipService.SetToolTip(DetailsButton, detailsName);
        DetailsButton.Content = _details ? "" : "";
        if (!_details) ScheduleOverviewPage();
    }

    private bool OnScreen => Screen.Visibility == Visibility.Visible;
    private bool WindowDisplayed => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
    private bool ScreenVisible => NormalShell.Visibility == Visibility.Visible && WindowDisplayed;

    private void OnDisplayChanged(AppWindow window, AppWindowChangedEventArgs args)
    {
        if (_closing) return;
        bool displayed = WindowDisplayed;
        if (_windowDisplayed == displayed) return;
        _windowDisplayed = displayed;
        if (OnScreen) Screen.SetListening(ScreenVisible);
        else if (displayed) ScheduleOverviewPage();
        SyncGlance();
    }

    private void ShowNormalShell(bool visible)
    {
        NormalShell.Visibility = NormalActions.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (OnScreen) Screen.SetListening(ScreenVisible);
        else if (visible) ScheduleOverviewPage();
        SyncGlance();
    }

    private bool CanSetScreen => !_closing && !_busy && !_compact && ScreenButton.IsEnabled
        && NormalShell.Visibility == Visibility.Visible && Selector.Visibility != Visibility.Visible;

    private void OnToggleScreen(object sender, RoutedEventArgs args) => TrySetScreen(!OnScreen);

    private bool TrySetScreen(bool show)
    {
        if (!CanSetScreen) return false;
        if (show == OnScreen) return true;
        SetScreen(show);
        if (show && ScreenVisible) Screen.FocusReadings();
        return true;
    }

    private void OnWindowKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Escape || _closing || args.Handled) return;
        args.Handled = HandlePresentationEscape(args.KeyStatus.WasKeyDown, () => _tray?.DismissPreview() == true);
    }

    private bool HandlePresentationEscape(bool repeated, Func<bool> dismissOverlay)
    {
        Action? leave = null;
        if (!_busy && _dialog is null && Selector.Visibility != Visibility.Visible && QuotaPreview.Visibility != Visibility.Visible)
        {
            if (_compact && CompactShell.Visibility == Visibility.Visible) leave = LeaveCompact;
            else if (OnScreen && NormalShell.Visibility == Visibility.Visible) leave = LeaveScreen;
        }
        return OverlayPreview.HandleEscape(repeated, dismissOverlay, leave);

        void LeaveCompact() => ToggleCompact(FocusState.Keyboard);

        void LeaveScreen()
        {
            SetScreen(false);
            ScreenButton.Focus(FocusState.Keyboard);
        }
    }

    private void SetScreen(bool show)
    {
        Screen.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) BindScreen();
        else Screen.Clear();
        ScreenLabel.Text = show ? "Back to widget" : "Second screen";
        AutomationProperties.SetName(ScreenButton, ScreenLabel.Text);
        ToolTipService.SetToolTip(ScreenButton, show
            ? "Return to the widget (Escape)"
            : "Turn this window into a panel. Move it to your preferred display.");
        UpdateWorkspaceViews();
        if (!show && !_details) ScheduleOverviewPage();
    }

    private void BindScreen()
    {
        if (_installed is { } prepared && prepared.View(_workspace).Details is { IsEmpty: false } rows)
            Screen.Bind(new MetricComposition(rows), _subscriptions, ScreenVisible);
    }

    private void UpdateWorkspaceViews()
    {
        bool showReadings = CanShowWorkspace;
        bool game = _workspace == WidgetWorkspace.Game;
        string title = game ? "Gaming" : "AI";
        var guidance = _installed is { } prepared ? WorkspaceState(prepared.View(_workspace)) : WorkspaceViewState.ChooseSources;
        var hint = guidance switch
        {
            WorkspaceViewState.ChooseSources => "In Sources, enable " +
                (game ? "Hardware or Gaming" : "an AI source") +
                ". Use Cerith's Save and restart. Only reported readings appear.",
            WorkspaceViewState.CheckSources => "Open Sources to check the saved choices.",
            WorkspaceViewState.ConfirmSources => "Waiting for the local service to confirm your sources.",
            WorkspaceViewState.ConfigureMetrics when _baseline.State is CompositionLoadState.Missing or CompositionLoadState.Valid
                => "Open Configure metrics to add readings to this workspace.",
            WorkspaceViewState.ConfigureMetrics => "The saved layout could not be edited. Its file was preserved.",
            _ => ""
        };
        var quotas = QuotaPages();
        bool glance = GlanceShown;
        if (guidance == WorkspaceViewState.ConfigureMetrics && _installed?.View(_workspace).Details.IsEmpty == false)
            hint = "Your layout only contains readings from disabled sources. " + hint;
        WorkspacePicker.SetQuotas(quotas);
        WorkspacePicker.Visibility = OnScreen ? Visibility.Collapsed : Visibility.Visible;
        WorkspacePicker.IsEnabled = !_closing && !_busy;
        ScreenWorkspace.Visibility = OnScreen ? Visibility.Visible : Visibility.Collapsed;
        ScreenWorkspace.Text = title + " panel";
        WorkspaceTitle.Text = game ? "Gaming performance" : "AI quota and activity";
        WorkspaceHint.Text = hint;
        WorkspaceStatus.Text = guidance == WorkspaceViewState.ChooseSources ? hint : "";
        WorkspaceStatus.Visibility = !OnScreen && showReadings && WorkspaceStatus.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        SourceIntro.Visibility = !OnScreen && !showReadings && !glance ? Visibility.Visible : Visibility.Collapsed;
        DetailsView.Visibility = !OnScreen && showReadings && _details ? Visibility.Visible : Visibility.Collapsed;
        OverviewView.Visibility = glance || !OnScreen && showReadings && !_details ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Visibility = OnScreen ? Visibility.Collapsed : Visibility.Visible;
        DetailsButton.IsEnabled = showReadings && !OnScreen;
        CompactButton.IsEnabled = showReadings && !_busy &&
            guidance is WorkspaceViewState.Configured or WorkspaceViewState.ConfirmSources;
        ScreenButton.IsEnabled = showReadings && !_busy && !_closing;
        CompactWorkspace.Text = title;
        bool showCompact = showReadings && guidance != WorkspaceViewState.ConfirmSources;
        CompactPanel.Visibility = showCompact ? Visibility.Visible : Visibility.Collapsed;
        CompactStatus.Visibility = showCompact ? Visibility.Collapsed : Visibility.Visible;
        CompactStatus.Text = showReadings
            ? "Waiting for source confirmation. Expand to check Sources."
            : "No readings to show. Expand to choose sources or edit metrics.";
        PresentMonHint.Visibility = game && _presentMonNeeded ? Visibility.Visible : Visibility.Collapsed;
        SyncGlance();
        if (glance) ScheduleOverviewPage();
    }

    private WorkspaceViewState WorkspaceState(WidgetWorkspaceProjection view) => _workspacePolicy is { } policy
        ? view.State(policy.State, policy.Enabled, _workspacePolicyConfirmed)
        : WorkspaceViewState.ChooseSources;

    private void RestoreCompact()
    {
        if (_closing || !_preferCompact || _installed is not { } prepared) return;
        if (WidgetWorkspaceProjection.CompactStartup(_workspace, WorkspaceState(prepared.Game), WorkspaceState(prepared.Ai))
            is not { } workspace) return;
        ChangeWorkspace(workspace);
        WorkspacePicker.SelectWorkspace(workspace);
        ToggleCompact();
    }

    private void OnToggleCompact(object sender, RoutedEventArgs args) => ToggleCompact();

    private Button CompactReturnTarget => CompactButton.IsEnabled ? CompactButton : SourcesButton;

    private void ToggleCompact() => ToggleCompact(FocusState.Programmatic);

    private void ToggleCompact(FocusState focus)
    {
        if (_closing || Selector.Visibility == Visibility.Visible || (!_compact && NormalShell.Visibility != Visibility.Visible) ||
            (!_compact && !CompactButton.IsEnabled)) return;
        if (!_compact)
        {
            if (OnScreen) SetScreen(false);
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            _normalBounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
        }
        _compact = !_compact;
        _preferCompact = _compact;
        NormalShell.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        CompactShell.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        NormalActions.Visibility = NormalShell.Visibility;
        CompactActions.Visibility = CompactShell.Visibility;
        Wordmark.Visibility = NormalShell.Visibility;
        if (_compact)
        {
            CompactShell.LayoutUpdated += UpdateCompactKeyboardScroll;
            CompactShell.LostFocus += UpdateCompactKeyboardScroll;
        }
        else
        {
            CompactShell.LayoutUpdated -= UpdateCompactKeyboardScroll;
            CompactShell.LostFocus -= UpdateCompactKeyboardScroll;
            CompactShell.IsTabStop = false;
            CompactPinButton.IsChecked = false;
            if (AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = false;
        }
        UpdateMinimumForScale();
        var current = AppWindow.Position;
        var target = _compact
            ? new RectInt32(current.X, current.Y, (int)Math.Ceiling(300d * _scale), (int)Math.Ceiling(250d * _scale))
            : _normalBounds ?? new RectInt32(current.X, current.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        MoveWithinStartupDisplay(target);
        if (_compact) ExpandButton.Focus(FocusState.Programmatic);
        else
        {
            CompactReturnTarget.Focus(focus);
            ScheduleOverviewPage();
        }
        SyncGlance();
    }

    private void UpdateCompactKeyboardScroll(object? sender, object args)
    {
        if (_closing || !_compact) return;
        // Content may start wrapping without a window resize. If it fits again while
        // being read, keep focus there until the user leaves, never activate another target.
        bool reachable = CompactShell.ViewportHeight > 0 && CompactShell.ScrollableHeight > 0;
        if (!reachable && CompactShell.IsTabStop && CompactShell.XamlRoot is { } root)
            reachable = ReferenceEquals(FocusManager.GetFocusedElement(root), CompactShell);
        if (CompactShell.IsTabStop != reachable) CompactShell.IsTabStop = reachable;
    }

    private void OnTogglePin(object sender, RoutedEventArgs args)
    {
        if (!_closing && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = CompactPinButton.IsChecked == true;
    }

    private void MoveWithinStartupDisplay(RectInt32 bounds)
    {
        if (_startupDisplay is not { } display)
        {
            AppWindow.MoveAndResize(bounds);
            return;
        }
        var work = display.WorkArea;
        var width = Math.Min(bounds.Width, work.Width);
        var height = Math.Min(bounds.Height, work.Height);
        AppWindow.MoveAndResize(new RectInt32(
            Math.Clamp(bounds.X, work.X, work.X + work.Width - width),
            Math.Clamp(bounds.Y, work.Y, work.Y + work.Height - height), width, height));
    }

    private void StartSubscriptions(bool checkStartupPolicy = false)
    {
        if (!_closing && _compositionStop is { } stop)
        {
            if (checkStartupPolicy) WatchStartupPolicyConfirmation(IsConfirmed);
            _readTask = Task.WhenAll(_subscriptions.Select(s => s.RunAsync(stop.Token)));
            UpdateWorkspaceViews();
        }
    }

    private void WatchStartupPolicyConfirmation(Func<SourcePermissions, bool> confirm)
    {
        if (_workspacePolicyConfirmed || _workspacePolicy is not { State: SourcePolicyState.Valid } policy) return;
        var readers = _subscriptions;
        var checkedReaders = new HashSet<MetricSubscription>();
        foreach (var reader in readers) reader.Updated += CheckAccepted;

        void CheckAccepted(MetricSubscription reader)
        {
            if (_closing || _workspacePolicyConfirmed || !ReferenceEquals(policy, _workspacePolicy))
            {
                Detach();
                return;
            }
            if (reader.ConnectionState == MetricConnectionState.Unavailable) checkedReaders.Remove(reader);
            // Waiting can also mean an expired frame. Check each accepted connection once.
            if (reader.ConnectionState != MetricConnectionState.Waiting || !checkedReaders.Add(reader) || !confirm(policy)) return;
            Detach();
            _workspacePolicyConfirmed = true;
            if (SourceNotice.Text == UnconfirmedSources) ShowSourceNotice(null);
            // Do not move or activate the window after the user has started interacting.
            UpdateWorkspaceViews();
        }

        void Detach()
        {
            foreach (var reader in readers) reader.Updated -= CheckAccepted;
        }
    }

    private async Task StopSubscriptions()
    {
        if (OnScreen) Screen.Clear();
        var stop = _compositionStop;
        _compositionStop = null;
        SyncGlance();
        await _glance;
        stop?.Cancel();
        try { await _readTask; }
        catch (Exception error) { Debug.WriteLine(error); }
        foreach (var subscription in _subscriptions) subscription.DetachConsumers();
        stop?.Dispose();
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        if (_closing) return;
        UpdateMinimumForScale();
        if (Root.XamlRoot is { } xamlRoot)
            xamlRoot.Changed += OnXamlRootChanged;
        var saved = _startupDisplay is null ? RestorableState() : null;
        _preferCompact = saved?.Compact == true;
        if (saved is not null)
            AppWindow.MoveAndResize(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
        else
            AppWindow.Resize(new SizeInt32(
                Math.Min((int)Math.Ceiling(420d * _scale), _startupDisplay?.WorkArea.Width ?? int.MaxValue),
                Math.Min((int)Math.Ceiling(464d * _scale), _startupDisplay?.WorkArea.Height ?? int.MaxValue)));
        var policy = ReadSources();
        ShowSelection(policy);
        StartSupervision();
        _operation = InitializeAsync();
    }

    private WindowState? RestorableState()
    {
        if (WindowStateStore.Load(WindowStateStore.DefaultPath) is not { } state
            || AppWindow.Presenter is not OverlappedPresenter presenter)
            return null;
        var bounds = new RectInt32(state.X, state.Y, state.Width, state.Height);
        if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not { } display)
            return null;
        return WindowStateStore.FitsWithin(state, presenter.PreferredMinimumWidth ?? 0, presenter.PreferredMinimumHeight ?? 0,
            display.WorkArea.Width, display.WorkArea.Height) ? state : null;
    }

    private void SaveWindowState()
    {
        // A forced-display launch, or a minimized or maximized window, must not replace the last normal bounds.
        if (_startupDisplay is not null
            || AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return;
        var bounds = _compact && _normalBounds is { } normal
            ? normal
            : new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
        try { WindowStateStore.Save(WindowStateStore.DefaultPath, new WindowState(bounds.X, bounds.Y, bounds.Width, bounds.Height, _preferCompact)); }
        // Window state is a convenience: a failed write must never block closing.
        catch (Exception error) { Debug.WriteLine(error); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SourcesButton.IsEnabled = !_closing && !busy;
        ConfigureButton.IsEnabled = SourcesButton.IsEnabled && _baseline.State is (CompositionLoadState.Missing or CompositionLoadState.Valid);
        UpdateWorkspaceViews();
    }

    private async Task InitializeAsync()
    {
        SetBusy(true);
        bool readyToRestore = false;
        try
        {
            var load = await _store.LoadAsync(_lifetime.Token);
            if (_closing) return;
            _baseline = load;
            if (load.State == CompositionLoadState.Valid)
            {
                var prepared = Prepare(load.Composition!);
                await StopSubscriptions();
                if (_closing) return;
                Install(prepared);
            }
            else if (load.State != CompositionLoadState.Missing)
                Warn("Existing layout cannot be loaded. Its file is preserved; saving disabled.");
            StartSubscriptions(checkStartupPolicy: true);
            readyToRestore = load.State is CompositionLoadState.Missing or CompositionLoadState.Valid;
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!_closing)
            {
                if (_baseline.State == CompositionLoadState.Valid)
                    Warn("Saved layout could not be applied. Its file is preserved; active metrics may be incomplete.");
                else
                {
                    _baseline = new(CompositionLoadState.Unreadable, null, null);
                    Warn("Layout load failed; saving disabled.");
                }
                StartSubscriptions(checkStartupPolicy: true);
            }
        }
        finally
        {
            SetBusy(false);
            if (readyToRestore) RestoreCompact();
        }
    }

    private void Warn(string warning)
    {
        StorageWarning.Text = warning;
        StorageWarning.Visibility = Visibility.Visible;
    }

    private static SourcePermissions ReadSources() =>
        SourcePermissions.Load(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static bool IsConfirmed(SourcePermissions policy)
    {
        try { return SingleInstance.HasLoadedPolicy(policy); }
        catch (Exception) { return false; }
    }

    private void ShowSelection(SourcePermissions policy)
    {
        _workspacePolicy = policy;
        _workspacePolicyConfirmed = !SingleInstance.ServiceClaimed || IsConfirmed(policy);
        _presentMonNeeded = false;
        if (policy.Enabled.Contains("gaming"))
        {
            try { _presentMonNeeded = !PresentMonInstallation.IsInstalled(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { Debug.WriteLine("PresentMon installation status unavailable."); }
        }
        if (policy.State == SourcePolicyState.Invalid)
            ShowSourceNotice("Cannot read sources.json. Previous collection may continue. Open Sources for details.");
        else if (!_workspacePolicyConfirmed)
            ShowSourceNotice(UnconfirmedSources);
        else ShowSourceNotice(null);
        if (OnScreen && !CanShowWorkspace) SetScreen(false);
        UpdateWorkspaceViews();
        ScheduleOverviewPage();
    }

    private void ShowSourceNotice(string? message)
    {
        SourceNotice.Text = message ?? "";
        SourceNotice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSources(object sender, RoutedEventArgs args)
    {
        if (_closing || _busy) return;
        _editingSources = ReadSources();
        ShowNormalShell(false);
        Selector.Visibility = Visibility.Visible;
        Selector.Open(_editingSources, IsConfirmed(_editingSources));
    }

    private void FinishSources(string[]? ids)
    {
        if (_closing || _editingSources is not { } baseline) return;
        _editingSources = null;
        Selector.Visibility = Visibility.Collapsed;
        ShowNormalShell(true);
        SourcesButton.Focus(FocusState.Programmatic);
        if (ids is null)
        {
            ShowSelection(ReadSources());
            return;
        }
        _operation = SaveSourcesAsync(baseline, ids);
    }

    private async Task SaveSourcesAsync(SourcePermissions baseline, string[] ids)
    {
        SetBusy(true);
        bool saved = false;
        try
        {
            var policy = await Task.Run(() => baseline.Save(ids));
            saved = true;
            // Do not rely on quitting the widget: sign-in startup may keep its service running.
            // Never signal a different session or incompatible pair.
            if (!IsConfirmed(policy)) SingleInstance.Signal(SingleInstance.ServiceName);
            if (_closing) return;
            ShowSelection(policy);
            ShowSourceNotice("Saved. Waiting for the service; previous collection may continue.");
            for (var attempt = 0; attempt < 40 && !IsConfirmed(policy); attempt++)
                await Task.Delay(250, _lifetime.Token);
            if (!_closing)
            {
                var confirmed = IsConfirmed(policy);
                _workspacePolicyConfirmed = confirmed;
                UpdateWorkspaceViews();
                ShowSourceNotice(confirmed
                    ? "This session loaded your choices. Readings depend on availability."
                    : "Saved but unconfirmed. Previous collection may continue. Stop older pairs and restart Cerith.");
                if (confirmed) await PreviewQuotasAsync(policy, QuotaPreset.Added(baseline.Enabled, policy.Enabled));
            }
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            if (!_closing) ShowSourceNotice(saved
                ? "Saved but unconfirmed. Previous collection may continue. Restart both processes."
                : "Could not save. Previous choices may still apply. Reopen Sources to check the file.");
        }
        finally
        {
            SetBusy(false);
            if (!_closing && AppWindow.IsVisible) SourcesButton.Focus(FocusState.Programmatic);
        }
    }

    private ImmutableArray<QuotaPreset> QuotaPages() =>
        _workspacePolicy is { } policy && !_readTask.IsCompleted
            ? WidgetWorkspaceProjection.QuotaPages(_workspace, policy.State, policy.Enabled, _workspacePolicyConfirmed)
            : [];

    private void OpenQuota(QuotaPreset page)
    {
        if (_closing || _busy || _compact || OnScreen || !ScreenVisible || _workspacePolicy is not { } saved) return;
        var pages = QuotaPages();
        int selected = pages.IndexOf(page);
        if (selected >= 0) _operation = InspectQuotasAsync(saved, pages, selected);
    }

    private async Task InspectQuotasAsync(SourcePermissions saved, ImmutableArray<QuotaPreset> pages, int selected)
    {
        SetBusy(true);
        try { await PreviewQuotasAsync(saved, pages, selected); }
        finally
        {
            SetBusy(false);
            if (!_closing && ScreenVisible && !WorkspacePicker.FocusQuotas())
                SourcesButton.Focus(FocusState.Programmatic);
        }
    }

    private async Task PreviewQuotasAsync(SourcePermissions saved, ImmutableArray<QuotaPreset> pages, int? selected = null)
    {
        // A failed check ends this inspection even if the same grants reappear while a page drains.
        bool valid = true;
        bool Confirmed() => valid = valid && ReadSources() is { State: SourcePolicyState.Valid } current &&
            current.Enabled.SetEquals(saved.Enabled) && IsConfirmed(saved);
        bool Visible() => AppWindow.IsVisible &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        bool inspecting = selected.HasValue;
        if (!inspecting && !Confirmed()) return;
        if (!inspecting && (pages.IsEmpty || _compact || !Visible()))
        {
            // A prior preview may have stopped on a permissions change. A confirmed re-save
            // can reconnect the layout without requiring an artificial off/on toggle.
            if (_readTask.IsCompleted) StartSubscriptions();
            return;
        }

        // Saving sources can restart the service. Only an explicit inspection can borrow
        // readers from the existing layout and keep its trends and session alerts running.
        var restore = inspecting ? null : Prepare(_active);
        ShowNormalShell(false);
        AppWindow.Changed += OnWindowChanged;
        try
        {
            if (!inspecting) await StopSubscriptions();
            if (_closing || !Visible() || !Confirmed()) return;
            QuotaPreview.Visibility = Visibility.Visible;
            await QuotaPreview.ShowAsync(pages, MetricIpcProtocol.LocalPipeName, Confirmed, _lifetime.Token,
                inspecting ? _subscriptions : null, selected ?? 0);
        }
        catch (Exception) when (!_closing) { Warn("The quota preview could not be displayed. Your layout is unchanged."); }
        finally
        {
            AppWindow.Changed -= OnWindowChanged;
            QuotaPreview.Visibility = Visibility.Collapsed;
            if (!_closing && inspecting && !Confirmed())
            {
                // Never reveal the old rows after revocation or resume them automatically.
                await StopSubscriptions();
                if (!_closing)
                {
                    _workspacePolicy = ReadSources();
                    _workspacePolicyConfirmed = false;
                    _presentMonNeeded = false;
                    Install(Prepare(_active));
                    ShowSourceNotice("Service or permissions changed. Reopen Sources and save to reconnect.");
                }
            }
            if (!_closing && restore is not null)
            {
                Install(restore);
                var current = ReadSources();
                ShowSelection(current);
                if (current.State == SourcePolicyState.Valid && IsConfirmed(current)) StartSubscriptions();
                else ShowSourceNotice("Service or permissions changed. Reopen Sources and save to reconnect.");
            }
            if (!_closing) ShowNormalShell(true);
        }

        void OnWindowChanged(AppWindow window, AppWindowChangedEventArgs args)
        {
            if (!Visible()) QuotaPreview.Dismiss();
        }
    }

    private void OnConfigure(object sender, RoutedEventArgs args)
    {
        if (_closing || _busy || _baseline.State is not (CompositionLoadState.Missing or CompositionLoadState.Valid)) return;
        _operation = ConfigureAsync();
    }

    private async Task ConfigureAsync()
    {
        SetBusy(true);
        try
        {
            var dialog = new CompositionDialog(_active) { XamlRoot = Root.XamlRoot };
            _dialog = dialog;
            ContentDialogResult result;
            try { result = await dialog.ShowAsync(); }
            finally { _dialog = null; }
            if (_closing || result != ContentDialogResult.Primary || dialog.Result is not { } draft) return;
            _ = draft.Serialize();
            var prepared = Prepare(draft);
            try { await _store.SaveAsync(draft, _baseline, _lifetime.Token); }
            catch (OperationCanceledException) when (_closing) { return; }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                if (!_closing) Warn("Save failed; active metrics unchanged. Check layout storage before retrying.");
                return;
            }
            if (_closing) return;
            _baseline = new(CompositionLoadState.Valid, draft, System.Text.Encoding.UTF8.GetBytes(draft.Serialize()));
            try
            {
                await StopSubscriptions();
                if (_closing) return;
                Install(prepared);
                StartSubscriptions();
                StorageWarning.Visibility = Visibility.Collapsed;
            }
            catch (Exception error) { Debug.WriteLine(error); Warn("Saved; application failed. Restart to load the saved layout."); }
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!_closing) Warn("Configuration could not be opened or validated.");
        }
        finally { SetBusy(false); }
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (!_closing && sender.RasterizationScale != _scale)
            UpdateMinimumForScale();
        ScheduleOverviewPage();
    }

    private void UpdateMinimumForScale()
    {
        _scale = Root.XamlRoot?.RasterizationScale ?? 1d;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)Math.Ceiling((_compact ? 260d : 360d) * _scale), _startupDisplay?.WorkArea.Width ?? int.MaxValue);
            presenter.PreferredMinimumHeight = Math.Min((int)Math.Ceiling((_compact ? 170d : 340d) * _scale), _startupDisplay?.WorkArea.Height ?? int.MaxValue);
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        if (_closing) return;
        _closing = true;
        AppWindow.Changed -= OnDisplayChanged;
        Root.Loaded -= OnLoaded;
        if (Root.XamlRoot is { } xamlRoot)
            xamlRoot.Changed -= OnXamlRootChanged;
        _lifetime.Cancel();
        QuotaPreview.Dismiss();
        _history?.Close();
        _dialog?.Hide();
        try
        {
            await _operation;
        }
        catch (Exception error) { Debug.WriteLine(error); }
        finally
        {
            SaveWindowState();
            _tray?.Dispose();
            await StopSubscriptions();
            // Supervision ends first so it cannot restart the service that is about to be stopped.
            try { await _supervision; }
            catch (OperationCanceledException) { }
            catch (Exception error) { Debug.WriteLine(error); }
            // With start with Windows on, recording continues after the window is gone.
            try { if (!StartupRegistration.IsEnabled()) await _supervisor.StopServiceAsync(); }
            catch (Exception error) { Debug.WriteLine(error); }
            _lifetime.Dispose();
            AppWindow.Closing -= OnClosing;
            Close();
        }
    }
}
