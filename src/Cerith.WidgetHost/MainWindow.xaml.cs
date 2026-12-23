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
using Microsoft.Windows.System.Power;
using Windows.Foundation;
using Windows.Graphics;

namespace Cerith.WidgetHost;

public sealed partial class MainWindow : Window
{
    private const string UnconfirmedSources = "The service has not confirmed these choices. Stop any older version or other session.";
    private const string UnappliedSources = "Saved, but not applied yet: Cerith may still read your earlier choices. Close any older version or other session of Cerith.";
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
    private readonly List<(QuotaPreset Page, QuotaCard Card)> _glanceCards = [];
    private readonly List<QuotaCard> _pcCards = [];
    private CancellationTokenSource? _glanceStop;
    private (SourcePermissions Policy, MetricSubscription[] Layout)? _glanceFor;
    private Task _glance = Task.CompletedTask;
    private bool _details;
    private const double CompactMargin = 8;
    private WindowState? _saved;
    // The saved layout is not known yet, so the readers have not started.
    private bool _loading;
    private bool _compact;
    private bool _preferCompact;
    private WindowPlace? _normalBounds;
    private double _normalHeight;
    // Where the user last left Compact, and whether they also chose its size.
    private WindowPlace? _compactBounds;
    private bool _compactSized;
    // What Compact last chose by itself: its place, its size in DIPs and the height of the cards it was for.
    private (PointInt32 Place, double Width, double Height, double Cards) _compactFit = (default, 0, double.PositiveInfinity, 0);
    private WindowPlace? _dashboardBounds;
    private bool _dashboardMaximized;
    // The dashboard was open at the last close and waits for something to show.
    private bool _preferDashboard;
    private bool _overviewPending;
    private bool _windowDisplayed;
    private sealed record PreparedComposition(MetricComposition Composition, MetricSubscription[] Subscriptions,
        List<(UIElement Element, MetricSubscription Subscription, Action<MetricSubscription> Apply)> Elements,
        List<(MetricReadout Element, MetricSubscription Subscription)> Overview,
        Dictionary<string, MetricSparklineSequence> Trends, WidgetWorkspaceProjection Game, WidgetWorkspaceProjection Ai)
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
        if (startupDisplay is null) _saved = WindowStateStore.Load(WindowStateStore.DefaultPath);
        InitializeComponent();
        Selector.Completed += FinishSources;
        _windowDisplayed = WindowDisplayed;
        AppWindow.Changed += OnDisplayChanged;
        WorkspacePicker.Changed += ChangeWorkspace;
        WorkspacePicker.QuotaRequested += OpenQuota;
        OverviewViewport.SizeChanged += (_, _) => ScheduleOverview();
        OverviewPanel.SizeChanged += (_, _) => ScheduleOverview();
        OverviewScroll.ViewChanged += (_, _) => ShowMoreBelow();
        Title = "Cerith";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDrag);
        // As tall as the title row, so the buttons of Windows stand level with those of Cerith.
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        TitleDrag.SizeChanged += (_, e) => FitWordmark(e.NewSize.Width);
        ApplyCaptionTheme(this);
        Install(Prepare(_active));
        _loading = true;
        // Before it is shown: otherwise every start flashes a black window of the size Windows chose, or the widget before Compact.
        PlaceAtStart();
        ShowSelection(ReadSources());
        RestoreView();
        Root.Loaded += OnLoaded;
        AppWindow.Closing += OnClosing;
        _tray = new TrayIcon(this, () => _compact, ToggleCompact, ShowHistory,
            () => (CanSetDashboard, OnDashboard), TrySetDashboard, SaveWindowState);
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
        // Gaming readings share cards; only the AI rows outside the quota cards need their own readout.
        var overview = composition.OverviewRows().Where(row => WidgetWorkspaceProjection.ForMetric(row.Id) == WidgetWorkspace.Ai).Select(row =>
            (new MetricReadout(new MetricPresentationSpec(new MetricId(row.Id), row.Format), overview: true),
             subscriptions.Single(item => item.MetricId == new MetricId(row.Id)))).ToList();
        var game = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Game);
        var ai = WidgetWorkspaceProjection.Create(composition, WidgetWorkspace.Ai);
        var trends = game.Overview.ToDictionary(row => row.Id,
            row => new MetricSparklineSequence(new(new(new(row.Id), row.Format), 0, 100), overview: true), StringComparer.Ordinal);
        return new PreparedComposition(composition, subscriptions, elements, overview, trends, game, ai);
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
            subscription.Updated += readout.Apply;
            readout.Apply(subscription);
        }
        foreach (var subscription in prepared.Subscriptions)
            if (prepared.Trends.TryGetValue(subscription.MetricId.Value, out var trend))
                subscription.Updated += reading =>
                {
                    trend.Apply(reading.Descriptor, reading.Snapshot);
                    if (Shows(WidgetWorkspace.Game)) ScheduleOverview();
                };
        RenderWorkspace();
        if (OnDashboard && !CanShowDashboard) SetDashboard(false);
    }

    private bool InCurrentWorkspace(MetricSubscription subscription) =>
        WidgetWorkspaceProjection.ForMetric(subscription.MetricId.Value) == _workspace;

    private bool CanShowWorkspace => CanShow(_workspace);

    // The saved choices include a source for a row of this view. Without one it stays out of the dashboard and Compact.
    private bool HasSource(WidgetWorkspace workspace) => _installed?.View(workspace) is { Details.IsEmpty: false } view &&
        WorkspaceState(view) is WorkspaceViewState.Configured or WorkspaceViewState.ConfirmSources;

    // The cards of the PC keep their place while the service confirms the choices. In AI nothing is shown until then.
    private bool CanShow(WidgetWorkspace workspace) =>
        HasSource(workspace) && (workspace == WidgetWorkspace.Game || _workspacePolicyConfirmed);

    // Compact has no room for the warning that the service has not confirmed the choices, so it waits for it.
    private bool CanCompact(WidgetWorkspace workspace) => _workspacePolicyConfirmed && HasSource(workspace) ||
        workspace == WidgetWorkspace.Ai && !EnabledQuotas().IsEmpty;

    // Readers stop, and sources wait to be confirmed, while a setting is saved. Only the saved choices decide.
    private bool CanShowDashboard => HasSource(WidgetWorkspace.Game) || HasSource(WidgetWorkspace.Ai) ||
        _workspacePolicy is { } policy &&
        !WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, policy.State, policy.Enabled, confirmed: true).IsEmpty;

    private bool Shows(WidgetWorkspace workspace) => OnDashboard || _workspace == workspace;

    private void ChangeWorkspace(WidgetWorkspace workspace)
    {
        if (_closing || _busy || OnDashboard || _workspace == workspace) return;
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
        foreach (var (element, subscription, _) in prepared.Elements)
            if (InCurrentWorkspace(subscription)) MetricsPanel.Children.Add(element);
        DetailsView.ChangeView(null, 0, null, true);
        UpdateWorkspaceViews();
        ScheduleOverview();
    }

    // The dashboard and Compact always show the cards; the widget goes back to its details afterwards.
    private bool DetailsShown => _details && !_compact && !OnDashboard && CanShowWorkspace;

    private bool OverviewShown => !_closing && !DetailsShown && (OnDashboard || GlanceShown || CanShowWorkspace);

    private void ScheduleOverview()
    {
        if (_overviewPending || !_windowDisplayed || NormalShell.Visibility != Visibility.Visible || !OverviewShown) return;
        _overviewPending = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            _overviewPending = false;
            if (_closing || !ScreenVisible) return;
            ShowOverview();
            FollowCards();
        }))
            _overviewPending = false;
    }

    // In AI the overview is one card per enabled quota source, whatever rows the layout has.
    private bool GlanceShown => !DetailsShown && !QuotaPages().IsEmpty;

    private void ShowOverview()
    {
        if (!OverviewShown) return;
        var pc = Shows(WidgetWorkspace.Game) && CanShow(WidgetWorkspace.Game) ? PcCards().ToArray() : Array.Empty<UIElement>();
        var content = Shows(WidgetWorkspace.Ai) ? pc.Concat(AiCards()).ToArray() : pc;
        foreach (var card in content.OfType<QuotaCard>()) card.Large = OnDashboard;
        OverviewPanel.Fill(OnDashboard ? OverviewViewport.ActualHeight : 0);
        if (!OverviewPanel.Children.SequenceEqual(content))
        {
            var cards = OverviewPanel.Children;
            if (!content.Any(cards.Contains)) OverviewScroll.ChangeView(null, 0, null, true);
            // A card that only changes place stays in the tree, and with it the keyboard focus of its button.
            foreach (var gone in cards.Except(content).ToArray()) cards.Remove(gone);
            for (var i = 0; i < content.Length; i++)
            {
                var at = cards.IndexOf(content[i]);
                if (at < 0) cards.Insert(i, content[i]);
                else if (at != i) cards.Move((uint)at, (uint)i);
            }
            OverviewScroll.UpdateLayout();
        }
        // Cards shrink while readings are withdrawn; keep the focus of someone already reading them.
        OverviewScroll.IsTabStop = OverviewScroll.ScrollableHeight > 0 || OverviewScroll.XamlRoot is { } root &&
            ReferenceEquals(FocusManager.GetFocusedElement(root), OverviewScroll);
        ShowMoreBelow();
    }

    private void ShowMoreBelow() => OverviewMore.Visibility = OverviewScroll.ScrollableHeight - OverviewScroll.VerticalOffset > 1
        ? Visibility.Visible : Visibility.Collapsed;

    private IEnumerable<UIElement> PcCards()
    {
        if (_installed is not { } prepared || _workspacePolicy is not { } policy) return Array.Empty<UIElement>();
        var byId = prepared.Subscriptions.ToDictionary(r => r.MetricId.Value, StringComparer.Ordinal);
        var cards = PcGlance.Create(prepared.Game.Overview, policy.Enabled, id => byId.GetValueOrDefault(id) is { } held
            ? new(held.Descriptor, held.Snapshot, held.ConnectionState, prepared.Trends.GetValueOrDefault(id)) : default, DateTimeOffset.UtcNow);
        while (_pcCards.Count < cards.Length) _pcCards.Add(new QuotaCard());
        for (var i = 0; i < cards.Length; i++) _pcCards[i].Apply(cards[i]);
        return _pcCards.Take(cards.Length);
    }

    private IEnumerable<UIElement> AiCards()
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
        // Layout rows without a card, such as activity or an import, keep their own readout below. The others are in a card or off.
        // Sources with a reading first; the order changes only when one gains or loses all its readings.
        // Compact shows few of them without scrolling, so the sources closest to a limit go before the others.
        return _glanceCards.OrderBy(c => c.Card.HasReadings ? 0 : 1).ThenBy(c => _compact ? c.Card.Left ?? double.MaxValue : 0)
            .Select(c => (UIElement)c.Card)
            .Concat(CanShow(WidgetWorkspace.Ai)
                ? _installed!.Overview.Select(o => o.Element).Where(r => !QuotaPreset.HasCard(r.MetricId.Value)) : Array.Empty<MetricReadout>());
    }

    private void ClearGlance(string status)
    {
        foreach (var (page, card) in _glanceCards) card.Apply(GlanceCard.Waiting(page.Label, status));
    }

    private void RenderGlance(MetricSubscription[] readings, bool seen = false)
    {
        var byId = readings.ToDictionary(r => r.MetricId.Value, StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var before = _glanceCards.Select(c => c.Card.HasReadings).ToArray();
        foreach (var (page, card) in _glanceCards)
        {
            card.Apply(GlanceCard.Create(page, i => byId.GetValueOrDefault(page.Composition.Rows[i].Id)?.Descriptor,
                i => byId.GetValueOrDefault(page.Composition.Rows[i].Id)?.Snapshot, now));
            // The service can hold a recent reading until it has said something about every allowance.
            if (seen && page.Composition.Rows.All(row => byId.GetValueOrDefault(row.Id)?.Snapshot is not null)) card.KeepCurrent(now);
        }
        if (_compact || !before.SequenceEqual(_glanceCards.Select(c => c.Card.HasReadings))) ScheduleOverview();
    }

    // The cards read only while they are on screen. Anything that hides them closes the readers they opened.
    private void SyncGlance()
    {
        // The cards borrow the readers of the layout, so those start first.
        bool wanted = !_closing && !_loading && _compositionStop is not null && ScreenVisible && GlanceShown;
        if (wanted && _glanceFor is { } current && ReferenceEquals(current.Policy, _workspacePolicy) &&
            ReferenceEquals(current.Layout, _subscriptions)) return;
        _glanceStop?.Cancel();
        _glanceStop = null;
        _glanceFor = null;
        // Without a reader behind them the old amounts must not stay on the cards.
        ClearGlance("Waiting for readings");
        if (!wanted) return;
        ShowOverview();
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
            // A PC left on overnight must not keep asking the clients for a card that nobody can see.
            while (!await QuotaPreset.WatchAsync(pages, MetricIpcProtocol.LocalPipeName, Confirmed,
                readings => RenderGlance(readings, PowerManager.DisplayStatus != DisplayStatus.Off), stop.Token, layout))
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
        if (!_details) ScheduleOverview();
    }

    private bool OnDashboard { get; set; }
    private bool WindowDisplayed => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
    private bool ScreenVisible => NormalShell.Visibility == Visibility.Visible && WindowDisplayed;

    private void OnDisplayChanged(AppWindow window, AppWindowChangedEventArgs args)
    {
        if (_closing) return;
        bool displayed = WindowDisplayed;
        if (_windowDisplayed == displayed) return;
        _windowDisplayed = displayed;
        if (displayed) ScheduleOverview();
        SyncGlance();
    }

    private void ShowNormalShell(bool visible)
    {
        NormalShell.Visibility = NormalActions.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = visible && OnDashboard ? Visibility.Visible : Visibility.Collapsed;
        if (visible) ScheduleOverview();
        SyncGlance();
    }

    private bool CanSetDashboard => !_closing && !_busy && !_compact && DashboardButton.IsEnabled
        && NormalShell.Visibility == Visibility.Visible && Selector.Visibility != Visibility.Visible;

    private void OnToggleDashboard(object sender, RoutedEventArgs args) => TrySetDashboard(!OnDashboard);

    private bool TrySetDashboard(bool show)
    {
        if (!CanSetDashboard) return false;
        if (show == OnDashboard) return true;
        SetDashboard(show);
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
            if (_compact) leave = LeaveCompact;
            else if (OnDashboard && NormalShell.Visibility == Visibility.Visible) leave = LeaveDashboard;
        }
        return OverlayPreview.HandleEscape(repeated, dismissOverlay, leave);

        void LeaveCompact() => ToggleCompact(FocusState.Keyboard);

        void LeaveDashboard()
        {
            SetDashboard(false);
            DashboardButton.Focus(FocusState.Keyboard);
        }
    }

    private void SetDashboard(bool show)
    {
        if (OnDashboard == show) return;
        OnDashboard = show;
        _preferDashboard = false;
        BackButton.Visibility = DashboardActions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        // The button just used is gone; its counterpart keeps the keyboard focus.
        (show ? BackButton : DashboardButton).Focus(FocusState.Programmatic);
        ResizeForDashboard(show);
        UpdateWorkspaceViews();
        ScheduleOverview();
    }

    // The dashboard needs more room than the widget. Each keeps the place the user last gave it.
    private void ResizeForDashboard(bool show)
    {
        var current = Here();
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        if (show)
        {
            // A maximized window already has the room, and there is no widget place to go back to.
            _normalBounds = presenter is { State: not OverlappedPresenterState.Restored } ? null : current;
            if (_normalBounds is null) return;
            int width = Math.Max(current.Width, (int)(1180 * _scale));
            int height = Math.Max(current.Height, (int)(720 * _scale));
            Place(_dashboardBounds ?? current with { Width = width, Height = height });
            _dashboardBounds = Here();
            // Maximizing shows a window: one that is still starting waits until it is on screen.
            if (_dashboardMaximized && Root.IsLoaded) presenter?.Maximize();
        }
        else if (_normalBounds is { } normal)
        {
            _dashboardMaximized = presenter is { State: OverlappedPresenterState.Maximized };
            if (presenter is { State: not OverlappedPresenterState.Restored }) presenter.Restore();
            // A window maximized by dragging it to another display would still restore on the first one.
            _dashboardBounds = _dashboardMaximized
                ? WindowStateStore.Fit(Here(), WorkArea(current), 0) : current;
            Place(normal);
        }
    }

    private void UpdateWorkspaceViews()
    {
        bool showReadings = CanShowWorkspace;
        bool game = _workspace == WidgetWorkspace.Game;
        var guidance = _installed is { } prepared ? WorkspaceState(prepared.View(_workspace)) : WorkspaceViewState.ChooseSources;
        var (title, hint, action) = guidance switch
        {
            WorkspaceViewState.ChooseSources when game =>
                ("See your PC and your games", "Turn on Hardware or Gaming. Cerith reads only what you choose.", "Choose sources"),
            WorkspaceViewState.ChooseSources =>
                ("See what is left of your AI plans", "Turn on the plans you use. Cerith reads only what you choose.", "Choose sources"),
            WorkspaceViewState.CheckSources =>
                ("Your sources need attention", "Cerith cannot read your saved choices. Open Sources to see why.", "Open Sources"),
            WorkspaceViewState.ConfirmSources =>
                ("Almost ready", "Waiting for the local service to confirm your sources.", ""),
            _ when _baseline.State is not (CompositionLoadState.Missing or CompositionLoadState.Valid) =>
                ("Nothing to show here", "The saved layout cannot be edited. Its file was kept.", ""),
            // Every plan has a card. Activity and imports do not.
            _ when !game => ("One more step", "The sources you turned on have no card of their own. Choose their readings in Configure metrics.", "Configure metrics"),
            _ => ("Nothing to show here", _installed?.View(_workspace).Details.IsEmpty == false
                ? "The metrics of this view belong to sources that are off." : "This view has no metrics yet.", "Configure metrics")
        };
        var quotas = QuotaPages();
        bool glance = GlanceShown;
        WorkspacePicker.SetQuotas(quotas);
        WorkspacePicker.Visibility = OnDashboard ? Visibility.Collapsed : Visibility.Visible;
        WorkspacePicker.IsEnabled = !_closing && !_busy;
        WorkspaceTitle.Text = title;
        WorkspaceHint.Text = _compact ? "Expand to choose sources or metrics." : hint;
        WorkspaceAction.Content = action;
        WorkspaceAction.Visibility = action.Length > 0 && !_compact ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceAction.IsEnabled = !_closing && !_busy;
        SourceIntro.Visibility = !OnDashboard && !showReadings && !glance ? Visibility.Visible : Visibility.Collapsed;
        DetailsView.Visibility = DetailsShown ? Visibility.Visible : Visibility.Collapsed;
        OverviewView.Visibility = OverviewShown ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Visibility = CompactButton.Visibility = OnDashboard ? Visibility.Collapsed : Visibility.Visible;
        DetailsButton.IsEnabled = showReadings && !OnDashboard;
        CompactButton.IsEnabled = CanCompact(_workspace) && !_busy;
        // The button of Compact wears the icon of the view it opens.
        var (name, glyph) = game ? ("Show AI", "\uE99A") : ("Show Gaming", "\uE7FC");
        CompactViewButton.Content = glyph;
        AutomationProperties.SetName(CompactViewButton, name);
        ToolTipService.SetToolTip(CompactViewButton, name);
        CompactViewButton.IsEnabled = !_busy;
        CompactViewButton.Visibility = CanCompact(Other) ? Visibility.Visible : Visibility.Collapsed;
        DashboardButton.IsEnabled = CanShowDashboard && !_busy && !_closing;
        PresentMonHint.Visibility = game && _presentMonNeeded && !OnDashboard ? Visibility.Visible : Visibility.Collapsed;
        SyncGlance();
        if (glance) ScheduleOverview();
    }

    private WorkspaceViewState WorkspaceState(WidgetWorkspaceProjection view) => _workspacePolicy is { } policy
        ? view.State(policy.State, policy.Enabled, _workspacePolicyConfirmed)
        : WorkspaceViewState.ChooseSources;

    // The view and the mode of the last session. A view without a source gives way to the other one if that has any.
    private void RestoreView()
    {
        if (_workspacePolicy is not { } policy) return;
        ChangeWorkspace(WidgetWorkspaceProjection.Gained(Array.Empty<string>(), policy.Enabled) ??
            (_saved is { Ai: true } ? WidgetWorkspace.Ai : WidgetWorkspace.Game));
        WorkspacePicker.SelectWorkspace(_workspace);
        if (_saved is { CompactPlace: { } kept }) (_compactBounds, _compactSized) = (kept, _saved.CompactSized);
        (_dashboardBounds, _dashboardMaximized, _preferDashboard) =
            (_saved?.DashboardPlace, _saved is { DashboardMaximized: true }, _saved is { Dashboard: true });
        _preferCompact = _saved is { Compact: true };
        RestoreCompact();
    }

    // Also once the saved layout is loaded: Compact can have nothing else to show. It has no room for a warning.
    private void RestoreCompact()
    {
        if (_preferDashboard)
        {
            if (CanShowDashboard) SetDashboard(true);
            return;
        }
        if (!_preferCompact || _compact || StorageWarning.Visibility == Visibility.Visible) return;
        ToggleCompact();
        CompactPinButton.IsChecked = _compact && _saved is { Pinned: true };
        ApplyPin();
    }

    private void OnToggleCompact(object sender, RoutedEventArgs args) => ToggleCompact();

    private WidgetWorkspace Other => _workspace == WidgetWorkspace.Game ? WidgetWorkspace.Ai : WidgetWorkspace.Game;

    private void OnSwitchView(object sender, RoutedEventArgs args)
    {
        if (_closing || _busy || !_compact) return;
        KeepCompact();
        var view = Other;
        ChangeWorkspace(view);
        WorkspacePicker.SelectWorkspace(view);
        // The window fits the cards of the new view, unless the person chose its size.
        if (!_compactSized && Restored) FitCompact(Here());
        if (CompactViewButton.Visibility != Visibility.Visible) ExpandButton.Focus(FocusState.Programmatic);
    }

    private Button SourcesTarget => OnDashboard ? DashboardSources : SourcesButton;

    private Button CompactReturnTarget => CompactButton.IsEnabled ? CompactButton : SourcesButton;

    private void ToggleCompact() => ToggleCompact(FocusState.Programmatic);

    private void ToggleCompact(FocusState focus)
    {
        if (_closing || NormalShell.Visibility != Visibility.Visible || !_compact && !CompactButton.IsEnabled) return;
        if (!_compact && OnDashboard) SetDashboard(false);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } maximized) maximized.Restore();
        // Compact and the widget each keep the place the user last gave them in this session.
        _preferDashboard = false;
        var current = Here();
        if (_compact) KeepCompact();
        else (_normalBounds, _normalHeight) = (current, current.Height / _scale);
        _compact = !_compact;
        _preferCompact = _compact;
        // Compact is the cards alone, closer to the edges of the window.
        NormalActions.Visibility = Header.Visibility = Footer.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
        CompactActions.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        NormalShell.Padding = _compact ? new(CompactMargin, 0, CompactMargin, CompactMargin) : new(20, 0, 20, 10);
        OverviewScroll.Margin = new(0, 0, _compact ? -CompactMargin : -16, 0);
        OverviewPanel.Margin = new(0, 0, _compact ? CompactMargin : 16, 0);
        OverviewMore.Height = _compact ? 16 : 32;
        if (!_compact)
        {
            CompactPinButton.IsChecked = false;
            if (AppWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsAlwaysOnTop = false;
        }
        UpdateWorkspaceViews();
        OverviewScroll.ChangeView(null, 0, null, true);
        if (_compact) PlaceCompact(current);
        else Place(_normalBounds ?? current);
        ScheduleOverview();
        if (_compact) ExpandButton.Focus(FocusState.Programmatic);
        else CompactReturnTarget.Focus(focus);
    }

    private void PlaceCompact(WindowPlace otherwise)
    {
        if (_compactBounds is { } kept && _compactSized) Place(kept);
        else FitCompact(_compactBounds ?? otherwise);
    }

    // What the user moved or resized is kept. What Compact chose by itself is chosen again the next time.
    // Windows rescales a window that crosses to a display with another scale, which is not resizing it.
    private void KeepCompact()
    {
        if (!Restored) return;
        var now = Here();
        _compactSized = Math.Abs(now.Width / _scale - _compactFit.Width) > 1 || Math.Abs(now.Height / _scale - _compactFit.Height) > 1;
        if (_compactSized || AppWindow.Position != _compactFit.Place) _compactBounds = now;
    }

    // The height of the window, in DIPs, that leaves this much for the cards of Compact.
    // Windows keeps a line above the title out of the frame it reports.
    private double CompactHeight(double cards) => Root.RowDefinitions[0].Height.Value + cards + CompactMargin +
        (AppWindow.Size.Height - AppWindow.ClientSize.Height) / _scale + 1;

    // Wide enough to keep "Received 14 min ago" beside a long name, and as tall as its cards, within reason:
    // no taller than the widget, and whole on its display.
    private void FitCompact(WindowPlace place)
    {
        const double width = CardLayout.MinimumWidth + 16;
        // The scale of the display where it opens decides the size.
        AppWindow.Move(new(place.X, place.Y));
        UpdateMinimumForScale();
        ShowOverview();
        OverviewPanel.Measure(new(width + CompactMargin, double.PositiveInfinity));
        var cards = OverviewPanel.DesiredSize.Height;
        _compactFit.Height = Math.Min(CompactHeight(Math.Min(cards, 360)), _normalHeight);
        Place(place with
        {
            Width = (int)Math.Ceiling((width + 2 * CompactMargin) * _scale) + AppWindow.Size.Width - AppWindow.ClientSize.Width,
            Height = (int)Math.Ceiling(_compactFit.Height * _scale),
            Scale = _scale
        });
        _compactFit = (AppWindow.Position, AppWindow.Size.Width / _scale, AppWindow.Size.Height / _scale, cards);
    }

    // Compact opens before its first readings, and a game can start later: it grows with its cards, never shrinks
    // under the pointer, and leaves alone a size the user chose.
    private void FollowCards()
    {
        if (!_compact || !Restored) return;
        OverviewScroll.UpdateLayout();
        if (OverviewPanel.DesiredSize.Height <= _compactFit.Cards + 1) return;
        KeepCompact();
        if (_compactSized) _compactFit.Cards = OverviewPanel.DesiredSize.Height;
        else FitCompact(Here());
    }

    private void OnTogglePin(object sender, RoutedEventArgs args) => ApplyPin();

    private void ApplyPin()
    {
        if (!_closing && AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = CompactPinButton.IsChecked == true;
    }

    private bool Restored => AppWindow.Presenter is not OverlappedPresenter { State: not OverlappedPresenterState.Restored };

    private double WindowScale => OverlayPopup.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d;

    private WindowPlace Here() => new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, WindowScale);

    private static RectInt32 Rect(WindowPlace place) => new(place.X, place.Y, place.Width, place.Height);

    // The work area of the display that holds this place, or of the nearest one when that display is gone.
    private WindowPlace WorkArea(WindowPlace place)
    {
        var work = (_startupDisplay ?? DisplayArea.GetFromRect(Rect(place), DisplayAreaFallback.Nearest)).WorkArea;
        // The invisible resize border of a window snapped to an edge lies outside, and must not push it away from that edge.
        var border = (int)Math.Ceiling(8 * WindowScale);
        return new(work.X - border, work.Y, work.Width + 2 * border, work.Height + border);
    }

    private void Place(WindowPlace place)
    {
        var work = WorkArea(place);
        // Windows rescales a window that crosses to a display with another scale, so cross first and size it there.
        var there = WindowStateStore.Fit(place, work, 0);
        AppWindow.Move(new(there.X, there.Y));
        UpdateMinimumForScale();
        AppWindow.MoveAndResize(Rect(WindowStateStore.Fit(place, work, _scale)));
    }

    private void StartSubscriptions()
    {
        if (!_closing && _compositionStop is { } stop)
        {
            _loading = false;
            WatchPolicyConfirmation();
            _readTask = Task.WhenAll(_subscriptions.Select(s => s.RunAsync(stop.Token)));
            UpdateWorkspaceViews();
        }
    }

    private void WatchPolicyConfirmation()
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
            if (reader.ConnectionState != MetricConnectionState.Waiting || !checkedReaders.Add(reader) || !IsConfirmed(policy)) return;
            Detach();
            _workspacePolicyConfirmed = true;
            if (SourceNotice.Text is UnconfirmedSources or UnappliedSources) ShowSourceNotice(null);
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
        if (Root.XamlRoot is { } xamlRoot)
            xamlRoot.Changed += OnXamlRootChanged;
        // Again, now that the scale of its display is certain.
        if (_compact) PlaceCompact(Here());
        else if (!OnDashboard) PlaceAtStart();
        else if (_dashboardMaximized) (AppWindow.Presenter as OverlappedPresenter)?.Maximize();
        StartSupervision();
        _operation = InitializeAsync();
    }

    private void PlaceAtStart()
    {
        if (_saved is { } saved)
        {
            Place(new(saved.X, saved.Y, saved.Width, saved.Height, saved.Scale));
            return;
        }
        UpdateMinimumForScale();
        Place(Here() with { Width = (int)Math.Ceiling(420d * _scale), Height = (int)Math.Ceiling(520d * _scale), Scale = _scale });
    }

    private WindowState? WindowToSave()
    {
        if (_compact) KeepCompact();
        // A minimized or maximized widget has no place of its own to save, so the last one stays.
        var widget = _compact || OnDashboard ? _normalBounds : Restored ? Here() : null;
        var (dashboard, maximized) = (_dashboardBounds, _dashboardMaximized);
        if (OnDashboard && AppWindow.Presenter is OverlappedPresenter { State: var shown })
        {
            if (shown != OverlappedPresenterState.Minimized) maximized = shown == OverlappedPresenterState.Maximized;
            if (shown == OverlappedPresenterState.Restored) dashboard = Here();
            // Maximized on another display: that display is where it was left.
            else if (maximized && (dashboard is null || WorkArea(dashboard) != WorkArea(Here())))
                dashboard = WindowStateStore.Fit(Here(), WorkArea(Here()), 0);
        }
        var saved = widget is { } at ? new WindowState(at.X, at.Y, at.Width, at.Height, false, Scale: at.Scale) : _saved;
        return saved is not { } state ? null : state with
        {
            Compact = _preferCompact,
            Ai = _workspace == WidgetWorkspace.Ai,
            // A warning closes Compact, and its pin, only for this session.
            Pinned = _compact ? CompactPinButton.IsChecked == true : _saved is { Pinned: true },
            CompactPlace = _compactBounds,
            CompactSized = _compactSized,
            DashboardPlace = dashboard,
            DashboardMaximized = maximized,
            Dashboard = OnDashboard || _preferDashboard
        };
    }

    private void SaveWindowState()
    {
        // A launch on a forced display must not replace what the user left on theirs.
        if (_startupDisplay is not null || WindowToSave() is not { } state) return;
        try { WindowStateStore.Save(WindowStateStore.DefaultPath, state); }
        // Window state is a convenience: a failed write must never block closing.
        catch (Exception error) { Debug.WriteLine(error); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        SourcesButton.IsEnabled = DashboardSources.IsEnabled = BackButton.IsEnabled = !_closing && !busy;
        ConfigureButton.IsEnabled = SourcesButton.IsEnabled && _baseline.State is (CompositionLoadState.Missing or CompositionLoadState.Valid);
        UpdateWorkspaceViews();
    }

    private async Task InitializeAsync()
    {
        SetBusy(true);
        try
        {
            var load = await _store.LoadAsync(_lifetime.Token);
            if (_closing) return;
            _baseline = load;
            if (load.State == CompositionLoadState.Valid)
            {
                var prepared = Prepare(load.Composition!.OrCurrentDefault());
                await StopSubscriptions();
                if (_closing) return;
                Install(prepared);
            }
            else if (load.State != CompositionLoadState.Missing)
                Warn("Existing layout cannot be loaded. Its file is preserved; saving disabled.");
            StartSubscriptions();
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
                StartSubscriptions();
            }
        }
        finally
        {
            SetBusy(false);
            RestoreCompact();
            // The control that had the focus was off while loading, and Windows rings whatever gets it next.
            if (_compact) ExpandButton.Focus(FocusState.Pointer);
            else if (OnDashboard) BackButton.Focus(FocusState.Pointer);
            else if (!WorkspaceAction.Focus(FocusState.Pointer)) SourcesButton.Focus(FocusState.Pointer);
        }
    }

    private void Warn(string warning)
    {
        // Compact has no room for it. The next start can use Compact again.
        if (_compact)
        {
            ToggleCompact();
            _preferCompact = true;
        }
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
        if (OnDashboard && !CanShowDashboard) SetDashboard(false);
        UpdateWorkspaceViews();
        ScheduleOverview();
    }

    private void ShowSourceNotice(string? message)
    {
        SourceNotice.Text = message ?? "";
        SourceNotice.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnWorkspaceAction(object sender, RoutedEventArgs args)
    {
        if (_installed is { } prepared && WorkspaceState(prepared.View(_workspace)) == WorkspaceViewState.ConfigureMetrics) OnConfigure(sender, args);
        else OpenSources(_workspace == WidgetWorkspace.Ai);
    }

    private void OnSources(object sender, RoutedEventArgs args) => OpenSources(atAi: false);

    private void OpenSources(bool atAi)
    {
        if (_closing || _busy) return;
        _editingSources = ReadSources();
        ShowNormalShell(false);
        Selector.Visibility = Visibility.Visible;
        Selector.Open(_editingSources, IsConfirmed(_editingSources), atAi);
    }

    private void FinishSources(string[]? ids)
    {
        if (_closing || _editingSources is not { } baseline) return;
        _editingSources = null;
        Selector.Visibility = Visibility.Collapsed;
        ShowNormalShell(true);
        SourcesTarget.Focus(FocusState.Programmatic);
        if (ids is null)
        {
            ShowSelection(ReadSources());
            WatchPolicyConfirmation();
            return;
        }
        _operation = SaveSourcesAsync(baseline, ids);
    }

    private async Task SaveSourcesAsync(SourcePermissions baseline, string[] ids)
    {
        if (!OnDashboard && WidgetWorkspaceProjection.Gained(baseline.Enabled, ids) is { } view)
        {
            ChangeWorkspace(view);
            WorkspacePicker.SelectWorkspace(view);
        }
        SetBusy(true);
        bool saved = false;
        try
        {
            var policy = await Task.Run(() => baseline.Save(ids));
            saved = true;
            // Do not rely on quitting the widget: sign-in startup may keep its service running.
            // Never signal a different session or incompatible pair.
            if (!IsConfirmed(policy))
            {
                SingleInstance.Signal(SingleInstance.ServiceName);
                // It starts again without the readings of the clients, so their cards must ask again too.
                _glanceCards.Clear();
            }
            if (_closing) return;
            ShowSelection(policy);
            ShowSourceNotice("Saved. Applying your choices…");
            for (var attempt = 0; attempt < 40 && !IsConfirmed(policy); attempt++)
                await Task.Delay(250, _lifetime.Token);
            if (!_closing)
            {
                _workspacePolicyConfirmed = IsConfirmed(policy);
                UpdateWorkspaceViews();
                ShowSourceNotice(_workspacePolicyConfirmed ? null : UnappliedSources);
                // A permissions change can have stopped the readers. A save starts them again.
                if (_readTask.IsCompleted) StartSubscriptions();
                else WatchPolicyConfirmation();
            }
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception)
        {
            if (!_closing) ShowSourceNotice(saved
                ? "Saved, but not applied yet: Cerith may still read your earlier choices. Restart Cerith."
                : "Your choices could not be saved. Open Sources to see which ones apply.");
        }
        finally
        {
            SetBusy(false);
            if (!_closing && AppWindow.IsVisible) SourcesTarget.Focus(FocusState.Programmatic);
        }
    }

    private ImmutableArray<QuotaPreset> QuotaPages() => Shows(WidgetWorkspace.Ai) ? EnabledQuotas() : [];

    private ImmutableArray<QuotaPreset> EnabledQuotas() =>
        _workspacePolicy is { } policy && (_loading || !_readTask.IsCompleted)
            ? WidgetWorkspaceProjection.QuotaPages(WidgetWorkspace.Ai, policy.State, policy.Enabled, _workspacePolicyConfirmed)
            : [];

    private void OpenQuota(QuotaPreset page)
    {
        if (_closing || _busy || _compact || OnDashboard || !ScreenVisible || _workspacePolicy is not { } saved) return;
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
                SourcesTarget.Focus(FocusState.Programmatic);
        }
    }

    private async Task PreviewQuotasAsync(SourcePermissions saved, ImmutableArray<QuotaPreset> pages, int selected)
    {
        // A failed check ends this inspection even if the same grants reappear while a page drains.
        bool valid = true;
        bool Confirmed() => valid = valid && ReadSources() is { State: SourcePolicyState.Valid } current &&
            current.Enabled.SetEquals(saved.Enabled) && IsConfirmed(saved);
        bool Visible() => AppWindow.IsVisible &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        ShowNormalShell(false);
        AppWindow.Changed += OnWindowChanged;
        try
        {
            if (!Visible() || !Confirmed()) return;
            QuotaPreview.Visibility = Visibility.Visible;
            // Borrow the readers of the layout, so its trends and session alerts keep running.
            await QuotaPreview.ShowAsync(pages, MetricIpcProtocol.LocalPipeName, Confirmed, _lifetime.Token, _subscriptions, selected);
        }
        catch (Exception) when (!_closing) { Warn("The quota preview could not be displayed. Your layout is unchanged."); }
        finally
        {
            AppWindow.Changed -= OnWindowChanged;
            QuotaPreview.Visibility = Visibility.Collapsed;
            if (!_closing && !Confirmed())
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
            var dialog = new CompositionDialog(_active, stop => NamedPipeMetricClient.ListAsync(MetricIpcProtocol.LocalPipeName, stop)) { XamlRoot = Root.XamlRoot };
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
        ScheduleOverview();
    }

    private void UpdateMinimumForScale()
    {
        // The scale of the window itself: XAML can learn about a move to another display a moment later.
        _scale = WindowScale;
        // A minimum larger than the display would keep part of the window out of reach.
        var work = (_startupDisplay ?? DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest)).WorkArea;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)Math.Ceiling((_compact ? 336d : 360d) * _scale), work.Width);
            // The tallest single card, a measured game, stays whole. Fewer cards can need less.
            presenter.PreferredMinimumHeight = Math.Min((int)Math.Ceiling((_compact ? Math.Min(CompactHeight(125), _compactFit.Height) : 340d) * _scale), work.Height);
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
