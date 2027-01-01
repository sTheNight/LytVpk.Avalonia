using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed record ThemeOption(string Label, AppTheme Value);

internal sealed partial class SettingsViewModel : ObservableObject {
    private readonly WorkspaceViewModel _workspace;
    private static readonly IReadOnlyList<ThemeOption> ThemeList = [
        new("跟随系统", AppTheme.System),
        new("浅色", AppTheme.Light),
        new("深色", AppTheme.Dark)
    ];
    private static readonly IReadOnlyList<SelectOption> ApiLineList = [
        new("主线路", NetworkConfig.ApiPrimary),
        new("备用线路", NetworkConfig.ApiBackup),
        new("自定义", NetworkConfig.ApiCustom)
    ];
    private static readonly IReadOnlyList<SelectOption> ProxyModeList = [
        new("跟随系统", NetworkConfig.ProxySystem),
        new("直连", NetworkConfig.ProxyDirect),
        new("手动配置", NetworkConfig.ProxyManual)
    ];
    private static readonly IReadOnlyList<SelectOption> TranslateProviderList = [
        new("微软翻译", TranslationService.ProviderMicrosoft),
        new("Yandex 翻译", TranslationService.ProviderYandex),
        new("自定义 AI", TranslationService.ProviderCustom)
    ];
    private bool _loading;

    public IReadOnlyList<ThemeOption> ThemeOptions => ThemeList;
    public IReadOnlyList<SelectOption> ApiLineOptions => ApiLineList;
    public IReadOnlyList<SelectOption> ProxyModeOptions => ProxyModeList;
    public IReadOnlyList<SelectOption> TranslateProviderOptions => TranslateProviderList;

