using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.ComponentModel;

namespace LytVpk.Avalonia.ViewModels;

internal enum DesktopNotificationType { Information, Success, Warning, Error }

internal interface IDesktopDialogs {
    Task<string?> FolderAsync(string title);
    Task<string[]> OpenAsync(string title, string[] patterns, bool multiple = false);
    Task<string?> SaveAsync(string title, string name, string extension);
    Task ShowAsync(string title, string message);
    Task ShowModDetailsAsync(ModDetailsViewModel details);
    Task ShowConflictsAsync(ConflictResultsViewModel conflicts);
    Task<bool> ConfirmAsync(string title, string message, string action);
    Task<string?> EditAsync(string title, string label, string value, string action, bool multiline = false);
    Task<ServerInput?> EditServerAsync(SavedServer? existing, bool direct);
    Task<string?> ReadClipboardAsync();
    Task WriteClipboardAsync(string text);
    void ShowNotification(DesktopNotificationType type, string title, string message);
    void OpenExternal(string target);
}

internal sealed record ServerInput(string Name, string Address, int Weight);

internal sealed partial class WorkspaceViewModel : ObservableObject {
    private CancellationTokenSource? _operation;

    internal StateStore State { get; }
    internal IDesktopDialogs Desktop { get; }
    internal ModsViewModel Mods { get; }
    internal WorkshopViewModel Workshop { get; }
    internal DownloadsViewModel Downloads { get; }
    internal ServersViewModel Servers { get; }
    internal ToolsViewModel Tools { get; }
    internal SettingsViewModel Settings { get; }

    [ObservableProperty] public partial string? Addons { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; }
    [ObservableProperty] public partial string Message { get; private set; }
    [ObservableProperty] public partial bool Busy { get; private set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; private set; }
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial int SelectedPage { get; set; } = 0;
    [ObservableProperty] public partial ObservableObject CurrentPage { get; private set; }

    private readonly ObservableObject[] _pages;

    internal WorkspaceViewModel(StateStore state, IDesktopDialogs desktop) {
        State = state;
        Desktop = desktop;
        Status = Message = state.ReadWarning ?? "就绪";
        Addons = ModLibrary.NormalizeFolder(state.Settings.LastActiveDirectory)
            ?? ModLibrary.NormalizeFolder(state.Settings.DefaultDirectory);
        Mods = new(this);
        Workshop = new(this);
        Downloads = new(this);
        Servers = new(this);
        Tools = new(this);
        Settings = new(this);
        _pages = [Mods, Workshop, Downloads, Servers, Tools, Settings];
        CurrentPage = Mods;
    }

    partial void OnSelectedPageChanged(int value) {
        if (value >= 0 && value < _pages.Length)
            CurrentPage = _pages[value];
    }

    partial void OnCurrentPageChanged(ObservableObject value) {
        if (ReferenceEquals(value, Workshop))
            _ = EnsureWorkshopLoadedAsync();
    }

    partial void OnBusyChanged(bool value) {
        if (!value && ReferenceEquals(CurrentPage, Workshop))
            _ = EnsureWorkshopLoadedAsync();
    }

    private async Task EnsureWorkshopLoadedAsync() {
        // Let direct navigation open its item and the current operation finish releasing its slot first.
        await Task.Yield();
        if (ReferenceEquals(CurrentPage, Workshop))
            await Workshop.EnsureInitialResultsAsync();
    }

    internal async Task InitializeAsync(string[] args) {
        if (Addons is not null)
            await RunAsync("正在扫描 Mod…", Mods.ScanAsync);
        if (State.ReadWarning is { } warning)
            SetStatus(warning);

        foreach (var argument in args) {
            if (!Uri.TryCreate(argument, UriKind.Absolute, out var uri) || uri.Scheme != "lytvpk")
                continue;
            if (uri.Host.Equals("workshop", StringComparison.OrdinalIgnoreCase) && WorkshopService.TryParseId(argument) is { } id) {
                SelectedPage = 1;
                await Workshop.OpenIdAsync(id);
            } else if (uri.Host.Equals("favoriteServer", StringComparison.OrdinalIgnoreCase)) {
                var parts = uri.AbsolutePath.Trim('/').Split('/');
                if (parts is [var name, var address]) {
                    SelectedPage = 3;
                    await Servers.AddProtocolAsync(Uri.UnescapeDataString(name), Uri.UnescapeDataString(address));
                }
            }
        }
    }

    internal string RequireAddons() => Addons ?? throw new InvalidOperationException("请先在 Mod 管理中选择 addons 文件夹。");

    internal async Task SetAddonsAsync(string path, CancellationToken token) {
        var normalized = ModLibrary.NormalizeFolder(path) ?? throw new DirectoryNotFoundException("无法访问 addons 文件夹。");
        Files.CheckDirectory(normalized);
        var saved = (State.Settings.SavedDirectories ?? []).Where(entry => !Files.PathComparer.Equals(entry.Path, normalized)).ToList();
        saved.Insert(0, new(normalized, DateTimeOffset.UtcNow.ToString("O")));
        State.SaveSettings(State.Settings with { LastActiveDirectory = normalized, SavedDirectories = saved });
        Addons = normalized;
        Mods.UpdateDirectory();
        await Mods.ScanAsync(token);
    }

    internal void SetStatus(string message) {
        Status = message.Replace('\n', ' ');
        Message = message;
    }

    internal void ReportTransfer(TransferProgress transfer) {
        if (_operation is null)
            return;
        IsIndeterminate = transfer.Total is not > 0;
        Progress = transfer.Percent;
        SetStatus(transfer.Text);
    }

    internal void BeginProgress(string message) {
        IsIndeterminate = true;
        Progress = 0;
        SetStatus(message);
    }

    internal async Task RunAsync(string message, Func<CancellationToken, Task> operation, string? errorNotificationTitle = null) {
        if (_operation is not null) {
            SetStatus("当前任务仍在运行。");
            return;
        }

        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        Busy = true;
        BeginProgress(message);
        try {
            await operation(cancel.Token);
        } catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
            SetStatus("任务已取消。");
            Desktop.ShowNotification(DesktopNotificationType.Information, "任务已取消", "当前任务已停止。");
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or HttpRequestException or
              InvalidDataException or FormatException or InvalidOperationException or System.Text.Json.JsonException or
              TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException or Win32Exception or
              ArgumentException or System.Security.SecurityException) {
            var details = exception is OperationCanceledException ? "请求超时，请稍后重试。" : exception.Message;
            SetStatus(details);
            if (errorNotificationTitle is not null)
                Desktop.ShowNotification(DesktopNotificationType.Error, errorNotificationTitle, details);
            else
                await Desktop.ShowAsync("操作未完成", details);
        } finally {
            Busy = false;
            _operation = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    [RelayCommand]
    private Task LaunchGameAsync() => OpenAsync("steam://run/550");

    internal Task OpenAsync(string target) {
        try {
            Desktop.OpenExternal(target);
            if (!Busy)
                SetStatus("已发送打开请求。");
        } catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or ArgumentException) {
            Desktop.ShowNotification(DesktopNotificationType.Error, "无法打开目标", exception.Message);
        }
        return Task.CompletedTask;
    }
}