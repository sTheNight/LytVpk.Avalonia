using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LytVpk.Avalonia.Views;

public partial class ModDetailsView : UserControl
{
    public event Action? CloseRequested;

    public ModDetailsView() => InitializeComponent();

    internal Control PrimaryFocusTarget => CloseButton;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
