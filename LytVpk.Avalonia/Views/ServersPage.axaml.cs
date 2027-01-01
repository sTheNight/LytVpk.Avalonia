using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public partial class ServersPage : UserControl {
    public ServersPage() {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnKeyDown(object? sender, KeyEventArgs args) {
        if (args.Key == Key.F5 && args.KeyModifiers == KeyModifiers.None &&
            DataContext is ServersViewModel { Empty: false } viewModel) {
            viewModel.RefreshCommand.Execute(null);
            args.Handled = true;
        }
    }
}
