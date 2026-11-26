using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class SettingsViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private static readonly string[] Themes = ["system", "light", "dark"];
    private bool _loading;

    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial int ApiLineIndex { get; set; }
    [ObservableProperty] public partial bool KeepWorkshopMetadata { get; set; }
    [ObservableProperty] public partial string SnapshotFolder { get; private set; }
    public string Version => ".NET 11 · C# 15 · Avalonia 12.2.0";

    internal SettingsViewModel(WorkspaceViewModel workspace)
    {
        _workspace = workspace;
        SnapshotFolder = workspace.State.SnapshotDirectory;
        Reload();
    }

    private void Reload()
    {
        _loading = true;
        var settings = _workspace.State.Settings;
        ThemeIndex = Math.Max(0, Array.IndexOf(Themes, settings.Theme));
        ApiLineIndex = settings.ApiLine == "backup" ? 1 : 0;
        KeepWorkshopMetadata = settings.WorkshopMetaEnabled != false;
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _loading = false;
    }

    partial void OnThemeIndexChanged(int value)
    {
        if (!_loading && value >= 0 && value < Themes.Length)
            App.ApplyTheme(Themes[value]);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var saved = false;
        await _workspace.RunAsync("正在保存设置…", async token =>
        {
            var settings = _workspace.State.Settings;
            var previousMetadata = settings.WorkshopMetaEnabled != false;
            var theme = Themes[Math.Clamp(ThemeIndex, 0, Themes.Length - 1)];
            _workspace.State.SaveSettings(settings with
            {
                Theme = theme,
                ApiLine = ApiLineIndex == 1 ? "backup" : "primary",
                WorkshopMetaEnabled = KeepWorkshopMetadata
            });
            saved = true;
            if (previousMetadata != KeepWorkshopMetadata)
                await _workspace.Mods.ScanAsync(token);
            _workspace.SetStatus("已保存设置。");
        });
        if (!saved)
        {
            Reload();
            App.ApplyTheme(_workspace.State.Settings.Theme);
        }
    }

    [RelayCommand]
    private Task PickSnapshotAsync() => _workspace.RunAsync("正在选择快照目录…", async _ =>
    {
        if (await _workspace.Desktop.FolderAsync("选择快照的保存目录") is { } path)
        {
            _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = path });
            SnapshotFolder = _workspace.State.SnapshotDirectory;
            _workspace.SetStatus("已保存快照目录。");
        }
        else
            _workspace.SetStatus("已取消选择目录。");
    });

    [RelayCommand]
    private Task ResetSnapshotAsync() => _workspace.RunAsync("正在恢复默认快照目录…", _ =>
    {
        _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = null });
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _workspace.SetStatus("已恢复默认快照目录。");
        return Task.CompletedTask;
    });

    [RelayCommand] private Task SourceAsync() => _workspace.OpenAsync("https://github.com/LaoYutang/lytvpk");
}
