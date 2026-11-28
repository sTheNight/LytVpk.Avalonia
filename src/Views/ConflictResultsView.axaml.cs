using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public partial class ConflictResultsView : UserControl {
    public event Action? CloseRequested;

    public ConflictResultsView() {
        InitializeComponent();
        EmbeddedDetailView.CloseRequested += OnDetailCloseRequested;
        AddHandler(DoubleTappedEvent, OnConflictModDoubleTapped);
    }

    internal Control PrimaryFocusTarget => CloseButton;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnDetailCloseRequested() {
        if (DataContext is ConflictResultsViewModel { HasActiveDetail: true } viewModel)
            viewModel.BackToListCommand.Execute(null);
        else
            CloseRequested?.Invoke();
    }

    private void OnConflictModDoubleTapped(object? sender, TappedEventArgs args) {
        if (args.Source is not Visual source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: ConflictModEntry entry } ||
            DataContext is not ConflictResultsViewModel { HasActiveDetail: false } viewModel)
            return;

        viewModel.OpenModDetailCommand.Execute(entry);
        args.Handled = true;
    }
}
