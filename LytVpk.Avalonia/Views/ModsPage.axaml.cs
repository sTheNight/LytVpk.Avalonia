using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public partial class ModsPage : UserControl {
    private const double MinCardWidth = 216;
    private const double CardSpacing = 10;

    public ModsPage() {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(ContextRequestedEvent, PrepareModContextMenu, RoutingStrategies.Tunnel);
        AddHandler(DoubleTappedEvent, OnModDoubleTapped);
    }

    private void OnCardsLoaded(object? sender, RoutedEventArgs args) => UpdateCardColumns(ModCardsList.Bounds.Width);

    private void OnCardsSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateCardColumns(args.NewSize.Width);

    private void UpdateCardColumns(double width) {
        if (ModCardsList.ItemsPanelRoot is not UniformGrid grid)
            return;

        var available = width - ModCardsList.Padding.Left - ModCardsList.Padding.Right;
        if (available <= 0)
            return;

        var columns = Math.Max(1, (int)Math.Floor((available + CardSpacing) / (MinCardWidth + CardSpacing)));
        if (grid.Columns != columns)
            grid.Columns = columns;
    }

    private void OnModDoubleTapped(object? sender, TappedEventArgs args) {
        if (args.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: ModItem item } container ||
            container.FindAncestorOfType<ListBox>() is not { } list ||
            DataContext is not ModsViewModel { CanOpenContextMenu: true } viewModel)
            return;

        list.SelectedItems?.Clear();
        list.SelectedItem = item;
        if (viewModel.ShowDetailCommand.CanExecute(null)) {
            viewModel.ShowDetailCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void PrepareModContextMenu(object? sender, ContextRequestedEventArgs args) {
        if (args.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { ContextMenu: { } menu, DataContext: ModItem item } container ||
            container.FindAncestorOfType<ListBox>() is not { } list)
            return;

        if (DataContext is not ModsViewModel { CanOpenContextMenu: true } viewModel) {
            args.Handled = true;
            return;
        }

        if (!container.IsSelected)
            list.SelectedItem = item;
        menu.DataContext = viewModel;
    }

    private void OnDragOver(object? sender, DragEventArgs args) {
        if (DataContext is ModsViewModel { CanDrop: true } && GetImportPaths(args).Length > 0) {
            args.DragEffects = DragDropEffects.Copy;
            args.Handled = true;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs args) {
        if (DataContext is not ModsViewModel { CanDrop: true } viewModel)
            return;

        var paths = GetImportPaths(args);
        if (paths.Length > 0) {
            args.Handled = true;
            await viewModel.DropAsync(paths);
        }
    }

    private static string[] GetImportPaths(DragEventArgs args) =>
        (args.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath()).OfType<string>()
            .Where(ModLibrary.CanImportDrop).ToArray();

    private void OnKeyDown(object? sender, KeyEventArgs args) {
        if (args.Key == Key.F && args.KeyModifiers.HasFlag(KeyModifiers.Control)) {
            SearchBox.Focus();
            SearchBox.SelectAll();
            args.Handled = true;
        } else if (args.Key == Key.F5 && DataContext is ModsViewModel { HasFolder: true } viewModel) {
            viewModel.RefreshCommand.Execute(null);
            args.Handled = true;
        }
    }
}