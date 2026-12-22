#nullable enable
using System;
using System.Collections.Immutable;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class WorkspaceSelector : UserControl
{
    internal event Action<WidgetWorkspace>? Changed;
    internal event Action<QuotaPreset>? QuotaRequested;
    private ImmutableArray<QuotaPreset> _pages = [];

    public WorkspaceSelector()
    {
        InitializeComponent();
        WorkspaceBar.SelectedItem = GamingItem;
        WorkspaceBar.SelectionChanged += OnSelectionChanged;
    }

    internal WidgetWorkspace SelectedWorkspace =>
        WorkspaceBar.SelectedItem == AiItem ? WidgetWorkspace.Ai : WidgetWorkspace.Game;

    internal void SelectWorkspace(WidgetWorkspace workspace) =>
        WorkspaceBar.SelectedItem = workspace == WidgetWorkspace.Ai ? AiItem : GamingItem;

    internal void SetQuotas(ImmutableArray<QuotaPreset> pages)
    {
        _pages = pages;
        Quotas.Visibility = pages.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    internal bool FocusQuotas() => !_pages.IsEmpty && Quotas.Focus(FocusState.Programmatic);

    private void OnOpenQuotas(object sender, RoutedEventArgs args)
    {
        if (_pages.IsEmpty) return;
        if (_pages.Length == 1)
        {
            QuotaRequested?.Invoke(_pages[0]);
            return;
        }
        // Open downward: the default upward placement ran past the top of the small widget window.
        var choices = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var page in _pages)
        {
            var item = new MenuFlyoutItem { Text = page.Label };
            item.Click += (_, _) => QuotaRequested?.Invoke(page);
            choices.Items.Add(item);
        }
        choices.ShowAt(Quotas);
    }

    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not null) Changed?.Invoke(SelectedWorkspace);
    }
}
