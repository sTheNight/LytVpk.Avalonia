using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;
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
    Task ShowProblemModScanAsync(ProblemModScanViewModel scanner);
    Task ShowModUpdatesAsync(ModUpdatesViewModel updates);
    Task<bool> ConfirmAsync(string title, string message, string action);
    Task<string?> EditAsync(string title, string label, string value, string action, bool multiline = false);
    Task<ServerInput?> EditServerAsync(SavedServer? existing, bool direct);
    Task<string?> ReadClipboardAsync();
    Task WriteClipboardAsync(string text);
    void ShowNotification(DesktopNotificationType type, string title, string message);
    Task OpenExternalAsync(string target);
}

internal sealed record ServerInput(string Name, string Address, int Weight);

internal sealed partial class WorkspaceViewModel : ObservableObject {
    internal const string ModLibraryKey = "mod-library";

    private string _idleStatus;

    internal TaskCoordinator Tasks { get; } = new();
    public ObservableCollection<ActiveTaskItem> ActiveTasks => Tasks.ActiveTasks;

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

    internal bool HasBlockingTasks => Tasks.HasBlockingTasks;

    private readonly ObservableObject[] _pages;

    internal WorkspaceViewModel(StateStore state, IDesktopDialogs desktop) {
        State = state;
        Desktop = desktop;
        WorkshopService.ConfigureNetwork(state.Settings);
        TranslationService.ConfigureNetwork(state.Settings);
        _idleStatus = state.ReadWarning ?? "就绪";
        Status = _idleStatus.Replace('\n', ' ');
        Message = _idleStatus;
        Addons = ModLibrary.NormalizeFolder(state.Settings.LastActiveDirectory)
            ?? ModLibrary.NormalizeFolder(state.Settings.DefaultDirectory);

        Tasks.StateChanged += SyncTaskState;
        Tasks.RejectedMessage += OnTaskRejected;
        Tasks.TaskCancelled += OnTaskCancelled;
        Tasks.TaskFailed += HandleErrorAsync;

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

    private async Task EnsureWorkshopLoadedAsync() {
        // Let direct navigation open its item first before triggering the default search.
        await Task.Yield();
        if (ReferenceEquals(CurrentPage, Workshop))
            await Workshop.EnsureInitialResultsAsync();
    }

    internal async Task InitializeAsync(string[] args) {
        if (Addons is not null)
            await Mods.RequestRescanAsync("正在扫描 Mod…");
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
        await Mods.ScanCoreAsync(token);
    }

    internal void SetStatus(string message) {
        _idleStatus = message;
        if (!Busy) {
            Status = message.Replace('\n', ' ');
            Message = message;
        }
    }

    internal Task<TaskRunStatus> RunTaskAsync(TaskOptions options, Func<CancellationToken, Task> operation) =>
        Tasks.RunAsync(options, operation);

    internal Task<TaskRunStatus> RunTaskAsync(TaskOptions options, Func<ActiveTaskItem, CancellationToken, Task> operation) =>
        Tasks.RunAsync(options, operation);

    internal async Task RunActionAsync(Func<Task> action, string? errorNotificationTitle = null) {
        try {
            await action();
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            await HandleErrorAsync(exception, errorNotificationTitle);
        }
    }

    internal void CancelNonBlockingTasks() => Tasks.CancelNonBlockingTasks();

    [RelayCommand]
    private void Cancel() => Tasks.CancelPrimary();

    private void SyncTaskState() {
        Busy = Tasks.Busy;
        HasMultipleTasks = Tasks.HasMultipleTasks;
        IsModLibraryBusy = Tasks.IsModLibraryBusy;
        IsWorkshopBusy = Tasks.IsWorkshopBusy;
        IsServersBusy = Tasks.IsServersBusy;
        IsDownloadsBusy = Tasks.IsDownloadsBusy;
        IsIndeterminate = Tasks.IsIndeterminate;
        Progress = Tasks.Progress;
        CancelPrimaryTip = Tasks.CancelPrimaryTip;

        var display = Tasks.PrimaryStatusText ?? _idleStatus;
        Status = display.Replace('\n', ' ');
        Message = display;
    }

    private void OnTaskRejected(string message) {
        if (!Busy)
            SetStatus(message);
        else
            Desktop.ShowNotification(DesktopNotificationType.Information, "任务进行中", message);
    }

    private void OnTaskCancelled(ActiveTaskItem task) {
        SetStatus("任务已取消。");
        Desktop.ShowNotification(DesktopNotificationType.Information, "任务已取消", $"已停止「{task.ScopeLabel}」任务。");
    }

    private async Task HandleErrorAsync(Exception exception, string? errorNotificationTitle) {
        var details = exception is OperationCanceledException ? "请求超时，请稍后重试。" : exception.Message;
        SetStatus(details);
        if (errorNotificationTitle is not null)
            Desktop.ShowNotification(DesktopNotificationType.Error, errorNotificationTitle, details);
        else
            await Desktop.ShowAsync("操作未完成", details);
    }

    [RelayCommand]
    private Task LaunchGameAsync() => OpenAsync("steam://run/550");

    internal async Task OpenAsync(string target) {
        try {
            await Desktop.OpenExternalAsync(target);
            SetStatus("已发送打开请求。");
        } catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException or ArgumentException) {
            Desktop.ShowNotification(DesktopNotificationType.Error, "无法打开目标", exception.Message);
        }
    }
}
