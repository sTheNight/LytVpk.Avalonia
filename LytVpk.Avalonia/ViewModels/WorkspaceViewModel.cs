using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace LytVpk.Avalonia.ViewModels;

internal enum DesktopNotificationType { Information, Success, Warning, Error }

internal enum TaskScope { None, ModLibrary, Workshop, Servers, Downloads }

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
    Task OpenExternalAsync(string target);
}

internal sealed record ServerInput(string Name, string Address, int Weight);

internal sealed partial class ActiveTaskItem(TaskScope scope, string message) : ObservableObject {
    public TaskScope Scope { get; } = scope;
    public CancellationTokenSource Cancellation { get; } = new();
    public bool Superseded { get; set; }

    [ObservableProperty] public partial string Message { get; set; } = message;
    [ObservableProperty] public partial bool IsIndeterminate { get; set; } = true;
    [ObservableProperty] public partial double Progress { get; set; }

    public string ScopeLabel => Scope switch {
        TaskScope.ModLibrary => "Mod 管理",
        TaskScope.Workshop => "创意工坊",
        TaskScope.Servers => "服务器",
        TaskScope.Downloads => "下载队列",
        _ => "后台任务"
    };

    [RelayCommand]
    private void Cancel() => Cancellation.Cancel();
}

internal sealed partial class WorkspaceViewModel : ObservableObject {
    private ActiveTaskItem? _primaryTask;

    public ObservableCollection<ActiveTaskItem> ActiveTasks { get; } = [];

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
    [ObservableProperty] public partial bool HasMultipleTasks { get; private set; }
    [ObservableProperty] public partial string CancelPrimaryTip { get; private set; } = "取消任务";
    [ObservableProperty] public partial bool IsModLibraryBusy { get; private set; }
    [ObservableProperty] public partial bool IsWorkshopBusy { get; private set; }
    [ObservableProperty] public partial bool IsServersBusy { get; private set; }
    [ObservableProperty] public partial bool IsDownloadsBusy { get; private set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; private set; }
    [ObservableProperty] public partial double Progress { get; private set; }
    [ObservableProperty] public partial int SelectedPage { get; set; } = 0;
    [ObservableProperty] public partial ObservableObject CurrentPage { get; private set; }

    internal bool HasBlockingTasks => IsModLibraryBusy || IsDownloadsBusy;

    private readonly ObservableObject[] _pages;

