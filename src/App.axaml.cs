using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.Views;

namespace LytVpk.Avalonia;

public sealed partial class App : Application {
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted() {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            var state = new StateStore();
            ApplyTheme(state.Settings.Theme);
            var window = new MainWindow();
            window.InitializeWorkspace(state, desktop.Args ?? []);
            desktop.MainWindow = window;
        }
#if DEBUG
        this.AttachDevTools();
#endif
        base.OnFrameworkInitializationCompleted();
    }

    internal static void ApplyTheme(AppTheme theme) {
        if (Current is { } app) {
            app.RequestedThemeVariant = theme switch {
                LightTheme => ThemeVariant.Light,
                DarkTheme => ThemeVariant.Dark,
                SystemTheme => ThemeVariant.Default
            };
        }
    }
}