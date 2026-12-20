#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class SecondScreenPane : UserControl
{
    private readonly List<(MetricReadout View, MetricSubscription Source, Action Refresh)> _bound = [];
    private readonly List<(Button Button, Border Host)> _slots = [];
    private SecondScreenLayout _layout;
    private bool _listening;
    private string? _featuredLabel;

    public SecondScreenPane()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Reflow();
    }

    internal void Bind(MetricComposition composition, MetricSubscription[] subscriptions, bool visible)
    {
        Clear();
        foreach (var row in composition.OverviewRows())
        {
            var id = new MetricId(row.Id);
            var source = subscriptions.Single(s => s.MetricId == id);
            var view = new MetricReadout(new(id, row.Format), separator: false, overview: true);
            view.UseSecondScreenLayout();
            if (Featured.Child is null) Featured.Child = view;
            else
            {
                var host = new Border { Child = view };
                var button = new Button { Style = (Style)Resources["FeatureReading"], Content = host };
                ToolTipService.SetToolTip(button, "Make this the main reading");
                button.Click += OnFeature;
                _slots.Add((button, host));
                Shelf.Children.Add(button);
            }
            void Refresh() => RefreshValue(view);
            _bound.Add((view, source, Refresh));
            view.PresentationChanged += Refresh;
        }
        ShelfGroup.Visibility = _slots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        LeadCaption.Visibility = ShelfGroup.Visibility;
        LeadRule.Width = _slots.Count == 0 ? 56 : 24;
        LeadRule.Height = _slots.Count == 0 ? 3 : 2;
        AutomationProperties.SetHelpText(Viewport, _slots.Count == 0 ? "Escape returns to the widget."
            : "Select another reading to feature it. Escape returns to the widget.");
        SetListening(visible);
        Viewport.ChangeView(null, 0, null, true);
    }

    // A hidden panel keeps its selection, not another renderer running on every sample.
    // The widget owns the subscriptions, so restore directly from their latest state.
    internal void SetListening(bool visible)
    {
        if (_listening == visible || _bound.Count == 0) return;
        _listening = visible;
        foreach (var (view, source, _) in _bound)
        {
            if (visible)
            {
                source.Updated += view.Apply;
                view.Apply(source);
            }
            else
            {
                source.Updated -= view.Apply;
                view.BreakScreenTrace();
            }
        }
        if (visible) Reflow();
    }

    internal void Clear()
    {
        SetListening(false);
        foreach (var (view, _, refresh) in _bound) view.PresentationChanged -= refresh;
        foreach (var (button, _) in _slots) button.Click -= OnFeature;
        _bound.Clear();
        _slots.Clear();
        Featured.Child = null;
        Shelf.Children.Clear();
        Shelf.ColumnDefinitions.Clear();
        Shelf.RowDefinitions.Clear();
        _layout = default;
        _featuredLabel = null;
        AutomationProperties.SetName(Viewport, "Second screen");
    }

    private void Reflow()
    {
        if (!_listening || Featured.Child is not MetricReadout lead || ActualWidth < 32 || ActualHeight <= 0) return;
        _layout = SecondScreenLayout.Measure(ActualWidth, ActualHeight, _bound.Count);
        Board.Width = _layout.Width;
        LeadColumn.Width = _layout.PrimaryWidth;
        LeadColumn.MinHeight = _layout.Beside ? Math.Max(0, ActualHeight - 12) : 0;
        lead.SizeForScreen(_layout.PrimaryWidth, _layout.PrimarySize, _layout.ShowLeadTrace);
        if (_slots.Count == 0) return;
        // The short stacked layout needs the first alternate's value and state, not two headings.
        bool shortStack = !_layout.ShowLeadTrace;
        LeadCaption.Text = shortStack ? "Main reading · select another below" : "Main reading";
        FeaturePrompt.Visibility = shortStack ? Visibility.Collapsed : Visibility.Visible;
        ShelfGroup.RowSpacing = shortStack ? 0 : 6;
        ShelfGroup.Width = _layout.ShelfWidth;
        Shelf.ColumnSpacing = SecondScreenLayout.Gap;
        Grid.SetColumn(ShelfGroup, _layout.Beside ? 1 : 0);
        Grid.SetRow(ShelfGroup, _layout.Beside ? 0 : 1);
        ShelfGroup.Margin = _layout.Beside ? new Thickness(SecondScreenLayout.Gap, 0, 0, 0) : new Thickness(0, 8, 0, 0);
        if (Shelf.ColumnDefinitions.Count != _layout.Columns)
        {
            Shelf.ColumnDefinitions.Clear();
            Shelf.RowDefinitions.Clear();
            for (int i = 0; i < _layout.Columns; i++) Shelf.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < _slots.Count; i++)
            {
                if (i % _layout.Columns == 0) Shelf.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(_slots[i].Button, i % _layout.Columns);
                Grid.SetRow(_slots[i].Button, i / _layout.Columns);
            }
        }
        foreach (var (_, host) in _slots)
        {
            var view = (MetricReadout)host.Child;
            view.SizeForScreen(_layout.OtherWidth, _layout.OtherSize);
            RefreshValue(view);
        }
    }

    private void RefreshValue(MetricReadout view)
    {
        if (view == Featured.Child)
        {
            IdentifyLead(view);
            if (_layout.PrimarySize == 0) return;
            view.FitScreenValue(_layout.PrimaryWidth, _layout.PrimarySize);
            return;
        }
        if (_layout.PrimarySize == 0) return;
        view.FitScreenValue(_layout.OtherWidth, _layout.OtherSize);
        foreach (var (button, host) in _slots)
            if (host.Child == view)
            {
                AutomationProperties.SetName(button, $"Feature {AutomationProperties.GetName(view)}");
                break;
            }
    }

    // Focus returns to this viewport after a swap. Name the selected metric, not its
    // changing value, so each incoming sample doesn't repeat the focus announcement.
    private void IdentifyLead(MetricReadout lead)
    {
        if (_featuredLabel == lead.ScreenLabel) return;
        _featuredLabel = lead.ScreenLabel;
        AutomationProperties.SetName(Viewport, $"Second screen. Main reading: {_featuredLabel}.");
    }

    internal void FocusReadings() => Viewport.Focus(FocusState.Programmatic);

    private void OnFeature(object sender, RoutedEventArgs args)
    {
        if (!_listening || _layout.PrimarySize == 0 ||
            sender is not Button { Content: Border { Child: MetricReadout selected } host } ||
            Featured.Child is not MetricReadout current) return;
        // Move only children, not templated presenters. Both readings keep their live traces.
        host.Child = null;
        Featured.Child = selected;
        host.Child = current;
        selected.SizeForScreen(_layout.PrimaryWidth, _layout.PrimarySize, _layout.ShowLeadTrace);
        current.SizeForScreen(_layout.OtherWidth, _layout.OtherSize);
        RefreshValue(current);
        IdentifyLead(selected);
        FocusReadings();
        Viewport.ChangeView(null, 0, null, true);
    }
}