    internal WorkspaceViewModel(StateStore state, IDesktopDialogs desktop) {
        State = state;
        Desktop = desktop;
        WorkshopService.ConfigureNetwork(state.Settings);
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
            await RunAsync(TaskScope.ModLibrary, "正在扫描 Mod…", Mods.ScanAsync);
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

    internal void ReportTransfer(TransferProgress transfer) => ReportTransfer(TaskScope.Downloads, transfer);

    internal void ReportTransfer(TaskScope scope, TransferProgress transfer) {
        if (FindTask(scope) is not { } task)
            return;
        task.IsIndeterminate = transfer.Total is not > 0;
        task.Progress = transfer.Percent;
        task.Message = transfer.Text;
        if (ReferenceEquals(_primaryTask, task))
            SyncProgressFromPrimary();
    }

    internal void BeginProgress(string message) {
        IsIndeterminate = true;
        Progress = 0;
        SetStatus(message);
    }

    internal void BeginProgress(TaskScope scope, string message) {
        if (FindTask(scope) is { } task) {
            task.IsIndeterminate = true;
            task.Progress = 0;
            task.Message = message;
            if (ReferenceEquals(_primaryTask, task))
                SyncProgressFromPrimary();
        } else {
            BeginProgress(message);
        }
    }

    internal Task RunAsync(string message, Func<CancellationToken, Task> operation, string? errorNotificationTitle = null) =>
        RunAsync(TaskScope.None, message, operation, errorNotificationTitle);

    internal async Task RunAsync(TaskScope scope, string message, Func<CancellationToken, Task> operation,
        string? errorNotificationTitle = null, bool replacePrevious = false) {
        if (scope == TaskScope.None) {
            try {
                await operation(CancellationToken.None);
            } catch (Exception exception) when (IsHandledException(exception)) {
                await HandleErrorAsync(exception, errorNotificationTitle);
            }
            return;
        }

        if (FindTask(scope) is { } existing) {
            if (!replacePrevious) {
                SetStatus(ScopeBusyMessage(scope));
                return;
            }
            existing.Superseded = true;
            existing.Cancellation.Cancel();
            ActiveTasks.Remove(existing);
        }

        var task = new ActiveTaskItem(scope, message);
        ActiveTasks.Add(task);
        _primaryTask = task;
        RefreshTaskStates();
        SyncProgressFromPrimary();

        try {
            await operation(task.Cancellation.Token);
        } catch (OperationCanceledException) when (task.Cancellation.IsCancellationRequested) {
            if (!task.Superseded) {
                SetStatus("任务已取消。");
                Desktop.ShowNotification(DesktopNotificationType.Information, "任务已取消", $"已停止「{task.ScopeLabel}」任务。");
            }
        } catch (Exception exception) when (IsHandledException(exception)) {
            if (!task.Superseded)
                await HandleErrorAsync(exception, errorNotificationTitle);
        } finally {
            ActiveTasks.Remove(task);
            task.Cancellation.Dispose();
            if (ReferenceEquals(_primaryTask, task))
                _primaryTask = ActiveTasks.LastOrDefault();
            RefreshTaskStates();
            if (_primaryTask is not null)
                SyncProgressFromPrimary();
        }
    }

    internal void CancelScope(TaskScope scope) => FindTask(scope)?.Cancellation.Cancel();

    internal void CancelReadOnlyTasks() {
        foreach (var task in ActiveTasks.Where(item => item.Scope is TaskScope.Workshop or TaskScope.Servers).ToArray()) {
            task.Superseded = true;
            task.Cancellation.Cancel();
        }
    }

    [RelayCommand]
    private void Cancel() => _primaryTask?.Cancellation.Cancel();

    private ActiveTaskItem? FindTask(TaskScope scope) => ActiveTasks.LastOrDefault(item => item.Scope == scope);

    private void RefreshTaskStates() {
        Busy = ActiveTasks.Count > 0;
        HasMultipleTasks = ActiveTasks.Count > 1;
        IsModLibraryBusy = ActiveTasks.Any(item => item.Scope == TaskScope.ModLibrary);
        IsWorkshopBusy = ActiveTasks.Any(item => item.Scope == TaskScope.Workshop);
        IsServersBusy = ActiveTasks.Any(item => item.Scope == TaskScope.Servers);
        IsDownloadsBusy = ActiveTasks.Any(item => item.Scope == TaskScope.Downloads);
        CancelPrimaryTip = _primaryTask is { } primary ? $"取消「{primary.ScopeLabel}」任务" : "取消任务";
    }

    private void SyncProgressFromPrimary() {
        if (_primaryTask is not { } task)
            return;
        IsIndeterminate = task.IsIndeterminate;
        Progress = task.Progress;
        var suffix = ActiveTasks.Count > 1 ? $"（另有 {ActiveTasks.Count - 1} 个后台任务）" : "";
        SetStatus(task.Message + suffix);
    }

    private async Task HandleErrorAsync(Exception exception, string? errorNotificationTitle) {
        var details = exception is OperationCanceledException ? "请求超时，请稍后重试。" : exception.Message;
        SetStatus(details);
        if (errorNotificationTitle is not null)
            Desktop.ShowNotification(DesktopNotificationType.Error, errorNotificationTitle, details);
        else
            await Desktop.ShowAsync("操作未完成", details);
    }

    private static string ScopeBusyMessage(TaskScope scope) => scope switch {
        TaskScope.ModLibrary => "当前有 Mod 操作正在运行。",
        TaskScope.Workshop => "创意工坊正在加载。",
        TaskScope.Servers => "当前有服务器查询正在运行。",
        TaskScope.Downloads => "当前有下载或解析任务正在运行。",
        _ => "当前任务仍在运行。"
    };

    private static bool IsHandledException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or FormatException or InvalidOperationException or System.Text.Json.JsonException or
            TimeoutException or OperationCanceledException or System.Net.Sockets.SocketException or Win32Exception or
            ArgumentException or System.Security.SecurityException;

    [RelayCommand]
    private Task LaunchGameAsync() => OpenAsync("steam://run/550");

    internal async Task OpenAsync(string target) {
        try {
            await Desktop.OpenExternalAsync(target);
            if (!Busy)
                SetStatus("已发送打开请求。");
        } catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or ArgumentException) {
            Desktop.ShowNotification(DesktopNotificationType.Error, "无法打开目标", exception.Message);
        }
    }
}