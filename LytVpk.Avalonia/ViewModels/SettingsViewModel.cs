using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class SettingsViewModel : ObservableObject {
    private readonly WorkspaceViewModel _workspace;
    private static readonly AppTheme[] Themes = [new SystemTheme(), new LightTheme(), new DarkTheme()];
    private bool _loading;

    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial bool UseSystemAccentColor { get; set; }
    [ObservableProperty] public partial int ApiLineIndex { get; set; }
    [ObservableProperty] public partial bool KeepWorkshopMetadata { get; set; }
    [ObservableProperty] public partial bool PreferPermanentDelete { get; set; }
    [ObservableProperty] public partial string SnapshotFolder { get; private set; }
    public WorkspaceViewModel Workspace => _workspace;
    public string Version => $"{BuildInfo.AppVersion} ({BuildInfo.GitCommit})";

    internal SettingsViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
        SnapshotFolder = workspace.State.SnapshotDirectory;
        Reload();
    }

    private void Reload() {
        _loading = true;
        var settings = _workspace.State.Settings;
        ThemeIndex = settings.Theme switch {
            LightTheme => 1,
            DarkTheme => 2,
            SystemTheme => 0
        };
        UseSystemAccentColor = settings.UseSystemAccentColor != false;
        ApiLineIndex = settings.ApiLine == "backup" ? 1 : 0;
        KeepWorkshopMetadata = settings.WorkshopMetaEnabled != false;
        PreferPermanentDelete = settings.PreferPermanentDelete == true;
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _loading = false;
    }

    partial void OnThemeIndexChanged(int value) {
        if (_loading || value < 0 || value >= Themes.Length)
            return;

        var settings = _workspace.State.Settings;
        var theme = Themes[value];
        if (!Equals(theme.Value, settings.Theme.Value) && TrySave(settings with { Theme = theme }))
            App.ApplyTheme(theme);
    }

    partial void OnUseSystemAccentColorChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.UseSystemAccentColor != false))
            return;

        if (TrySave(settings with { UseSystemAccentColor = value }))
            App.ApplySystemAccent(value);
    }

    partial void OnApiLineIndexChanged(int value) {
        if (_loading || value is not (0 or 1))
            return;

        var settings = _workspace.State.Settings;
        var line = value == 1 ? "backup" : "primary";
        if (line != settings.ApiLine)
            TrySave(settings with { ApiLine = line });
    }

    partial void OnKeepWorkshopMetadataChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.WorkshopMetaEnabled != false))
            return;

        if (TrySave(settings with { WorkshopMetaEnabled = value }) && _workspace.Addons is not null)
            _ = _workspace.RunAsync(TaskScope.ModLibrary, "设置已保存，正在刷新 Mod 列表…", _workspace.Mods.ScanAsync,
                "设置已保存，但 Mod 列表刷新失败");
    }

    partial void OnPreferPermanentDeleteChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.PreferPermanentDelete == true))
            return;

        if (TrySave(settings with { PreferPermanentDelete = value }))
            _workspace.Mods.RefreshDeleteMode();
    }

    private bool TrySave(AppSettings settings) {
        try {
            _workspace.State.SaveSettings(settings);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            // Restore the controls after the two-way binding finishes writing the rejected value.
            Dispatcher.UIThread.Post(Reload);
            if (!_workspace.Busy)
                _workspace.SetStatus("设置保存失败，已保留原值。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Error, "设置保存失败", exception.Message);
            return false;
        }

        if (!_workspace.Busy)
            _workspace.SetStatus("已保存设置。");
        return true;
    }

    [RelayCommand]
    private Task PickSnapshotAsync() => _workspace.RunAsync("正在选择快照目录…", async _ => {
        if (await _workspace.Desktop.FolderAsync("选择快照的保存目录") is { } path) {
            _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = path });
            SnapshotFolder = _workspace.State.SnapshotDirectory;
            _workspace.SetStatus("已保存快照目录。");
        } else
            _workspace.SetStatus("已取消选择目录。");
    });

    [RelayCommand]
    private Task ResetSnapshotAsync() => _workspace.RunAsync("正在恢复默认快照目录…", _ => {
        _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = null });
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _workspace.SetStatus("已恢复默认快照目录。");
        return Task.CompletedTask;
    });

    [RelayCommand] private Task SourceAsync() => _workspace.OpenAsync("https://github.com/LaoYutang/lytvpk");
}