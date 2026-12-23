using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class SettingsViewModel : ObservableObject {
    private readonly WorkspaceViewModel _workspace;
    private static readonly AppTheme[] Themes = [new SystemTheme(), new LightTheme(), new DarkTheme()];
    private static readonly string[] ApiLines = [NetworkConfig.ApiPrimary, NetworkConfig.ApiBackup, NetworkConfig.ApiCustom];
    private static readonly string[] ProxyModes = [NetworkConfig.ProxySystem, NetworkConfig.ProxyDirect, NetworkConfig.ProxyManual];
    private bool _loading;

    [ObservableProperty] public partial int ThemeIndex { get; set; }
    [ObservableProperty] public partial bool UseSystemAccentColor { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCustomApi))] public partial int ApiLineIndex { get; set; }
    [ObservableProperty] public partial string ApiDescription { get; private set; } = "主线路";
    [ObservableProperty] public partial string CustomApiUrl { get; set; } = "";
    [ObservableProperty] public partial string CustomApiStatus { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsManualProxy)), NotifyPropertyChangedFor(nameof(CanOptimizeIp))]
    public partial int ProxyModeIndex { get; set; }
    [ObservableProperty] public partial string ProxyDescription { get; private set; } = "跟随系统";
    [ObservableProperty] public partial string ProxyUrl { get; set; } = "";
    [ObservableProperty] public partial string ProxyStatus { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanProbeIp))] public partial bool IpOptimizeEnabled { get; set; }
    [ObservableProperty] public partial string IpOptimizeStatus { get; private set; } = "Steam CDN 节点测速";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanProbeIp))] public partial bool IsProbingIps { get; private set; }
    [ObservableProperty] public partial bool KeepWorkshopMetadata { get; set; }
    [ObservableProperty] public partial bool PreferPermanentDelete { get; set; }
    [ObservableProperty] public partial string SnapshotFolder { get; private set; }
    public bool IsCustomApi => ApiLineIndex == 2;
    public bool IsManualProxy => ProxyModeIndex == 2;
    public bool CanOptimizeIp => !IsManualProxy;
    public bool CanProbeIp => !IsManualProxy && IpOptimizeEnabled && !IsProbingIps;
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
        ApiLineIndex = NetworkConfig.NormalizeApiLine(settings.ApiLine) switch {
            NetworkConfig.ApiBackup => 1,
            NetworkConfig.ApiCustom => 2,
            _ => 0
        };
        CustomApiUrl = settings.CustomApiUrl ?? "";
        ProxyModeIndex = NetworkConfig.NormalizeProxyMode(settings.ProxyMode) switch {
            NetworkConfig.ProxyDirect => 1,
            NetworkConfig.ProxyManual => 2,
            _ => 0
        };
        ProxyUrl = settings.ProxyUrl ?? "";
        IpOptimizeEnabled = settings.IpOptimizeEnabled != false;
        RefreshApiStatus();
        RefreshProxyStatus();
        RefreshIpOptimizeStatus();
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
        if (_loading || value < 0 || value >= ApiLines.Length)
            return;

        var settings = _workspace.State.Settings;
        var line = ApiLines[value];
        if (line == NetworkConfig.ApiCustom) {
            if (NetworkConfig.TryParseApiBaseUrl(CustomApiUrl, out var normalized, out _)) {
                CustomApiUrl = normalized!;
                var updated = settings with { ApiLine = line, CustomApiUrl = normalized };
                if (TrySave(updated)) {
                    WorkshopService.ConfigureNetwork(updated);
                    RefreshApiStatus();
                }
            } else {
                RefreshApiStatus();
                CustomApiStatus = "请输入有效 API 地址后点击「应用」。";
            }
            return;
        }

        if (line != settings.ApiLine) {
            var next = settings with { ApiLine = line };
            if (TrySave(next)) {
                WorkshopService.ConfigureNetwork(next);
                RefreshApiStatus();
            }
        }
    }

    [RelayCommand]
    private void ApplyCustomApi() {
        if (!NetworkConfig.TryParseApiBaseUrl(CustomApiUrl, out var normalized, out var error)) {
            CustomApiStatus = error ?? "API 地址无效。";
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "API 地址无效", CustomApiStatus);
            return;
        }

        CustomApiUrl = normalized!;
        var next = _workspace.State.Settings with { ApiLine = NetworkConfig.ApiCustom, CustomApiUrl = normalized };
        if (TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            RefreshApiStatus();
            _workspace.SetStatus($"已应用自定义 API：{normalized}");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已应用自定义 API", normalized);
        }
    }

    partial void OnProxyModeIndexChanged(int value) {
        if (_loading || value < 0 || value >= ProxyModes.Length)
            return;

        var mode = ProxyModes[value];
        var settings = _workspace.State.Settings;
        if (mode == NetworkConfig.ProxyManual) {
            if (NetworkConfig.TryParseProxyUrl(ProxyUrl, out var uri, out _)) {
                var normalized = uri!.AbsoluteUri.TrimEnd('/');
                ProxyUrl = normalized;
                var updated = settings with { ProxyMode = mode, ProxyUrl = normalized };
                if (TrySave(updated)) {
                    WorkshopService.ConfigureNetwork(updated);
                    RefreshProxyStatus();
                }
            } else {
                RefreshProxyStatus();
                ProxyStatus = "请输入有效代理地址后点击「应用」。";
            }
            RefreshIpOptimizeStatus();
            return;
        }

        var next = settings with { ProxyMode = mode };
        if (mode != settings.ProxyMode && TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            RefreshProxyStatus();
        }
        RefreshIpOptimizeStatus();
    }

    partial void OnIpOptimizeEnabledChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.IpOptimizeEnabled != false))
            return;

        var next = settings with { IpOptimizeEnabled = value };
        if (TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            RefreshIpOptimizeStatus();
        }
    }

    private void RefreshApiStatus() {
        var settings = _workspace.State.Settings;
        var savedLine = NetworkConfig.NormalizeApiLine(settings.ApiLine);
        var savedCustom = savedLine == NetworkConfig.ApiCustom &&
                          NetworkConfig.TryParseApiBaseUrl(settings.CustomApiUrl, out var url, out _)
            ? url
            : null;
        var activeLabel = savedLine switch {
            NetworkConfig.ApiBackup => "备用线路",
            NetworkConfig.ApiCustom when savedCustom is not null => savedCustom,
            _ => "主线路"
        };

        if (IsCustomApi && savedCustom is null) {
            ApiDescription = $"未生效（当前：{activeLabel}）";
            CustomApiStatus = "请输入并应用 API 地址";
        } else {
            ApiDescription = activeLabel;
            CustomApiStatus = "";
        }
    }

    private void RefreshProxyStatus() {
        var settings = _workspace.State.Settings;
        var savedMode = NetworkConfig.NormalizeProxyMode(settings.ProxyMode);
        var savedProxy = savedMode == NetworkConfig.ProxyManual &&
                         NetworkConfig.TryParseProxyUrl(settings.ProxyUrl, out var uri, out _)
            ? uri!.AbsoluteUri.TrimEnd('/')
            : null;
        var activeLabel = savedMode switch {
            NetworkConfig.ProxyDirect => "直连",
            NetworkConfig.ProxyManual when savedProxy is not null => savedProxy,
            _ => "跟随系统"
        };

        if (IsManualProxy && savedProxy is null) {
            ProxyDescription = $"未生效（当前：{activeLabel}）";
            ProxyStatus = "请输入并应用代理地址";
        } else {
            ProxyDescription = activeLabel;
            ProxyStatus = "";
        }
    }

    private void RefreshIpOptimizeStatus() {
        if (IsManualProxy) {
            IpOptimizeStatus = "手动代理下已暂停";
            return;
        }

        if (!IpOptimizeEnabled) {
            IpOptimizeStatus = "已关闭";
            return;
        }

        var (ip, category) = WorkshopService.PreferredCdnIp;
        IpOptimizeStatus = ip is not null
            ? $"{ip}（{category ?? "内置"}）"
            : "Steam CDN 节点测速";
    }

    [RelayCommand]
    private void ApplyProxy() {
        if (!NetworkConfig.TryParseProxyUrl(ProxyUrl, out var uri, out var error)) {
            ProxyStatus = error ?? "代理地址无效。";
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "代理地址无效", ProxyStatus);
            return;
        }

        var normalized = uri!.AbsoluteUri.TrimEnd('/');
        ProxyUrl = normalized;
        var next = _workspace.State.Settings with { ProxyMode = NetworkConfig.ProxyManual, ProxyUrl = normalized };
        if (TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            RefreshProxyStatus();
            RefreshIpOptimizeStatus();
            _workspace.SetStatus($"已应用代理：{normalized}");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已应用代理", normalized);
        }
    }

    [RelayCommand]
    private async Task ProbeCdnIpsAsync() {
        if (IsProbingIps || IsManualProxy || !IpOptimizeEnabled)
            return;

        IsProbingIps = true;
        IpOptimizeStatus = "测速中…";
        try {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var results = await WorkshopService.ProbeCdnIpsAsync(_workspace.State.Settings, cts.Token);
            var best = results.Where(r => r.Ok).OrderBy(r => r.ElapsedMs).FirstOrDefault();
            var okCount = results.Count(r => r.Ok);
            if (best is not null) {
                IpOptimizeStatus = $"{best.Option.Ip} · {best.ElapsedMs}ms（{okCount}/{results.Count}）";
                _workspace.SetStatus($"Steam CDN IP 优选完成：{best.Option.Ip} ({best.ElapsedMs}ms)。");
            } else {
                IpOptimizeStatus = "无可用节点";
                _workspace.SetStatus("Steam CDN IP 优选失败：无可用节点。");
            }
        } catch (Exception exception) {
            IpOptimizeStatus = $"测速失败：{exception.Message}";
        } finally {
            IsProbingIps = false;
        }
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