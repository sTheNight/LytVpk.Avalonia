using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;

namespace LytVpk.Avalonia.ViewModels;

internal enum DownloadTaskState {
    Waiting,
    Downloading,
    DownloadingCover,
    Paused,
    Failed
}

internal sealed partial class DownloadTaskViewModel(
    WorkshopItem item,
    string root,
    bool writeMetadata,
    string? overwriteTargetPath = null) : ObservableObject {
    private readonly Lock _cancelLock = new();
    private CancellationTokenSource? _cancellation;
    private bool _pauseRequested;

    internal WorkshopItem Item { get; } = item;
    internal string Root { get; } = root;
    internal bool WriteMetadata { get; } = writeMetadata;
    internal string? OverwriteTargetPath { get; } = overwriteTargetPath;
    internal bool IsUpdate => !string.IsNullOrWhiteSpace(OverwriteTargetPath);
    internal bool PauseRequested {
        get { lock (_cancelLock) return _pauseRequested; }
    }

    public string Title => IsUpdate ? $"[更新] {Item.Label}" : Item.Label;
    public string? PreviewUrl => Item.BestCoverUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsRunning), nameof(IsPaused), nameof(IsFailed), nameof(ShowProgress),
        nameof(CanPause), nameof(CanResume))]
    public partial DownloadTaskState State { get; set; } = DownloadTaskState.Waiting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate), nameof(Percent), nameof(SizeText), nameof(ShowProgress))]
    public partial TransferProgress? Transfer { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasErrorMessage))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCoverStatus))]
    public partial string CoverStatusText { get; set; } = "";

    public string Status => State switch {
        DownloadTaskState.Downloading => "下载中",
        DownloadTaskState.DownloadingCover => "下载封面中",
        DownloadTaskState.Paused => "已暂停",
        DownloadTaskState.Failed => "失败",
        _ => "等待中"
    };

    public bool IsRunning => State is DownloadTaskState.Downloading or DownloadTaskState.DownloadingCover;
    public bool ShowProgress => State is DownloadTaskState.Downloading or DownloadTaskState.Paused && Transfer is not null;
    public bool IsPaused => State == DownloadTaskState.Paused;
    public bool IsFailed => State == DownloadTaskState.Failed;
    public bool CanPause => State is DownloadTaskState.Waiting or DownloadTaskState.Downloading or DownloadTaskState.DownloadingCover;
    public bool CanResume => State == DownloadTaskState.Paused;
    public bool IsIndeterminate => Transfer?.Total is not > 0;
    public double Percent => Transfer?.Percent ?? 0;
    public string SizeText => Transfer?.SizeText ?? "";
    public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasCoverStatus => !string.IsNullOrEmpty(CoverStatusText);

    internal void BindCancellation(CancellationTokenSource? cancellation) {
        lock (_cancelLock)
            _cancellation = cancellation;
    }

    internal void PrepareForQueue() {
        lock (_cancelLock)
            _pauseRequested = false;
        ErrorMessage = null;
        CoverStatusText = "";
        State = DownloadTaskState.Waiting;
    }

    internal void RequestPause() {
        lock (_cancelLock) {
            if (State is DownloadTaskState.Waiting or DownloadTaskState.Downloading or DownloadTaskState.DownloadingCover) {
                _pauseRequested = true;
                if (State == DownloadTaskState.Waiting)
                    State = DownloadTaskState.Paused;
                _cancellation?.Cancel();
            }
        }
    }

    internal void Cancel() {
        lock (_cancelLock) {
            _pauseRequested = false;
            _cancellation?.Cancel();
        }
    }
}

internal sealed partial class DownloadsViewModel : ObservableObject {
    internal const string DownloadQueueKey = "downloads-queue";
    private const string WorkshopLinkParseKey = "downloads-link-parse";
    private const string WorkshopResolveKey = "downloads-resolve";

    private readonly WorkspaceViewModel _workspace;
    private readonly Lock _queueLock = new();
    private readonly HashSet<DownloadTaskViewModel> _inFlight = [];
    private ActiveTaskItem? _activeShellTask;
    private TaskCompletionSource? _drainCompletion;
    private int _drainSuccessCount;
    private readonly List<string> _drainErrors = [];
    private string? _drainHistoryWarning;
    private bool _drainCancelledAll;
    private bool _isDrainingQueue;

