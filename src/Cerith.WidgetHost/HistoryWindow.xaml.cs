#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.Core.History;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace Cerith.WidgetHost;

public sealed partial class HistoryWindow : Window
{
    private static readonly double[] Hours = [0.25, 1, 6, 24, 168, 720];
    private HistoryChart? _chart;
    private DateTimeOffset _from;
    private TimeSpan _duration;
    private bool _reading;
    private bool _pending;
    private bool _updating;
    private bool _showActivity;
    private HistorySessionHeader[] _games = [];
    private HistorySessionHeader? _selectedGame;
    private bool _closed;
    private string? _unit;
    private ChartCsvConfirmation? _review;
    private CancellationTokenSource? _saving;
    private HistoryTimePin? _pinnedTime;
    private HistorySessionHeader? _chartSession;
    private int? _longestIntervalIndex;
    private readonly string _historyPath;
    private readonly TimeProvider _clock;

    internal HistoryWindow(AppWindow owner, string? historyPath = null, TimeProvider? clock = null)
    {
        _historyPath = historyPath ?? HistoryStore.DefaultPath;
        _clock = clock ?? TimeProvider.System;
        InitializeComponent();
        Title = "Cerith — History";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleDrag);
        MainWindow.ApplyCaptionTheme(this);
        var work = DisplayArea.GetFromWindowId(owner.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new PointInt32(work.X, work.Y));
        Root.Loaded += (_, _) =>
        {
            var scale = Root.XamlRoot.RasterizationScale;
            var width = Math.Min((int)(920 * scale), work.Width);
            var height = Math.Min((int)(740 * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2, width, height));
            SetMinimum();
            Root.XamlRoot.Changed += OnRootChanged;
            Reload();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            ResetCsv();
            if (Root.XamlRoot is { } root) root.Changed -= OnRootChanged;
        };
        Metric.SelectionChanged += OnSelection;
        ActivityModel.SelectionChanged += OnSelection;
        ActivityProvider.SelectionChanged += OnSelection;
        Span.SelectionChanged += OnSelection;
        Session.SelectionChanged += OnSelection;
        PointIndex.ValueChanged += (_, _) => ShowPoint();
        CsvPath.TextChanging += (_, _) =>
        {
            if (_review is not { } edited) return;
            edited.Cancel();
            _saving?.Cancel();
            // TextChanging is synchronous; wait until layout permits visual changes.
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_closed && _saving is null && ReferenceEquals(_review, edited)) ClearReview();
            });
        };
        CsvPath.CopyingToClipboard += (_, args) => args.Handled = true;
        CsvPath.CuttingToClipboard += (_, args) => args.Handled = true;
        CsvPath.Paste += (_, args) => args.Handled = true;
        CsvPath.ContextMenuOpening += (_, args) => args.Handled = true;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SetMinimum();

    private void SetMinimum()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var scale = Root.XamlRoot.RasterizationScale;
        presenter.PreferredMinimumWidth = (int)Math.Ceiling(480 * scale);
        presenter.PreferredMinimumHeight = (int)Math.Ceiling(430 * scale);
    }

    private void OnRefresh(object sender, RoutedEventArgs args) => Reload();

    private void OnActivity(object sender, RoutedEventArgs args)
    {
        _pinnedTime = null;
        _showActivity = !_showActivity;
        var action = _showActivity ? "Charts" : "AI activity";
        Activity.Content = action;
        AutomationProperties.SetName(Activity, action);
        ActivityProvider.Visibility = ActivityModel.Visibility = ActivityTitle.Visibility = _showActivity ? Visibility.Visible : Visibility.Collapsed;
        Metric.Visibility = Session.Visibility = _showActivity ? Visibility.Collapsed : Visibility.Visible;
        Reload();
        // A CSV preview may have scrolled to the bottom. Keep the same button and show the new view from its filters.
        HistoryScroll.ChangeView(null, 0, null, true);
    }

    private void OnSelection(object sender, SelectionChangedEventArgs args)
    {
        if (_updating) return;
        Preview.IsChecked = false;
        if (Equals(sender, Span)) _pinnedTime = null;
        if (Equals(sender, Session))
        {
            if (Session.SelectedIndex < 0) return;
            _pinnedTime = null;
            _selectedGame = Session.SelectedIndex == 0 ? null : _games[Session.SelectedIndex - 1];
        }
        Reload();
    }

    private sealed record ReportData(string[] Names, string? Selected, HistorySeries? Series, HistorySessionHeader[] Games,
        HistorySessionSeries? Detail, bool RollingP1, string? Unit, string? Import = null, int? LongestIntervalIndex = null);

    private static string GameLabel(HistorySessionHeader game) =>
        $"#{game.Id}  {game.Label}    ·    {game.Start.ToLocalTime():d MMM HH:mm:ss zzz}" +
        (game.IsOpen ? "    ·    Open record" : "");

    private static string Label(HistoryMetric metric)
    {
        var name = $"#{metric.SeriesId}  {metric.MetricId.Value}";
        if (metric.IsLegacy) return name + "  (legacy: identity unknown)";
        var unit = metric.Unit is null ? "  (unit unknown)" : $"  ({metric.Unit})";
        var window = metric.WindowDuration is { } duration ? $"  [{duration:c}]" : "";
        return $"{name}{unit}{window}  {metric.Source ?? "source unknown"}";
    }

    private static ReportData Read(string path, string? selected, HistorySessionHeader? game, DateTimeOffset from, DateTimeOffset to)
    {
        using var store = HistoryStore.OpenReader(path);
        var catalog = store.ReadCatalog(numericOnly: true);
        var names = catalog.Select(Label).ToArray();
        var games = store.ReadRecentSessions(from, to, 5).ToArray();
        var index = Array.IndexOf(names, selected);
        if (selected is null) index = ImportedHistory.DefaultSeriesIndex(catalog);
        if (index < 0 || index >= catalog.Count) return new(names, null, null, games, null, false, null);

        var metric = catalog[index];
        var detail = game is null ? null : store.ReadSessionSeries(game, metric, from, to);
        if (detail is not null)
        {
            var match = Array.FindIndex(games, item => item.Id == detail.Session.Id);
            if (match >= 0) games[match] = detail.Session;
            else games = [.. games.Take(4), detail.Session];
        }
        if (ManualQuota.Matches(metric.MetricId, metric.Source))
            return new(names, names[index], null, games, detail, false, metric.Unit,
                ImportedHistory.Describe(store, metric, detail?.From ?? from, detail?.ToExclusive ?? to));
        var series = game is null ? store.ReadSeries(metric.MetricId, from, to, metric.SeriesId) : detail?.Series;
        return new(names, names[index], series, games, detail, metric.MetricId.Value == "game.fps.display.p01",
            metric.IsLegacy ? null : metric.Unit, LongestIntervalIndex: HistoryChart.LongestIntervalIndex(metric, detail));
    }

    private async void Reload()
    {
        if (_closed || Span.SelectedIndex < 0) return;
        ActivityRows.Visibility = Visibility.Collapsed;
        ActivityRows.Children.Clear();
        if (_reading)
        {
            _pending = true;
            return;
        }
        _reading = true;
        _chart = null;
        _chartSession = null;
        _longestIntervalIndex = null;
        IntervalNavigation.Visibility = Visibility.Collapsed;
        PinnedMarker.Visibility = PinTime.Visibility = TimeComparison.Visibility = Visibility.Collapsed;
        Preview.IsChecked = false;
        Trace.Data = Envelope.Data = null;
        Report.Visibility = Marker.Visibility = Visibility.Collapsed;
        Interval.Text = "";
        Message.Text = "Reading history…";
        Message.Visibility = Visibility.Visible;
        var selected = Metric.SelectedItem as string;
        var game = _selectedGame;
        var to = _clock.GetUtcNow();
        _duration = TimeSpan.FromHours(Hours[Span.SelectedIndex]);
        _from = to - _duration;
        try
        {
            if (_showActivity)
            {
                var model = ActivityModel.SelectedItem as string;
                var provider = ActivityProvider.SelectedItem as string;
                var activity = await Task.Run(() => ActivityHistory.Read(_historyPath, _from, to, model, provider));
                if (!_closed && !_pending) ShowActivity(activity, to);
                return;
            }
            var data = await Task.Run(() => Read(_historyPath, selected, game, _from, to));
            if (_closed || _pending) return;
            _updating = true;
            try
            {
                if (Metric.ItemsSource is not string[] names || !names.SequenceEqual(data.Names))
                    Metric.ItemsSource = data.Names;
                Metric.SelectedItem = data.Selected;
                ToolTipService.SetToolTip(Metric, data.Selected);
                _games = data.Games;
                string[] choices = ["Entire time range", .. _games.Select(GameLabel)];
                if (Session.ItemsSource is not string[] previous || !previous.SequenceEqual(choices))
                    Session.ItemsSource = choices;
                Session.SelectedIndex = game is null ? 0 : data.Detail is null ? -1 :
                    1 + Array.FindIndex(_games, item => item.Id == data.Detail.Session.Id);
                ToolTipService.SetToolTip(Session, Session.SelectedItem);
            }
            finally { _updating = false; }

            if (data.Detail is null) _pinnedTime = null;
            if (game is not null && data.Selected is not null && data.Detail is null)
            {
                Message.Text = "Session unavailable, outside this range or in conflict with other records. Choose a session or the entire range.";
                return;
            }
            if (data.Detail is { } detail)
            {
                _selectedGame = detail.Session;
                _chartSession = detail.Session;
                _from = detail.From;
                to = detail.ToExclusive;
                _duration = to - _from;
                Interval.Text = $"Session window: {_from.ToLocalTime():d MMM HH:mm:ss.fff zzz} to {to.ToLocalTime():d MMM HH:mm:ss.fff zzz} (exclusive). " +
                    "Time filter only: missing markers cannot confirm which game was running." +
                    (detail.Session.IsOpen ? " Open record, not proof the game is still running." : "");
            }
            else Interval.Text = _games.Length == 0 ? "No gaming sessions recorded in this range." :
                "Choose from up to five recent gaming sessions to narrow the chart.";
            if (data.Import is not null)
            {
                _pinnedTime = null;
                Message.Text = data.Import;
                return;
            }
            if (data.Selected is null || data.Series is not { Points.Count: > 0 } series)
            {
                Message.Text = data.Selected is null ? "Choose a recorded metric to see its readings, or refresh."
                    : "No retained fresh readings in this window. Try another metric or time range.";
                ShowPinnedTime();
                return;
            }
            Explanation.Visibility = data.RollingP1 ? Visibility.Visible : Visibility.Collapsed;
            Heading.Text = data.Selected;
            _unit = data.Unit;
            PointIndex.Maximum = series.Points.Count;
            PointIndex.Value = PointIndex.Maximum;
            PointIndex.IsEnabled = series.Points.Count > 1;
            var chart = _chart = new HistoryChart(series);
            _longestIntervalIndex = data.LongestIntervalIndex;
            if (_longestIntervalIndex is not null)
            {
                var raw = series.Resolution == HistoryResolution.Raw;
                LongestInterval.Content = raw ? "Go to longest interval" : "Go to peak bucket";
                IntervalHint.Text = raw
                    ? "Times mark the end of each 1-second window, not the exact frame."
                    : "Find the largest interval, not the highest mean. Bucket times mark the start.";
                AutomationProperties.SetHelpText(LongestInterval, IntervalHint.Text);
                IntervalNavigation.Visibility = Visibility.Visible;
            }
            Average.Text = HistoryChart.Format(chart.Mean);
            Minimum.Text = HistoryChart.Format(chart.Minimum);
            Maximum.Text = HistoryChart.Format(chart.Maximum);
            High.Text = chart.Minimum == chart.Maximum ? "" : Maximum.Text;
            Low.Text = chart.Minimum == chart.Maximum ? "" : Minimum.Text;
            Middle.Text = HistoryChart.Format(chart.Minimum / 2 + chart.Maximum / 2);
            var pattern = _duration.TotalHours >= 24 ? "d MMM HH:mm" : _duration.TotalMinutes < 5 ? "HH:mm:ss" : "HH:mm";
            StartTime.Text = _from.ToLocalTime().ToString(pattern);
            MidTime.Text = (_from + _duration / 2).ToLocalTime().ToString(pattern);
            EndTime.Text = to.ToLocalTime().ToString(pattern);
            var resolution = series.Resolution switch
            {
                HistoryResolution.Raw => "Raw readings",
                HistoryResolution.Minute => "Minute means with range",
                _ => "Hourly means with range"
            };
            var gaps = chart.Segments.Count - 1;
            Caption.Text = $"{chart.Count:N0} {(chart.Count == 1 ? "sample" : "samples")}  ·  {resolution}  ·  Local time" +
                (gaps == 0 ? "" : gaps == 1 ? "  ·  1 gap" : $"  ·  {gaps:N0} gaps");
            Message.Visibility = Visibility.Collapsed;
            Report.Visibility = Visibility.Visible;
            Draw();
            ShowPinnedTime();
        }
        catch (Exception error) when (error is IOException or NotSupportedException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or OverflowException or FormatException)
        {
            if (!_closed)
            {
                Message.Text = error is FileNotFoundException
                    ? "No history file yet. To record, choose sources and enable local history in Sources."
                    : "History could not be read. Check the service and refresh.";
            }
        }
        finally
        {
            _reading = false;
            if (_pending && !_closed)
            {
                _pending = false;
                Reload();
            }
        }
    }

    private void ShowActivity(ActivityHistory activity, DateTimeOffset to)
    {
        _updating = true;
        try
        {
            if (ActivityModel.ItemsSource is not string[] models || !models.SequenceEqual(activity.Models))
                ActivityModel.ItemsSource = activity.Models;
            ActivityModel.SelectedItem = activity.Selected;
            if (ActivityProvider.ItemsSource is not string[] providers || !providers.SequenceEqual(activity.Providers))
                ActivityProvider.ItemsSource = activity.Providers;
            ActivityProvider.SelectedItem = activity.SelectedProvider;
        }
        finally { _updating = false; }

        Interval.Text = $"Completed from {_from.ToLocalTime():d MMM HH:mm:ss.fff zzz} to {to.ToLocalTime():d MMM HH:mm:ss.fff zzz} (exclusive). " +
            "Partial activity: polls can miss messages and matching timestamps can merge. Token categories may overlap. Not a quota.";
        Message.Text = activity.Summary;
        foreach (var row in activity.Rows)
        {
            var panel = new StackPanel { Spacing = 2 };
            panel.Children.Add(new TextBlock
            {
                Text = row.Heading, Style = (Style)Application.Current.Resources["CerithLabelTextStyle"], FontSize = 15
            });
            panel.Children.Add(new TextBlock
            {
                Text = row.Tokens, Style = (Style)Application.Current.Resources["CerithCaptionTextStyle"], FontSize = 13
            });
            ActivityRows.Children.Add(panel);
        }
        ActivityRows.Visibility = Visibility.Visible;
    }

    private double X(HistorySeriesPoint point) => X(point.At);

    private double X(DateTimeOffset time) => 2 + (Plot.ActualWidth - 4) * ((time - _from) / _duration);

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (Chart is not null) Chart.Height = Math.Clamp(args.NewSize.Height - 505, 110, 340);
    }

    private void OnPlotSizeChanged(object sender, SizeChangedEventArgs args)
    {
        Draw();
        PositionPinnedMarker();
    }

    private void OnLongestInterval(object sender, RoutedEventArgs args)
    {
        if (_reading || _showActivity || _chartSession is null || _longestIntervalIndex is not int index) return;
        PointIndex.Value = index + 1;
        PointReadout.StartBringIntoView();
    }

    private void OnPinTime(object sender, RoutedEventArgs args)
    {
        if (_reading || _showActivity || _chartSession is not { } session) return;
        if (_chart is not { Series.Resolution: HistoryResolution.Raw } chart) return;
        var index = (int)PointIndex.Value - 1;
        if ((uint)index >= (uint)chart.Series.Points.Count) return;
        _pinnedTime = new(session, chart.Series.Points[index].At);
        ShowPinnedTime();
    }

    private void OnClearPin(object sender, RoutedEventArgs args)
    {
        if (ClearPin.FocusState is FocusState.Keyboard or FocusState.Pointer)
        {
            var next = PinTime.Visibility == Visibility.Visible ? (Control)PinTime : Metric;
            _ = next.Focus(ClearPin.FocusState);
        }
        _pinnedTime = null;
        ShowPinnedTime();
    }

    private void ShowPinnedTime()
    {
        if (_chartSession is not { } session || (_pinnedTime is { } stored && !stored.IsFor(session)))
            _pinnedTime = null;
        PinTime.Visibility = _chartSession is not null && _chart is { Series.Resolution: HistoryResolution.Raw }
            ? Visibility.Visible : Visibility.Collapsed;
        if (_pinnedTime is not { At: var at })
        {
            PinnedMarker.Visibility = TimeComparison.Visibility = Visibility.Collapsed;
            return;
        }

        var local = at.ToLocalTime();
        var label = $"Pinned {local:yyyy-MM-dd HH:mm:ss.fff} UTC{local:zzz}";
        TimeComparison.Visibility = Visibility.Visible;
        if (at < _from || at >= _from + _duration)
        {
            PinnedMarker.Visibility = Visibility.Collapsed;
            PinnedReadout.Text = label + " · Outside this metric’s session range.";
            return;
        }
        PositionPinnedMarker();
        PinnedReadout.Text = label + " · " + (_chart?.DescribePinnedTime(at, _unit) ?? "No raw reading for this metric.");
    }

    private void PositionPinnedMarker()
    {
        if (_chart is not { Series.Resolution: HistoryResolution.Raw } || _pinnedTime is not { At: var at } ||
            _chartSession is null || at < _from || at >= _from + _duration || Plot.ActualWidth < 5)
        {
            PinnedMarker.Visibility = Visibility.Collapsed;
            return;
        }
        PinnedMarker.Margin = new Thickness(X(at), 0, 0, 0);
        PinnedMarker.Visibility = Visibility.Visible;
    }

    private void Draw()
    {
        if (_chart is not { } chart || Plot.ActualWidth < 5 || Plot.ActualHeight < 5) return;
        var height = Plot.ActualHeight;
        double Y(double value) => chart.Maximum == chart.Minimum ? height / 2 :
            2 + (height - 4) * ((chart.Maximum - value) / (chart.Maximum - chart.Minimum));
        var trace = new PathGeometry();
        var envelope = new PathGeometry();
        var points = chart.Series.Points;
        foreach (var range in chart.Segments)
        {
            var first = range.Start.Value;
            var last = range.End.Value - 1;
            var start = points[first];
            var line = new PathFigure { StartPoint = new Point(X(start), Y(start.Average)), IsFilled = false };
            var band = new PathFigure { StartPoint = new Point(X(start), Y(start.Max)), IsClosed = true };
            var strokes = new PolyLineSegment();
            var edges = new PolyLineSegment();
            if (first == last)
            {
                line.StartPoint = new Point(X(start) - 1.5, Y(start.Average));
                strokes.Points.Add(new Point(X(start) + 1.5, Y(start.Average)));
                edges.Points.Add(new Point(X(start) + 1, Y(start.Max)));
                edges.Points.Add(new Point(X(start) + 1, Y(start.Min)));
            }
            for (var i = first + 1; i <= last; i++)
            {
                var point = points[i];
                strokes.Points.Add(new Point(X(point), Y(point.Average)));
                if (chart.Series.Resolution != HistoryResolution.Raw)
                    edges.Points.Add(new Point(X(point), Y(point.Max)));
            }
            line.Segments.Add(strokes);
            trace.Figures.Add(line);
            if (chart.Series.Resolution == HistoryResolution.Raw) continue;
            for (var i = last; i >= first; i--) edges.Points.Add(new Point(X(points[i]), Y(points[i].Min)));
            band.Segments.Add(edges);
            envelope.Figures.Add(band);
        }
        Trace.Data = trace;
        Envelope.Data = envelope;
        ShowPoint();
    }

    private void OnPreview(object sender, RoutedEventArgs args)
    {
        ResetCsv();
        SavePanel.Visibility = Visibility.Collapsed;
        if (Preview.IsChecked != true || _chart is not { } chart)
        {
            PreviewPanel.Visibility = Visibility.Collapsed;
            PreviewSummary.Text = PreviewData.Text = "";
            return;
        }
        var end = _from + _duration;
        if (chart.PreviewCsv(_from, end) is { } preview)
        {
            PreviewSummary.Text = $"First {preview.Shown} of {chart.Series.Points.Count:N0} chart points ({_unit ?? "unit unknown"}). " +
                FormattableString.Invariant($"UTC: {_from.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff} to {end.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff} (exclusive). ") +
                "Chart values can be approximate. No labels or units in the CSV. Preview creates no file.";
            PreviewData.Text = preview.Csv;
            SavePanel.Visibility = Visibility.Visible;
        }
        else
        {
            PreviewSummary.Text = "Cannot preview this chart. Try a shorter range (up to 10,000 points) or refresh.";
            PreviewData.Text = "";
        }
        PreviewPanel.Visibility = Visibility.Visible;
        HistoryScroll.UpdateLayout();
        PreviewScroll.ChangeView(0, null, null, true);
        HistoryScroll.ChangeView(null, HistoryScroll.ScrollableHeight, null, true);
    }

    private void ClearReview()
    {
        _review?.Cancel();
        _review = null;
        CsvStatus.Text = "";
        ReviewCsv.IsEnabled = _saving is null;
        SaveCsv.IsEnabled = false;
    }

    private void ResetCsv()
    {
        _saving?.Cancel();
        _saving = null;
        ClearReview();
        CsvPath.IsEnabled = true;
        CsvPath.Text = "";
        CsvPath.ClearUndoRedoHistory();
    }

    private void OnCancelCsv(object sender, RoutedEventArgs args)
    {
        var writing = _saving is not null;
        ResetCsv();
        CsvStatus.Text = writing ? "Cancellation requested. A file already saved will not be removed." : "Path cleared.";
    }

    private void OnReviewCsv(object sender, RoutedEventArgs args)
    {
        if (_closed || _reading || _saving is not null || Preview.IsChecked != true || _chart is not { } chart) return;
        ClearReview();
        var path = CsvPath.Text;
        _review = ChartCsvConfirmation.Review(chart, _from, _from + _duration, path, PreviewData.Text);
        if (_review is null)
        {
            CsvStatus.Text = "Enter a full local .csv path. Use letters, numbers, spaces, dots, parentheses, hyphens or underscores in names.";
            return;
        }
        CsvStatus.Text = $"Save all {chart.Series.Points.Count:N0} chart points to this new file?\n{path}";
        ReviewCsv.IsEnabled = false;
        SaveCsv.IsEnabled = true;
    }

    private async void OnSaveCsv(object sender, RoutedEventArgs args)
    {
        if (_closed || _reading || _saving is not null || Preview.IsChecked != true ||
            _chart is not { } chart || _review is not { } reviewed) return;
        var path = CsvPath.Text;
        var from = _from;
        var to = from + _duration;
        using var stop = new CancellationTokenSource();
        _saving = stop;
        SaveCsv.IsEnabled = CsvPath.IsEnabled = false;
        CsvStatus.Text = "Saving…";
        ChartCsvResult result;
        try
        {
            result = await Task.Run(() => reviewed.Save(chart, from, to, path, stop.Token), stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { result = ChartCsvResult.Cancelled; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or DllNotFoundException or EntryPointNotFoundException)
        {
            result = ChartCsvResult.Failed;
        }
        if (_closed || !ReferenceEquals(_saving, stop)) return;
        _saving = null;
        ResetCsv();
        CsvStatus.Text = result switch
        {
            ChartCsvResult.Saved => "Chart CSV saved.",
            ChartCsvResult.Exists => "That file already exists. Choose a new name. Nothing was replaced.",
            ChartCsvResult.NotFixedNtfs => "Choose a local fixed NTFS drive. Network and removable drives are not supported.",
            ChartCsvResult.Unavailable => "Choose an existing, accessible folder without links or redirects.",
            ChartCsvResult.Cancelled => "Selection changed. Review the chart and path again.",
            _ => "Could not save the chart. Check folder permissions and free space."
        };
    }

    private void OnInspect(object sender, PointerRoutedEventArgs args)
    {
        if (_chart is not { } chart || Plot.ActualWidth < 5) return;
        var x = args.GetCurrentPoint(Plot).Position.X;
        var fraction = Math.Clamp((x - 2) / (Plot.ActualWidth - 4), 0, 1);
        var index = chart.Nearest(_from + _duration * fraction);
        if (Math.Abs(X(chart.Series.Points[index]) - x) <= 10) PointIndex.Value = index + 1;
    }

    private void ShowPoint()
    {
        if (_chart is not { } chart || Plot.ActualWidth < 5) return;
        var index = (int)PointIndex.Value - 1;
        Marker.Margin = new Thickness(X(chart.Series.Points[index]), 0, 0, 0);
        Marker.Visibility = Visibility.Visible;
        var text = chart.DescribePoint(index, _unit, TimeZoneInfo.Local);
        if (PointReadout.Text == text) return;
        PointReadout.Text = text;
        AutomationProperties.SetItemStatus(PointIndex, text);
        if ((PointIndex.FocusState == FocusState.Keyboard || LongestInterval.FocusState == FocusState.Keyboard)
            && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(PointReadout)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
