using Avalonia.Controls;
using Avalonia.Interactivity;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public partial class ConflictResultsView : UserControl {
    public event Action? CloseRequested;

    public ConflictResultsView() {
        InitializeComponent();
        EmbeddedDetailView.CloseRequested += OnDetailCloseRequested;
    }

    internal Control PrimaryFocusTarget => CloseButton;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnDetailCloseRequested() {
        if (DataContext is ConflictResultsViewModel { HasActiveDetail: true } viewModel)
            viewModel.BackToListCommand.Execute(null);
        else
            CloseRequested?.Invoke();
    }
}