    internal Func<string, WorkshopItem, bool, string?, IProgress<TransferProgress>, CancellationToken, Task<string>> DownloadHandler { get; set; } =
        (root, item, writeMeta, overwritePath, progress, token) =>
            WorkshopService.DownloadAsync(root, item, writeMeta, progress, token, overwritePath);

    internal Func<string, string?, CancellationToken, Task<string?>> CoverDownloadHandler { get; set; } =
        WorkshopService.DownloadCoverAsync;

    internal Task? ActiveDrainTask { get; private set; }
    internal int MaxConcurrentDownloads => Math.Clamp(_workspace.State.Settings.MaxConcurrentDownloads ?? 3, 1, 6);

    internal DownloadsViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
        History = workspace.State.DownloadHistory;
        SelectedTasks.CollectionChanged += (_, _) => RefreshSelectionState();
    }

    public ObservableCollection<DownloadTaskViewModel> ActiveTasks { get; } = [];
    public ObservableCollection<DownloadTaskViewModel> SelectedTasks { get; } = [];

    [ObservableProperty] public partial bool HasAnyTasks { get; private set; }
    [ObservableProperty] public partial bool HasActiveTasks { get; private set; }
    [ObservableProperty] public partial bool HasPausedTasks { get; private set; }
    [ObservableProperty] public partial bool HasFailedTasks { get; private set; }
    [ObservableProperty] public partial bool HasSelectedTasks { get; private set; }
    [ObservableProperty] public partial string CancelSelectedLabel { get; private set; } = "取消已选（0）";

    [ObservableProperty] public partial int SelectedTabIndex { get; set; }
    [ObservableProperty] public partial string? WorkshopInput { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasParsedGroups)), NotifyPropertyChangedFor(nameof(ParseSummary)),
        NotifyPropertyChangedFor(nameof(HasParsedFiles))]
    public partial IReadOnlyList<WorkshopDownloadGroup> ParsedGroups { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectedFiles)), NotifyPropertyChangedFor(nameof(HasSelectedFiles))]
    public partial WorkshopDownloadGroup? SelectedGroup { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty))]
    public partial IReadOnlyList<DownloadRecord> History { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanOpenFolder)), NotifyPropertyChangedFor(nameof(CanOpenWorkshop))]
    public partial DownloadRecord? Selected { get; set; }

    public bool Empty => History.Count == 0;
    public bool CanOpenFolder => Selected is { Path: { } path } && File.Exists(path);
    public bool CanOpenWorkshop => Selected is { } record && WorkshopService.TryParseId(record.Id) == record.Id;
    public bool HasParsedGroups => ParsedGroups.Count > 0;
    public bool HasParsedFiles => ParsedGroups.Any(group => group.Files.Length > 0);
    public IReadOnlyList<WorkshopItem> SelectedFiles => SelectedGroup?.Files ?? [];
    public bool HasSelectedFiles => SelectedFiles.Count > 0;
    public string ParseSummary => $"已解析 {ParsedGroups.Count:N0} 组 · {AllParsedFiles().Count():N0} 个可下载文件";

    private IEnumerable<WorkshopItem> AllParsedFiles() =>
        ParsedGroups.SelectMany(group => group.Files).DistinctBy(item => item.Id);

    partial void OnWorkshopInputChanged(string? value) {
        SelectedGroup = null;
        ParsedGroups = [];
    }

    [RelayCommand]
    private Task PasteWorkshopLinksAsync() => _workspace.RunActionAsync(async () => {
        var text = await _workspace.Desktop.ReadClipboardAsync();
        if (!string.IsNullOrWhiteSpace(text))
            WorkshopInput = text;
        _workspace.SetStatus(string.IsNullOrWhiteSpace(text) ? "剪贴板中没有文本。" : "已粘贴工坊链接。");
    });

    [RelayCommand]
    private Task ParseWorkshopLinksAsync() => _workspace.RunTaskAsync(
        new TaskOptions(TaskKind.Downloads, "正在解析工坊链接…", Key: WorkshopLinkParseKey,
            Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false, ErrorNotificationTitle: "解析工坊链接失败"),
        async token => {
            var input = WorkshopInput ?? "";
            var ids = input.Split(['\r', '\n', '\t', ' ', ',', '，', ';', '；'],
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(WorkshopService.TryParseId).ToArray();
            if (ids.Length == 0 || ids.Any(id => id is null))
                throw new InvalidDataException("请输入有效的 Steam 创意工坊链接或数字 ID。多个物品可以分行输入。");

            var sources = ids.OfType<string>().Distinct(StringComparer.Ordinal)
                .Select(id => new WorkshopItem { Id = id }).ToArray();
            var groups = await WorkshopService.ResolveDownloadsAsync(_workspace.State.Settings.ApiLine, sources, token);
            token.ThrowIfCancellationRequested();
            if (input != WorkshopInput) {
                _workspace.SetStatus("输入已修改，请重新解析。");
                return;
            }

            ParsedGroups = groups;
            SelectedGroup = groups.FirstOrDefault(group => group.Files.Length > 0) ?? groups.FirstOrDefault();
            _workspace.SetStatus(ParseSummary);
            if (groups.Any(group => group.Files.Length == 0)) {
                _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning,
                    HasParsedFiles ? "部分物品无法直接下载" : "没有可直接下载的文件",
                    "可以在 Steam 中查看并订阅这些物品。");
            }
        });

    [RelayCommand]
    private Task OpenParsedWorkshopAsync() => (SelectedGroup?.Source.Id ?? WorkshopService.TryParseId(WorkshopInput)) is { } id
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(id)) : _workspace.OpenAsync(WorkshopService.BrowserHome);

    [RelayCommand] private Task DownloadAllAsync() => DownloadResolvedAsync(AllParsedFiles().ToArray());
    [RelayCommand] private Task DownloadGroupAsync() => DownloadResolvedAsync(SelectedGroup?.Files ?? []);
    [RelayCommand] private Task DownloadFileAsync(WorkshopItem? item) => item is null ? Task.CompletedTask : DownloadResolvedAsync([item]);
    [RelayCommand] private Task CopyAllLinksAsync() => CopyLinksAsync(AllParsedFiles());
    [RelayCommand] private Task CopyFileLinkAsync(WorkshopItem? item) => item is null ? Task.CompletedTask : CopyLinksAsync([item]);

    private Task CopyLinksAsync(IEnumerable<WorkshopItem> items) => _workspace.RunActionAsync(async () => {
        var links = items.Select(item => item.FileUrl).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (links.Length == 0)
            return;
        await _workspace.Desktop.WriteClipboardAsync(string.Join(Environment.NewLine, links));
        var summary = $"已复制 {links.Length:N0} 条下载链接。";
        _workspace.SetStatus(summary);
        _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已复制下载链接", $"共 {links.Length:N0} 条。");
    }, errorNotificationTitle: "复制下载链接失败");

    internal async Task DownloadAsync(WorkshopItem item) {
        string? root = null;
        WorkshopItem[]? downloads = null;
        var writeMetadata = _workspace.State.Settings.WorkshopMetaEnabled != false;

        var status = await _workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Downloads, "正在解析可下载的工坊物品…", Key: WorkshopResolveKey,
                Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false),
            async token => {
                root = _workspace.RequireAddons();
                downloads = await WorkshopService.GetDownloadsAsync(_workspace.State.Settings.ApiLine, item, token);
            });

        if (status == TaskRunStatus.Completed && root is not null && downloads is not null)
            await EnqueueConfirmedAsync(root, downloads, writeMetadata);
    }

    private Task DownloadResolvedAsync(WorkshopItem[] downloads) => downloads.Length == 0 ? Task.CompletedTask
        : _workspace.RunActionAsync(() => EnqueueConfirmedAsync(_workspace.RequireAddons(), downloads,
            _workspace.State.Settings.WorkshopMetaEnabled != false));

    internal Task<int> EnqueueModUpdatesAsync(IReadOnlyList<ModUpdateEntry> updates) {
        var root = _workspace.RequireAddons();
        var writeMetadata = _workspace.State.Settings.WorkshopMetaEnabled != false;
        var added = 0;

        lock (_queueLock) {
            foreach (var entry in updates) {
                if (!entry.CanDownload)
                    continue;
                if (ActiveTasks.Any(t => !t.IsFailed && t.Item.Id == entry.Remote.Id &&
                                         Files.PathComparer.Equals(t.OverwriteTargetPath, entry.Mod.Path)))
                    continue;
                ActiveTasks.Add(new DownloadTaskViewModel(entry.Remote, root, writeMetadata, entry.Mod.Path));
                added++;
            }
        }

        if (added == 0)
            return Task.FromResult(0);

        SelectedTabIndex = 1;
        RefreshQueueState();
        DispatchQueue();
        _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "已加入更新队列",
            $"新增 {added:N0} 项 Mod 更新任务。");
        return Task.FromResult(added);
    }

    internal async Task EnqueueConfirmedAsync(string root, WorkshopItem[] downloads, bool writeMetadata) {
        WorkshopItem[] pending;
        lock (_queueLock) {
            var existingIds = ActiveTasks.Where(task => !task.IsFailed && !task.IsUpdate)
                .Select(task => task.Item.Id).ToHashSet(StringComparer.Ordinal);
            pending = downloads.Where(item => !existingIds.Contains(item.Id)).ToArray();
        }
        if (pending.Length == 0) {
            _workspace.SetStatus("所选物品已在下载队列中。");
            return;
        }

        if (!await _workspace.Desktop.ConfirmAsync("下载工坊物品",
                $"将 {pending.Length} 个工坊物品加入下载队列并安装到\n{root}？", "下载")) {
            _workspace.SetStatus("已取消下载。");
            return;
        }

        var added = 0;
        var alreadyRunning = false;
        lock (_queueLock) {
            alreadyRunning = _isDrainingQueue;
            foreach (var item in pending) {
                if (ActiveTasks.Any(task => !task.IsFailed && !task.IsUpdate && task.Item.Id == item.Id))
                    continue;
                ActiveTasks.Add(new DownloadTaskViewModel(item, root, writeMetadata));
                added++;
            }
        }

        if (added == 0)
            return;

        if (!alreadyRunning)
            SelectedTabIndex = 1;

        RefreshQueueState();
        DispatchQueue();

        if (alreadyRunning) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "已加入下载队列",
                $"新增 {added:N0} 项，当前队列共 {ActiveTasks.Count:N0} 项。");
        }
    }

    private void DispatchQueue() {
        var shouldStartShell = false;
        lock (_queueLock) {
            if (_isDrainingQueue) {
                if (_activeShellTask is { } shell && !shell.IsCancellationRequested)
                    StartAvailableWorkersLocked(shell, shell.Token);
                return;
            }
            if (!ActiveTasks.Any(t => t.State == DownloadTaskState.Waiting))
                return;
            _isDrainingQueue = true;
            _drainSuccessCount = 0;
            _drainErrors.Clear();
            _drainHistoryWarning = null;
            _drainCancelledAll = false;
            _drainCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            shouldStartShell = true;
        }

        if (shouldStartShell)
            ActiveDrainTask = RunDrainShellAsync();
    }

    private void StartAvailableWorkersLocked(ActiveTaskItem bgTask, CancellationToken groupToken) {
        var limit = MaxConcurrentDownloads;
        while (_inFlight.Count < limit) {
            var next = ActiveTasks.FirstOrDefault(t => t.State == DownloadTaskState.Waiting);
            if (next is null)
                break;
            next.State = DownloadTaskState.Downloading;
            _inFlight.Add(next);
            _ = RunWorkerAsync(bgTask, next, groupToken);
        }
        UpdateAggregatedProgress(bgTask);
    }

    private async Task RunDrainShellAsync() {
        TaskCompletionSource completion;
        lock (_queueLock)
            completion = _drainCompletion!;

        int success;
        string[] errors;
        string? historyWarning;
        bool cancelledAll;

        try {
            await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Downloads, "准备下载…", Key: DownloadQueueKey,
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
                async (bgTask, token) => {
                    using var reg = token.Register(() => RunOnUi(() => OnGroupCancelled(bgTask)));
                    lock (_queueLock) {
                        _activeShellTask = bgTask;
                        StartAvailableWorkersLocked(bgTask, token);
                        if (_inFlight.Count == 0)
                            completion.TrySetResult();
                    }
                    RefreshQueueState();
                    await completion.Task;
                });
        } finally {
            bool hasMore;
            lock (_queueLock) {
                _activeShellTask = null;
                _isDrainingQueue = false;
                success = _drainSuccessCount;
                errors = _drainErrors.ToArray();
                historyWarning = _drainHistoryWarning;
                cancelledAll = _drainCancelledAll;
                hasMore = !cancelledAll && ActiveTasks.Any(t => t.State == DownloadTaskState.Waiting);
            }
            RefreshQueueState();
            if (hasMore)
                DispatchQueue();
        }

        if (success > 0)
            await _workspace.Mods.RequestRescanAsync("正在刷新 Mod 列表…");

        if (errors.Length > 0 || historyWarning is not null) {
            var result = new BatchResult(success, errors).Summary("下载");
            if (historyWarning is not null)
                result += $"\n部分下载记录暂时无法保存到磁盘。{historyWarning}";
            _workspace.SetStatus(result);
            await _workspace.Desktop.ShowAsync("下载结果", result);
        } else if (success > 0) {
            var result = new BatchResult(success, errors).Summary("下载");
            _workspace.SetStatus(result);
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "下载完成", $"已安装 {success:N0} 个工坊物品到 addons。");
        } else if (cancelledAll) {
            _workspace.SetStatus("下载任务已取消。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "下载已取消", "所有下载任务已取消。");
        }
    }

    private static void RunOnUi(Action action) {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private void OnGroupCancelled(ActiveTaskItem bgTask) {
        DownloadTaskViewModel[] runningItems;
        DownloadTaskViewModel[] waitingItems;
        lock (_queueLock) {
            _drainCancelledAll = true;
            runningItems = _inFlight.ToArray();
            waitingItems = ActiveTasks.Where(t => t.State == DownloadTaskState.Waiting).ToArray();
            foreach (var waiting in waitingItems)
                ActiveTasks.Remove(waiting);
        }

        foreach (var running in runningItems)
            running.Cancel();

        foreach (var waiting in waitingItems) {
            WorkshopService.DeletePartialDownload(waiting.Root, waiting.Item, waiting.OverwriteTargetPath);
            lock (_queueLock)
                Record(waiting, "已取消", null, ref _drainHistoryWarning);
        }

        RefreshQueueState();
        lock (_queueLock) {
            if (_inFlight.Count == 0)
                _drainCompletion?.TrySetResult();
        }
    }

    private async Task RunWorkerAsync(ActiveTaskItem bgTask, DownloadTaskViewModel task, CancellationToken groupToken) {
        using var taskCancellation = CancellationTokenSource.CreateLinkedTokenSource(groupToken);
        task.BindCancellation(taskCancellation);
        var keepInQueue = false;
        bool succeeded = false;
        string? error = null;
        string? recordStatus = null;
        string? savedPath = null;

        try {
            var progress = new Progress<TransferProgress>(transfer => {
                task.Transfer = transfer;
                UpdateAggregatedProgress(bgTask);
            });
            savedPath = await DownloadHandler(task.Root, task.Item, task.WriteMetadata,
                task.OverwriteTargetPath, progress, taskCancellation.Token);

            if (task.WriteMetadata && !string.IsNullOrWhiteSpace(task.Item.BestCoverUrl)) {
                task.State = DownloadTaskState.DownloadingCover;
                task.CoverStatusText = "正在下载封面…";
                UpdateAggregatedProgress(bgTask);
                try {
                    var coverPath = await CoverDownloadHandler(savedPath, task.Item.BestCoverUrl, taskCancellation.Token);
                    task.CoverStatusText = coverPath is not null ? "封面已保存" : "";
                } catch (OperationCanceledException) when (taskCancellation.IsCancellationRequested && !groupToken.IsCancellationRequested) {
                    task.CoverStatusText = "封面下载已跳过";
                } catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                                                     UnauthorizedAccessException or TimeoutException or TaskCanceledException) {
                    task.CoverStatusText = "封面下载失败";
                }
            }

            task.ErrorMessage = null;
            succeeded = true;
            recordStatus = "已完成";
        } catch (OperationCanceledException) when (groupToken.IsCancellationRequested) {
            WorkshopService.DeletePartialDownload(task.Root, task.Item, task.OverwriteTargetPath);
            recordStatus = "已取消";
        } catch (OperationCanceledException) when (task.PauseRequested) {
            task.State = DownloadTaskState.Paused;
            keepInQueue = true;
        } catch (OperationCanceledException) when (taskCancellation.IsCancellationRequested) {
            WorkshopService.DeletePartialDownload(task.Root, task.Item, task.OverwriteTargetPath);
            recordStatus = "已取消";
        } catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                                             UnauthorizedAccessException or TimeoutException or OperationCanceledException) {
            task.State = DownloadTaskState.Failed;
            task.ErrorMessage = exception.Message;
            error = exception.Message;
            keepInQueue = true;
            recordStatus = "失败";
        } finally {
            task.BindCancellation(null);
            TaskCompletionSource? completionToSignal = null;
            lock (_queueLock) {
                if (!keepInQueue) {
                    ActiveTasks.Remove(task);
                    SelectedTasks.Remove(task);
                }
                _inFlight.Remove(task);

                if (succeeded)
                    _drainSuccessCount++;
                if (error is not null)
                    _drainErrors.Add($"{task.Title} · {error}");
                if (recordStatus is not null)
                    Record(task, recordStatus, savedPath, ref _drainHistoryWarning);

                if (!groupToken.IsCancellationRequested && !_drainCancelledAll)
                    StartAvailableWorkersLocked(bgTask, groupToken);

                if (_inFlight.Count == 0 && (groupToken.IsCancellationRequested || _drainCancelledAll ||
                                             !ActiveTasks.Any(t => t.State == DownloadTaskState.Waiting))) {
                    completionToSignal = _drainCompletion;
                }
            }

            RefreshQueueState();
            completionToSignal?.TrySetResult();
        }
    }

    private void UpdateAggregatedProgress(ActiveTaskItem bgTask) {
        DownloadTaskViewModel[] running;
        lock (_queueLock)
            running = ActiveTasks.Where(t => t.IsRunning).ToArray();
        if (running.Length == 0)
            return;

        var lead = running.FirstOrDefault(t => t.Transfer is not null) ?? running[0];
        if (lead.Transfer is { } transfer) {
            var title = running.Length > 1 ? $"正在并行下载 {running.Length} 项 · {lead.Title}" : lead.Title;
            bgTask.Report(transfer with { Title = title });
        } else if (lead.State == DownloadTaskState.DownloadingCover) {
            bgTask.SetMessage($"正在下载封面 · {lead.Title}");
        } else {
            bgTask.SetMessage(running.Length > 1 ? $"正在并行下载 {running.Length} 项…" : lead.Title);
        }
    }

    private void Record(DownloadTaskViewModel task, string status, string? path, ref string? warning) {
        try {
            _workspace.State.AddDownload(new(task.Item.Id, task.Title, status, path, DateTimeOffset.Now) {
                PreviewUrl = task.PreviewUrl
            });
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) {
            warning = exception.Message;
        } finally {
            History = _workspace.State.DownloadHistory;
        }
    }

    private void RefreshQueueState() {
        lock (_queueLock) {
            HasAnyTasks = ActiveTasks.Count > 0;
            HasActiveTasks = ActiveTasks.Any(t => t.CanPause);
            HasPausedTasks = ActiveTasks.Any(t => t.IsPaused);
            HasFailedTasks = ActiveTasks.Any(t => t.IsFailed);
            foreach (var stale in SelectedTasks.Where(s => !ActiveTasks.Contains(s)).ToArray())
                SelectedTasks.Remove(stale);
        }
        RefreshSelectionState();
    }

    private void RefreshSelectionState() {
        HasSelectedTasks = SelectedTasks.Count > 0;
        CancelSelectedLabel = $"取消已选（{SelectedTasks.Count}）";
    }

    [RelayCommand]
    private void PauseTask(DownloadTaskViewModel? task) {
        if (task is null || !task.CanPause)
            return;
        task.RequestPause();
        RefreshQueueState();
    }

    [RelayCommand]
    private void ResumeTask(DownloadTaskViewModel? task) {
        if (task is null || !task.CanResume)
            return;
        task.PrepareForQueue();
        RefreshQueueState();
        DispatchQueue();
    }

    [RelayCommand]
    private void PauseAll() {
        DownloadTaskViewModel[] targets;
        lock (_queueLock)
            targets = ActiveTasks.Where(t => t.CanPause).ToArray();
        foreach (var task in targets)
            task.RequestPause();
        RefreshQueueState();
    }

    [RelayCommand]
    private void ResumeAll() {
        DownloadTaskViewModel[] targets;
        lock (_queueLock)
            targets = ActiveTasks.Where(t => t.IsPaused).ToArray();
        if (targets.Length == 0)
            return;
        foreach (var task in targets)
            task.PrepareForQueue();
        RefreshQueueState();
        DispatchQueue();
    }

    [RelayCommand]
    private void RetryTask(DownloadTaskViewModel? task) {
        if (task is null || !task.IsFailed)
            return;
        task.PrepareForQueue();
        RefreshQueueState();
        DispatchQueue();
    }

    [RelayCommand]
    private void RetryAllFailed() {
        DownloadTaskViewModel[] targets;
        lock (_queueLock)
            targets = ActiveTasks.Where(t => t.IsFailed).ToArray();
        if (targets.Length == 0)
            return;
        foreach (var task in targets)
            task.PrepareForQueue();
        RefreshQueueState();
        DispatchQueue();
    }

    [RelayCommand]
    private void ClearFailedTasks() {
        DownloadTaskViewModel[] targets;
        lock (_queueLock) {
            targets = ActiveTasks.Where(t => t.IsFailed).ToArray();
            foreach (var failed in targets) {
                ActiveTasks.Remove(failed);
                SelectedTasks.Remove(failed);
            }
        }
        foreach (var failed in targets)
            WorkshopService.DeletePartialDownload(failed.Root, failed.Item, failed.OverwriteTargetPath);
        RefreshQueueState();
    }

    [RelayCommand]
    private void CancelTask(DownloadTaskViewModel? task) {
        if (task is null)
            return;
        if (task.IsRunning) {
            task.Cancel();
            return;
        }
        bool removed;
        lock (_queueLock) {
            removed = ActiveTasks.Remove(task);
            SelectedTasks.Remove(task);
        }
        if (removed) {
            WorkshopService.DeletePartialDownload(task.Root, task.Item, task.OverwriteTargetPath);
            if (!task.IsFailed) {
                string? warning = null;
                Record(task, "已取消", null, ref warning);
            }
        }
        RefreshQueueState();
    }

    [RelayCommand]
    private void CancelSelectedDownloads() {
        var selected = SelectedTasks.ToArray();
        if (selected.Length == 0)
            return;

        string? warning = null;
        foreach (var task in selected) {
            SelectedTasks.Remove(task);
            if (task.IsRunning) {
                task.Cancel();
            } else {
                bool removed;
                lock (_queueLock)
                    removed = ActiveTasks.Remove(task);
                if (removed) {
                    WorkshopService.DeletePartialDownload(task.Root, task.Item, task.OverwriteTargetPath);
                    if (!task.IsFailed)
                        Record(task, "已取消", null, ref warning);
                }
            }
        }
        RefreshQueueState();
        _workspace.SetStatus($"已移除 {selected.Length} 项下载任务。");
    }

    [RelayCommand]
    private void CancelDownloads() {
        DownloadTaskViewModel[] paused;
        lock (_queueLock) {
            paused = ActiveTasks.Where(t => t.IsPaused).ToArray();
            foreach (var item in paused) {
                ActiveTasks.Remove(item);
                SelectedTasks.Remove(item);
            }
        }
        string? warning = null;
        foreach (var item in paused) {
            WorkshopService.DeletePartialDownload(item.Root, item.Item, item.OverwriteTargetPath);
            Record(item, "已取消", null, ref warning);
        }
        if (HasActiveTasks)
            _workspace.Tasks.CancelByKey(DownloadQueueKey);
        RefreshQueueState();
    }

    [RelayCommand]
    private Task OpenFolderAsync() => Selected is { Path: { } path }
        ? _workspace.OpenAsync(Path.GetDirectoryName(path)!) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenWorkshopAsync() => Selected is { } record && CanOpenWorkshop
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(record.Id)) : Task.CompletedTask;

    [RelayCommand]
    private async Task ClearDownloadHistory() {
        if (await _workspace.Desktop.ConfirmAsync("清除下载历史", "你确定要清除下载历史吗", "确定")) {
            _workspace.State.ClearDownloadHistory();
            History = _workspace.State.DownloadHistory;
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "下载历史", "成功清除下载历史记录。");
        }
    }
}