    [ObservableProperty] public partial ThemeOption? SelectedTheme { get; set; }
    [ObservableProperty] public partial bool UseSystemAccentColor { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCustomApi))] public partial SelectOption? SelectedApiLine { get; set; }
    [ObservableProperty] public partial string ApiDescription { get; private set; } = "主线路";
    [ObservableProperty] public partial string CustomApiUrl { get; set; } = "";
    [ObservableProperty] public partial string CustomApiStatus { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsManualProxy)), NotifyPropertyChangedFor(nameof(CanOptimizeIp))]
    public partial SelectOption? SelectedProxyMode { get; set; }
    [ObservableProperty] public partial string ProxyDescription { get; private set; } = "跟随系统";
    [ObservableProperty] public partial string ProxyUrl { get; set; } = "";
    [ObservableProperty] public partial string ProxyStatus { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanProbeIp))] public partial bool IpOptimizeEnabled { get; set; }
    [ObservableProperty] public partial string IpOptimizeStatus { get; private set; } = "Steam CDN 节点测速";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanProbeIp))] public partial bool IsProbingIps { get; private set; }
    [ObservableProperty] public partial bool KeepWorkshopMetadata { get; set; }
    [ObservableProperty] public partial bool PreferPermanentDelete { get; set; }
    [ObservableProperty] public partial int MaxConcurrentDownloads { get; set; } = 3;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCustomTranslate))]
    public partial SelectOption? SelectedTranslateProvider { get; set; }
    [ObservableProperty] public partial string TranslateCustomBaseUrl { get; set; } = "";
    [ObservableProperty] public partial string TranslateCustomModelId { get; set; } = "";
    [ObservableProperty] public partial string TranslateCustomApiKey { get; set; } = "";
    [ObservableProperty] public partial string TranslateCustomStatus { get; private set; } = "";
    [ObservableProperty] public partial string SnapshotFolder { get; private set; }
    public bool IsCustomApi => SelectedApiLine?.Value == NetworkConfig.ApiCustom;
    public bool IsManualProxy => SelectedProxyMode?.Value == NetworkConfig.ProxyManual;
    public bool IsCustomTranslate => SelectedTranslateProvider?.Value == TranslationService.ProviderCustom;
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
        SelectedTheme = ThemeList.FirstOrDefault(o => o.Value == settings.Theme) ?? ThemeList[0];
        UseSystemAccentColor = settings.UseSystemAccentColor != false;
        var apiLine = NetworkConfig.NormalizeApiLine(settings.ApiLine);
        SelectedApiLine = ApiLineList.FirstOrDefault(o => o.Value == apiLine) ?? ApiLineList[0];
        CustomApiUrl = settings.CustomApiUrl ?? "";
        var proxyMode = NetworkConfig.NormalizeProxyMode(settings.ProxyMode);
        SelectedProxyMode = ProxyModeList.FirstOrDefault(o => o.Value == proxyMode) ?? ProxyModeList[0];
        ProxyUrl = settings.ProxyUrl ?? "";
        IpOptimizeEnabled = settings.IpOptimizeEnabled != false;
        RefreshNetworkStatuses();
        KeepWorkshopMetadata = settings.WorkshopMetaEnabled != false;
        PreferPermanentDelete = settings.PreferPermanentDelete == true;
        MaxConcurrentDownloads = Math.Clamp(settings.MaxConcurrentDownloads ?? 3, 1, 6);
        var translateProvider = TranslationService.NormalizeProvider(settings.TranslateProvider);
        SelectedTranslateProvider = TranslateProviderList.FirstOrDefault(o => o.Value == translateProvider) ?? TranslateProviderList[0];
        TranslateCustomBaseUrl = settings.TranslateCustomBaseUrl ?? "";
        TranslateCustomModelId = settings.TranslateCustomModelId ?? "";
        TranslateCustomApiKey = settings.TranslateCustomApiKey ?? "";
        TranslateCustomStatus = "";
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _loading = false;
    }

    partial void OnSelectedThemeChanged(ThemeOption? value) {
        if (_loading || value is null)
            return;

        var settings = _workspace.State.Settings;
        if (value.Value != settings.Theme && TrySave(settings with { Theme = value.Value }))
            App.ApplyTheme(value.Value);
    }

    partial void OnUseSystemAccentColorChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.UseSystemAccentColor != false))
            return;

        if (TrySave(settings with { UseSystemAccentColor = value }))
            App.ApplySystemAccent(value);
    }

    partial void OnSelectedApiLineChanged(SelectOption? value) {
        if (_loading || value is null)
            return;

        var settings = _workspace.State.Settings;
        ApplyNetworkModeSelection(
            value.Value,
            NetworkConfig.ApiCustom,
            settings.ApiLine,
            () => TryNormalizeApiUrl(CustomApiUrl, out var url, out _) ? url : null,
            url => {
                CustomApiUrl = url;
                return settings with { ApiLine = NetworkConfig.ApiCustom, CustomApiUrl = url };
            },
            () => settings with { ApiLine = value.Value },
            () => CustomApiStatus = "请输入并应用 API 地址");
    }

    [RelayCommand]
    private void ApplyCustomApi() {
        if (!TryNormalizeApiUrl(CustomApiUrl, out var normalized, out var error)) {
            CustomApiStatus = error ?? "API 地址无效。";
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "API 地址无效", CustomApiStatus);
            return;
        }

        CustomApiUrl = normalized!;
        var next = _workspace.State.Settings with { ApiLine = NetworkConfig.ApiCustom, CustomApiUrl = normalized };
        ApplyAndNotify(next, "已应用自定义 API", normalized!);
    }

    partial void OnSelectedProxyModeChanged(SelectOption? value) {
        if (_loading || value is null)
            return;

        var settings = _workspace.State.Settings;
        ApplyNetworkModeSelection(
            value.Value,
            NetworkConfig.ProxyManual,
            settings.ProxyMode,
            () => TryNormalizeProxyUrl(ProxyUrl, out var url, out _) ? url : null,
            url => {
                ProxyUrl = url;
                return settings with { ProxyMode = NetworkConfig.ProxyManual, ProxyUrl = url };
            },
            () => settings with { ProxyMode = value.Value },
            () => ProxyStatus = "请输入并应用代理地址");
    }

    [RelayCommand]
    private void ApplyProxy() {
        if (!TryNormalizeProxyUrl(ProxyUrl, out var normalized, out var error)) {
            ProxyStatus = error ?? "代理地址无效。";
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "代理地址无效", ProxyStatus);
            return;
        }

        ProxyUrl = normalized!;
        var next = _workspace.State.Settings with { ProxyMode = NetworkConfig.ProxyManual, ProxyUrl = normalized };
        ApplyAndNotify(next, "已应用代理", normalized!);
    }

    partial void OnIpOptimizeEnabledChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.IpOptimizeEnabled != false))
            return;

        var next = settings with { IpOptimizeEnabled = value };
        if (TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            TranslationService.ConfigureNetwork(next);
            RefreshIpOptimizeStatus();
        }
    }

    private void ApplyNetworkModeSelection(
        string selectedMode,
        string customMode,
        string savedMode,
        Func<string?> tryNormalizeDraft,
        Func<string, AppSettings> buildCustomSettings,
        Func<AppSettings> buildPresetSettings,
        Action setMissingPrompt) {
        if (selectedMode == customMode) {
            if (tryNormalizeDraft() is { } normalized) {
                SaveNetwork(buildCustomSettings(normalized));
            } else {
                RefreshNetworkStatuses();
                setMissingPrompt();
            }
            return;
        }

        if (selectedMode != savedMode)
            SaveNetwork(buildPresetSettings());
        else
            RefreshNetworkStatuses();
    }

    private void SaveNetwork(AppSettings next) {
        if (TrySave(next)) {
            WorkshopService.ConfigureNetwork(next);
            TranslationService.ConfigureNetwork(next);
            RefreshNetworkStatuses();
        }
    }

    private void ApplyAndNotify(AppSettings next, string title, string value) {
        if (!TrySave(next))
            return;

        WorkshopService.ConfigureNetwork(next);
        TranslationService.ConfigureNetwork(next);
        RefreshNetworkStatuses();
        _workspace.SetStatus($"{title}：{value}");
        _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, title, value);
    }

    private static bool TryNormalizeApiUrl(string? raw, out string? normalized, out string? error) =>
        NetworkConfig.TryParseApiBaseUrl(raw, out normalized, out error);

    private static bool TryNormalizeProxyUrl(string? raw, out string? normalized, out string? error) {
        if (NetworkConfig.TryParseProxyUrl(raw, out var uri, out error)) {
            normalized = uri!.AbsoluteUri.TrimEnd('/');
            return true;
        }
        normalized = null;
        return false;
    }

    private void RefreshNetworkStatuses() {
        var settings = _workspace.State.Settings;
        var savedLine = NetworkConfig.NormalizeApiLine(settings.ApiLine);
        var savedCustom = savedLine == NetworkConfig.ApiCustom &&
                          TryNormalizeApiUrl(settings.CustomApiUrl, out var apiUrl, out _)
            ? apiUrl
            : null;
        var activeApi = savedLine switch {
            NetworkConfig.ApiBackup => "备用线路",
            NetworkConfig.ApiCustom when savedCustom is not null => savedCustom,
            _ => "主线路"
        };
        ApiDescription = IsCustomApi && savedCustom is null ? $"未生效（当前：{activeApi}）" : activeApi;
        CustomApiStatus = IsCustomApi && savedCustom is null ? "请输入并应用 API 地址" : "";

        var savedMode = NetworkConfig.NormalizeProxyMode(settings.ProxyMode);
        var savedProxy = savedMode == NetworkConfig.ProxyManual &&
                         TryNormalizeProxyUrl(settings.ProxyUrl, out var proxyUrl, out _)
            ? proxyUrl
            : null;
        var activeProxy = savedMode switch {
            NetworkConfig.ProxyDirect => "直连",
            NetworkConfig.ProxyManual when savedProxy is not null => savedProxy,
            _ => "跟随系统"
        };
        ProxyDescription = IsManualProxy && savedProxy is null ? $"未生效（当前：{activeProxy}）" : activeProxy;
        ProxyStatus = IsManualProxy && savedProxy is null ? "请输入并应用代理地址" : "";

        RefreshIpOptimizeStatus();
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
    private async Task ProbeCdnIpsAsync() {
        if (IsProbingIps || IsManualProxy || !IpOptimizeEnabled)
            return;

        IsProbingIps = true;
        IpOptimizeStatus = "测速中…";
        try {
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Network, "正在测速优选 Steam CDN 节点…", Key: "network-cdn-probe",
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: false, ErrorNotificationTitle: "CDN 测速失败"),
                async token => {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var results = await WorkshopService.ProbeCdnIpsAsync(_workspace.State.Settings, timeout.Token);
                    var best = results.Where(r => r.Ok).OrderBy(r => r.ElapsedMs).FirstOrDefault();
                    var okCount = results.Count(r => r.Ok);
                    if (best is not null) {
                        IpOptimizeStatus = $"{best.Option.Ip} · {best.ElapsedMs}ms（{okCount}/{results.Count}）";
                        _workspace.SetStatus($"Steam CDN IP 优选完成：{best.Option.Ip} ({best.ElapsedMs}ms)。");
                    } else {
                        IpOptimizeStatus = "无可用节点";
                        _workspace.SetStatus("Steam CDN IP 优选失败：无可用节点。");
                    }
                });
            if (status == TaskRunStatus.Cancelled)
                RefreshIpOptimizeStatus();
            else if (status == TaskRunStatus.Failed)
                IpOptimizeStatus = "测速失败";
        } finally {
            IsProbingIps = false;
        }
    }

    partial void OnKeepWorkshopMetadataChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.WorkshopMetaEnabled != false))
            return;

        if (TrySave(settings with { WorkshopMetaEnabled = value }) && _workspace.Addons is not null)
            _ = _workspace.Mods.RequestRescanAsync("设置已保存，正在刷新 Mod 列表…", "设置已保存，但 Mod 列表刷新失败");
    }

    partial void OnPreferPermanentDeleteChanged(bool value) {
        var settings = _workspace.State.Settings;
        if (_loading || value == (settings.PreferPermanentDelete == true))
            return;

        if (TrySave(settings with { PreferPermanentDelete = value }))
            _workspace.Mods.RefreshDeleteMode();
    }

    partial void OnMaxConcurrentDownloadsChanged(int value) {
        var clamped = Math.Clamp(value, 1, 6);
        var settings = _workspace.State.Settings;
        if (_loading || clamped == Math.Clamp(settings.MaxConcurrentDownloads ?? 3, 1, 6))
            return;

        TrySave(settings with { MaxConcurrentDownloads = clamped });
    }

    partial void OnSelectedTranslateProviderChanged(SelectOption? value) {
        if (_loading || value is null)
            return;

        var settings = _workspace.State.Settings;
        var provider = TranslationService.NormalizeProvider(value.Value);
        if (provider == TranslationService.NormalizeProvider(settings.TranslateProvider))
            return;

        TrySave(settings with { TranslateProvider = provider });
        TranslateCustomStatus = "";
    }

    [RelayCommand]
    private void ApplyCustomTranslate() {
        var baseUrl = TranslateCustomBaseUrl.Trim();
        var modelId = TranslateCustomModelId.Trim();
        var apiKey = TranslateCustomApiKey.Trim();
        if (string.IsNullOrEmpty(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https")) {
            TranslateCustomStatus = "Base URL 无效。";
            return;
        }
        if (string.IsNullOrEmpty(modelId)) {
            TranslateCustomStatus = "请填写模型 ID。";
            return;
        }
        if (string.IsNullOrEmpty(apiKey)) {
            TranslateCustomStatus = "请填写 API Key。";
            return;
        }

        TranslateCustomBaseUrl = baseUrl.TrimEnd('/');
        TranslateCustomModelId = modelId;
        TranslateCustomApiKey = apiKey;
        var next = _workspace.State.Settings with {
            TranslateProvider = TranslationService.ProviderCustom,
            TranslateCustomBaseUrl = TranslateCustomBaseUrl,
            TranslateCustomModelId = modelId,
            TranslateCustomApiKey = apiKey
        };
        if (TrySave(next)) {
            TranslateCustomStatus = "已保存";
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已保存翻译设置", modelId);
        }
    }

    private bool TrySave(AppSettings settings) {
        try {
            _workspace.State.SaveSettings(settings);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            // Restore the controls after the two-way binding finishes writing the rejected value.
            Dispatcher.UIThread.Post(Reload);
            _workspace.SetStatus("设置保存失败，已保留原值。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Error, "设置保存失败", exception.Message);
            return false;
        }

        _workspace.SetStatus("已保存设置。");
        return true;
    }

    [RelayCommand]
    private Task PickSnapshotAsync() => _workspace.RunActionAsync(async () => {
        if (await _workspace.Desktop.FolderAsync("选择快照的保存目录") is { } path) {
            _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = path });
            SnapshotFolder = _workspace.State.SnapshotDirectory;
            _workspace.SetStatus("已保存快照目录。");
        } else
            _workspace.SetStatus("已取消选择目录。");
    });

    [RelayCommand]
    private Task ResetSnapshotAsync() => _workspace.RunActionAsync(() => {
        _workspace.State.SaveSettings(_workspace.State.Settings with { SnapshotDirectory = null });
        SnapshotFolder = _workspace.State.SnapshotDirectory;
        _workspace.SetStatus("已恢复默认快照目录。");
        return Task.CompletedTask;
    });

    [RelayCommand] private Task SourceAsync() => _workspace.OpenAsync("https://github.com/LaoYutang/lytvpk");
}