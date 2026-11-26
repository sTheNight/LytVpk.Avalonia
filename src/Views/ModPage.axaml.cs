using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public partial class ModPage : UserControl
{
    public ModPage()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDragOver(object? sender, DragEventArgs args)
    {
        if (DataContext is ModViewModel { CanDrop: true } && GetImportPaths(args).Length > 0)
        {
            args.DragEffects = DragDropEffects.Copy;
            args.Handled = true;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs args)
    {
        if (DataContext is not ModViewModel { CanDrop: true } viewModel)
            return;

        var paths = GetImportPaths(args);
        if (paths.Length > 0)
        {
            args.Handled = true;
            await viewModel.DropAsync(paths);
        }
    }

    private static string[] GetImportPaths(DragEventArgs args) =>
        (args.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath()).OfType<string>()
            .Where(ModLibrary.CanImport).ToArray();

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            args.Handled = true;
        }
        else if (args.Key == Key.F5 && DataContext is ModViewModel { HasFolder: true } viewModel)
        {
            viewModel.RefreshCommand.Execute(null);
            args.Handled = true;
        }
    }
}
