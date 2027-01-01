using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LytVpk.Avalonia.Views;

public partial class ProblemModScanView : UserControl {
    public event Action? CloseRequested;

    public ProblemModScanView() => InitializeComponent();

    internal Control PrimaryFocusTarget => CloseButton;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
