#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class CompositionDialog : ContentDialog
{
    private readonly List<CompositionRow> _rows;
    private readonly CompositionTemplates _templates;
    private readonly CancellationTokenSource _closed = new();
    private IReadOnlyList<MetricDescriptor> _reported = [];
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private (string Id, string Name)[] _choices = [];
    private string _listNote = "From your enabled sources.";
    private const string UnknownId = "Check the ID or confirm it in Advanced.";
    private int _selected = -1;
    private bool _updating;
    internal MetricComposition? Result { get; private set; }

    /// <param name="list">Asks the running service which metrics it offers.</param>
    internal CompositionDialog(MetricComposition current, Func<CancellationToken, Task<IReadOnlyList<MetricDescriptor>>> list)
    {
        InitializeComponent();
        _rows = current.Rows.ToList();
        _templates = new(_rows);
        PrimaryButtonClick += OnSave;
        AllowUnknown.Checked += (_, _) => ClearIdWarning();
        Opened += async (_, _) => await OfferAsync(list);
        // A service that was still starting may know more metrics by now.
        MetricField.DropDownOpened += async (_, _) => await OfferAsync(list);
        Closed += (_, _) => _closed.Cancel();
        // They take their place a moment after the expander opens, below what is in sight.
        AdvancedFields.SizeChanged += (_, _) => AdvancedFields.StartBringIntoView();
        Refresh(0);
    }

    internal async Task OfferAsync(Func<CancellationToken, Task<IReadOnlyList<MetricDescriptor>>> list)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            _reported = await list(stop.Token);
            _listNote = _reported.Count > 0 ? "From your enabled sources."
                : "Your sources offer no metrics yet, so only those of this layout are listed.";
        }
        // A service that stops halfway leaves a truncated frame.
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (_reported.Count == 0) _listNote = "Cerith's service did not answer, so only the metrics of this layout are listed.";
        }
        if (_closed.IsCancellationRequested) return;
        // Someone may already be editing, so keep the fields as they are.
        _updating = true;
        ShowNames();
        RowsList.SelectedIndex = _selected;
        _updating = false;
    }

    private void ShowNames()
    {
        // A metric that leaves the draft stays on offer, so the choice can be undone even with its source off.
        _used.UnionWith(_rows.Select(row => row.Id));
        var choices = MetricLabels.ForPicker(_reported, _used);
        if (!choices.SequenceEqual(_choices))
        {
            _choices = choices;
            MetricField.ItemsSource = choices.Select(choice => choice.Name).ToArray();
        }
        var names = choices.ToDictionary(choice => choice.Id, choice => choice.Name, StringComparer.Ordinal);
        RowsList.ItemsSource = _rows.Select((row, i) => $"{i + 1}. {names[row.Id]}" +
            (row.Kind == CompositionKind.Text ? "" : $" · {row.Kind}")).ToArray();
        ShowChosen();
    }

    private void ShowChosen()
    {
        AllowUnknown.Visibility = MetricLabels.NeedsConfirmation(IdField.Text, _reported, _used)
            ? Visibility.Visible : Visibility.Collapsed;
        if (AllowUnknown.Visibility == Visibility.Collapsed) ClearIdWarning();
        MetricField.SelectedIndex = Array.FindIndex(_choices, choice => choice.Id == IdField.Text);
        var metric = _reported.FirstOrDefault(metric => metric.Id.Value == IdField.Text);
        MetricNote.Text = metric is not null && QuotaPreset.HasCard(metric.Id.Value)
            ? "AI already shows this quota on its card. A row only adds it to Composition details." : _listNote;
        var unit = metric?.Unit is { Length: > 0 } reported ? $" ({reported})" : "";
        (MinimumField.Header, MaximumField.Header) = ("Minimum" + unit, "Maximum" + unit);
    }

    // Outside the scrolling fields, so it is in sight whichever button found the problem.
    private void Explain(string problem = "")
    {
        ValidationMessage.Text = problem;
        ValidationMessage.Visibility = problem.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ClearIdWarning()
    {
        if (ValidationMessage.Text == UnknownId) Explain();
    }

    private void Refresh(int index)
    {
        _updating = true;
        IdField.Text = _rows[index].Id;
        ShowNames();
        RowsList.SelectedIndex = index;
        if (RowsList.IsLoaded && index > 0) RowsList.ScrollIntoView(RowsList.SelectedItem);
        _selected = index;
        var row = _rows[index];
        KindField.SelectedIndex = (int)row.Kind;
        FormatField.SelectedIndex = Array.IndexOf(new[] { "0", "0.0", "0.00", "0.000" }, row.Format);
        MinimumField.Text = row.Minimum?.ToString("R", CultureInfo.InvariantCulture) ?? "0";
        MaximumField.Text = row.Maximum?.ToString("R", CultureInfo.InvariantCulture) ?? "100";
        RangeFields.Visibility = row.Kind == CompositionKind.Text ? Visibility.Collapsed : Visibility.Visible;
        Explain();
        _updating = false;
    }

    private bool Capture()
    {
        if (_selected < 0) return true;
        try
        {
            var kind = (CompositionKind)KindField.SelectedIndex;
            var format = (FormatField.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
            double? min = kind == CompositionKind.Text ? null : double.Parse(MinimumField.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
            double? max = kind == CompositionKind.Text ? null : double.Parse(MaximumField.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
            var row = new CompositionRow(kind, IdField.Text, format, min, max);
            row.Validate();
            if (MetricLabels.NeedsConfirmation(row.Id, _reported, _used) && AllowUnknown.IsChecked != true)
            {
                Explain(UnknownId);
                Advanced.IsExpanded = true;
                AllowUnknown.StartBringIntoView();
                return false;
            }
            _rows[_selected] = row;
            Explain();
            return true;
        }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidDataException)
        {
            var named = MetricField.SelectedIndex >= 0;
            Explain(named ? "Use numbers for the range, with the maximum above the minimum. For example, 0 and 100."
                : "Choose a metric, or check its exact ID and range.");
            Advanced.IsExpanded = true;
            AdvancedFields.StartBringIntoView();
            return false;
        }
    }

    private void OnPcLayout(object sender, RoutedEventArgs args) =>
        PreviewLayout(CompositionTemplates.Pc, "CPU, RAM and uptime. Requires Hardware.");

    private void OnGamingLayout(object sender, RoutedEventArgs args) =>
        PreviewLayout(CompositionTemplates.Gaming, "Display intervals and FPS P1 (10 s). Requires Gaming and PresentMon.");

    private void OnFramePacingLayout(object sender, RoutedEventArgs args) =>
        PreviewLayout(CompositionTemplates.FramePacing,
            "Only the game: FPS, the longest and the mean display interval (1 s) and FPS P1 (10 s). Requires Gaming and PresentMon.");

    private void OnDefaultLayout(object sender, RoutedEventArgs args) =>
        PreviewLayout(CompositionTemplates.DefaultGaming, "Cerith's starting rows for Gaming.");

    private void PreviewLayout(MetricComposition template, string description)
    {
        if (!Capture()) return;
        if (_templates.PreviewGaming(template, _selected) is not int firstRow)
        {
            LayoutNotice.Text = $"This preset cannot fit beside your AI rows ({MetricComposition.MaximumRows} total). Your draft is unchanged.";
            LayoutNotice.Visibility = Visibility.Visible;
            EditorScroll.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }
        Refresh(firstRow);
        RestoreDraftButton.IsEnabled = true;
        LayoutNotice.Text = description + " AI rows and Sources unchanged.";
        LayoutNotice.Visibility = Visibility.Visible;
        EditorScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnRestoreDraft(object sender, RoutedEventArgs args)
    {
        if (_templates.Restore() is not int index) return;
        Refresh(index);
        var focus = RestoreDraftButton.FocusState;
        if (focus != FocusState.Unfocused) TryLayoutButton.Focus(focus);
        RestoreDraftButton.IsEnabled = false;
        LayoutNotice.Text = "Your previous draft is back.";
        EditorScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || RowsList.SelectedIndex < 0 || RowsList.SelectedIndex == _selected) return;
        int index = RowsList.SelectedIndex;
        if (!Capture()) { _updating = true; RowsList.SelectedIndex = _selected; _updating = false; return; }
        Refresh(index);
    }
    private void OnMetricChosen(object sender, SelectionChangedEventArgs args)
    {
        if (_updating || MetricField.SelectedIndex < 0) return;
        var id = _choices[MetricField.SelectedIndex].Id;
        if (id == IdField.Text) return;
        IdField.Text = id;
        // Whole numbers for percentages, temperatures and speeds; one decimal for sizes and times.
        if (_reported.FirstOrDefault(metric => metric.Id.Value == id) is { } metric)
            FormatField.SelectedIndex = metric.ValueKind == MetricValueKind.Int64 && metric.Unit != "B" ||
                metric.Unit is "%" or "°C" or "MHz" or "RPM" or "FPS" ? 0 : 1;
        // The row takes its new name at once; an unfinished range waits for its own correction.
        if (Capture()) Refresh(_selected);
    }

    private void OnIdChanged(object sender, TextChangedEventArgs args)
    {
        AllowUnknown.IsChecked = false;
        if (_updating) return;
        _updating = true;
        ShowChosen();
        _updating = false;
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_updating && KindField.SelectedIndex >= 0)
            RangeFields.Visibility = KindField.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private void OnAdd(object sender, RoutedEventArgs args)
    {
        if (!Capture()) return;
        if (_rows.Count == MetricComposition.MaximumRows) { Explain($"A layout has at most {MetricComposition.MaximumRows} rows."); return; }
        _rows.Insert(_selected + 1, new(CompositionKind.Text, _choices.FirstOrDefault(choice => _rows.All(row => row.Id != choice.Id)).Id ?? "cpu.total.usage", "0"));
        Refresh(_selected + 1);
        MetricField.Focus(FocusState.Programmatic);
        MetricField.IsDropDownOpen = true;
    }
    private void OnRemove(object sender, RoutedEventArgs args)
    {
        if (_rows.Count == 1) { Explain("A layout needs at least one row."); return; }
        _rows.RemoveAt(_selected);
        Refresh(Math.Min(_selected, _rows.Count - 1));
    }
    private void Move(int offset)
    {
        if (!Capture()) return;
        int next = _selected + offset;
        if (next < 0 || next >= _rows.Count) return;
        (_rows[next], _rows[_selected]) = (_rows[_selected], _rows[next]);
        Refresh(next);
    }
    private void OnUp(object sender, RoutedEventArgs args) => Move(-1);
    private void OnDown(object sender, RoutedEventArgs args) => Move(1);
    private void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!Capture()) { args.Cancel = true; return; }
        try { Result = new MetricComposition(_rows); }
        catch (InvalidDataException) { Explain("This layout is not valid."); args.Cancel = true; }
    }
}
