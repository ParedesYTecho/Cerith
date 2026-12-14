#nullable enable
using System;
using Microsoft.UI.Xaml.Controls;

namespace Cerith.WidgetHost;

public sealed partial class WorkspaceSelector : UserControl
{
    internal event Action<WidgetWorkspace>? Changed;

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

    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not null) Changed?.Invoke(SelectedWorkspace);
    }
}
