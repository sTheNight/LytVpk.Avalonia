using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;

namespace LytVpk.Avalonia.ViewModels;

internal enum DownloadTaskState {
    Waiting,
    Downloading,
    DownloadingCover,
    Failed
}

internal sealed partial class DownloadTaskViewModel(
    WorkshopItem item,
    string root,
    bool writeMetadata,
    string? overwriteTargetPath = null) : ObservableObject {
    private readonly Lock _cancelLock = new();
    private CancellationTokenSource? _cancellation;

    internal WorkshopItem Item { get; } = item;
    internal string Root { get; } = root;
    internal bool WriteMetadata { get; } = writeMetadata;
    internal string? OverwriteTargetPath { get; } = overwriteTargetPath;
    internal bool IsUpdate => !string.IsNullOrWhiteSpace(OverwriteTargetPath);

    public string Title => IsUpdate ? $"[更新] {Item.Label}" : Item.Label;
    public string? PreviewUrl => Item.BestCoverUrl;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(IsRunning), nameof(IsFailed), nameof(ShowProgress))]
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
        DownloadTaskState.Failed => "失败",
        _ => "等待中"
    };

    public bool IsRunning => State is DownloadTaskState.Downloading or DownloadTaskState.DownloadingCover;
    public bool ShowProgress => State == DownloadTaskState.Downloading && Transfer is not null;
    public bool IsFailed => State == DownloadTaskState.Failed;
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
        ErrorMessage = null;
        Transfer = null;
        CoverStatusText = "";
        State = DownloadTaskState.Waiting;
    }

    internal void Cancel() {
        lock (_cancelLock)
            _cancellation?.Cancel();
    }
}

internal sealed partial class DownloadsViewModel : ObservableObject {
    internal const string DownloadQueueKey = "downloads-queue";
    private const string WorkshopLinkParseKey = "downloads-link-parse";
    private const string WorkshopResolveKey = "downloads-resolve";

    private readonly WorkspaceViewModel _workspace;
    private readonly SemaphoreSlim _queueSignal = new(0);
    private readonly Lock _queueLock = new();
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
        EnsureDraining();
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
        lock (_queueLock) {
            foreach (var item in pending) {
                if (ActiveTasks.Any(task => !task.IsFailed && !task.IsUpdate && task.Item.Id == item.Id))
                    continue;
                ActiveTasks.Add(new DownloadTaskViewModel(item, root, writeMetadata));
                added++;
            }
        }

        if (added == 0)
            return;

        RefreshQueueState();
        if (_isDrainingQueue) {
            _queueSignal.Release();
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "已加入下载队列",
                $"新增 {added:N0} 项，当前队列共 {ActiveTasks.Count:N0} 项。");
            return;
        }

        SelectedTabIndex = 1;
        EnsureDraining();
    }

    private void EnsureDraining() {
        if (_isDrainingQueue) {
            _queueSignal.Release();
            return;
        }
        _isDrainingQueue = true;
        ActiveDrainTask = DrainQueueAsync();
    }

    private async Task DrainQueueAsync() {
        var outcomeLock = new Lock();
        var errors = new List<string>();
        string? historyWarning = null;
        var success = 0;
        var cancelledAll = false;
        var inFlight = new Dictionary<Task, DownloadTaskViewModel>();
        Task? waitSignal = null;

        try {
            await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Downloads, "准备下载…", Key: DownloadQueueKey,
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
                async (bgTask, token) => {
                    while (true) {
                        if (token.IsCancellationRequested) {
                            cancelledAll = true;
                            foreach (var running in inFlight.Values.ToArray())
                                running.Cancel();
                            DownloadTaskViewModel[] waitingItems;
                            lock (_queueLock) {
                                waitingItems = ActiveTasks.Where(t => t.State == DownloadTaskState.Waiting).ToArray();
                                foreach (var waiting in waitingItems)
                                    ActiveTasks.Remove(waiting);
                            }
                            foreach (var waiting in waitingItems) {
                                lock (outcomeLock)
                                    Record(waiting, "已取消", null, ref historyWarning);
                            }
                            RefreshQueueState();
                            if (inFlight.Count == 0)
                                break;
                        } else {
                            var limit = MaxConcurrentDownloads;
                            while (inFlight.Count < limit) {
                                DownloadTaskViewModel? next;
                                lock (_queueLock)
                                    next = ActiveTasks.FirstOrDefault(t => t.State == DownloadTaskState.Waiting);
                                if (next is null)
                                    break;
                                next.State = DownloadTaskState.Downloading;
                                RefreshQueueState();
                                var worker = RunSingleTaskAsync(bgTask, next, token, result => {
                                    lock (outcomeLock) {
                                        if (result.Succeeded)
                                            success++;
                                        if (result.Error is not null)
                                            errors.Add($"{next.Title} · {result.Error}");
                                        if (result.RecordStatus is not null)
                                            Record(next, result.RecordStatus, result.SavedPath, ref historyWarning);
                                    }
                                });
                                inFlight[worker] = next;
                            }
                        }

                        if (inFlight.Count == 0)
                            break;

                        UpdateAggregatedProgress(bgTask);
                        waitSignal ??= _queueSignal.WaitAsync(CancellationToken.None);
                        var completed = await Task.WhenAny(inFlight.Keys.Append(waitSignal));
                        if (completed == waitSignal) {
                            waitSignal = null;
                        } else {
                            inFlight.Remove(completed);
                            await completed;
                            RefreshQueueState();
                        }
                    }
                });
        } finally {
            _isDrainingQueue = false;
            RefreshQueueState();
            bool hasMore;
            lock (_queueLock)
                hasMore = ActiveTasks.Any(t => t.State == DownloadTaskState.Waiting);
            if (!cancelledAll && hasMore)
                EnsureDraining();
        }

        if (success > 0)
            await _workspace.Mods.RequestRescanAsync("正在刷新 Mod 列表…");

        if (errors.Count > 0 || historyWarning is not null) {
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

    private sealed record SingleTaskOutcome(bool Succeeded, string? Error, string? RecordStatus, string? SavedPath);

    private async Task RunSingleTaskAsync(
        ActiveTaskItem bgTask,
        DownloadTaskViewModel task,
        CancellationToken groupToken,
        Action<SingleTaskOutcome> onCompleted) {
        using var taskCancellation = CancellationTokenSource.CreateLinkedTokenSource(groupToken);
        task.BindCancellation(taskCancellation);
        var keepInQueue = false;
        try {
            var progress = new Progress<TransferProgress>(transfer => {
                task.Transfer = transfer;
                UpdateAggregatedProgress(bgTask);
            });
            var savedPath = await DownloadHandler(task.Root, task.Item, task.WriteMetadata,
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
            onCompleted(new(true, null, "已完成", savedPath));
        } catch (OperationCanceledException) when (groupToken.IsCancellationRequested || taskCancellation.IsCancellationRequested) {
            onCompleted(new(false, null, "已取消", null));
        } catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                                             UnauthorizedAccessException or TimeoutException or OperationCanceledException) {
            task.State = DownloadTaskState.Failed;
            task.ErrorMessage = exception.Message;
            keepInQueue = true;
            onCompleted(new(false, exception.Message, "失败", null));
        } finally {
            task.BindCancellation(null);
            if (!keepInQueue) {
                lock (_queueLock) {
                    ActiveTasks.Remove(task);
                    SelectedTasks.Remove(task);
                }
            }
            RefreshQueueState();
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
            HasActiveTasks = ActiveTasks.Any(t => !t.IsFailed);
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
    private void RetryTask(DownloadTaskViewModel? task) {
        if (task is null || !task.IsFailed)
            return;
        task.PrepareForQueue();
        RefreshQueueState();
        EnsureDraining();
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
        EnsureDraining();
    }

    [RelayCommand]
    private void ClearFailedTasks() {
        lock (_queueLock) {
            foreach (var failed in ActiveTasks.Where(t => t.IsFailed).ToArray()) {
                ActiveTasks.Remove(failed);
                SelectedTasks.Remove(failed);
            }
        }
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
        if (removed && !task.IsFailed) {
            string? warning = null;
            Record(task, "已取消", null, ref warning);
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
                if (removed && !task.IsFailed)
                    Record(task, "已取消", null, ref warning);
            }
        }
        RefreshQueueState();
        _workspace.SetStatus($"已移除 {selected.Length} 项下载任务。");
    }

    [RelayCommand]
    private void CancelDownloads() {
        if (HasActiveTasks)
            _workspace.Tasks.CancelByKey(DownloadQueueKey);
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
