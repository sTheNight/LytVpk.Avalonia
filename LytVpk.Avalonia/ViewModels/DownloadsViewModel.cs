using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class DownloadTaskViewModel(WorkshopItem item, string root, bool writeMetadata) : ObservableObject {
    private CancellationTokenSource? _cancellation;
    internal WorkshopItem Item { get; } = item;
    internal string Root { get; } = root;
    internal bool WriteMetadata { get; } = writeMetadata;
    public string Title => Item.Label;
    public string? PreviewUrl => Item.PreviewUrl;
    public string Status => IsRunning ? "下载中" : "等待中";
    public bool IsRunning => Transfer is not null;
    public bool IsIndeterminate => Transfer?.Total is not > 0;
    public double Percent => Transfer?.Percent ?? 0;
    public string SizeText => Transfer?.SizeText ?? "";

    internal void BindCancellation(CancellationTokenSource? cancellation) => _cancellation = cancellation;
    internal void Cancel() => _cancellation?.Cancel();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status)), NotifyPropertyChangedFor(nameof(IsRunning)),
        NotifyPropertyChangedFor(nameof(IsIndeterminate)), NotifyPropertyChangedFor(nameof(Percent)), NotifyPropertyChangedFor(nameof(SizeText))]
    public partial TransferProgress? Transfer { get; set; }
}

internal sealed partial class DownloadsViewModel : ObservableObject {
    internal const string DownloadQueueKey = "downloads-queue";
    private const string WorkshopLinkParseKey = "downloads-link-parse";
    private const string WorkshopResolveKey = "downloads-resolve";

    private readonly WorkspaceViewModel _workspace;
    private DownloadTaskViewModel? _current;
    private bool _isDrainingQueue;

    internal Func<string, WorkshopItem, bool, IProgress<TransferProgress>, CancellationToken, Task<string>> DownloadHandler { get; set; } =
        WorkshopService.DownloadAsync;
    internal Task? ActiveDrainTask { get; private set; }

    internal DownloadsViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
        History = workspace.State.DownloadHistory;
        SelectedTasks.CollectionChanged += (_, _) => RefreshSelectedTasks();
    }

    public ObservableCollection<DownloadTaskViewModel> SelectedTasks { get; } = [];
    [ObservableProperty] public partial ObservableCollection<DownloadTaskViewModel> ActiveTasks { get; private set; } = [];
    [ObservableProperty] public partial bool HasActiveTasks { get; private set; }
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

    internal async Task EnqueueConfirmedAsync(string root, WorkshopItem[] downloads, bool writeMetadata) {
        var existingIds = ActiveTasks.Select(task => task.Item.Id).ToHashSet(StringComparer.Ordinal);
        var pending = downloads.Where(item => !existingIds.Contains(item.Id)).ToArray();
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
        foreach (var item in pending) {
            if (ActiveTasks.Any(task => task.Item.Id == item.Id))
                continue;
            ActiveTasks.Add(new DownloadTaskViewModel(item, root, writeMetadata));
            added++;
        }

        if (added == 0)
            return;

        HasActiveTasks = ActiveTasks.Count > 0;
        if (_isDrainingQueue) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "已加入下载队列",
                $"新增 {added:N0} 项，当前队列共 {ActiveTasks.Count:N0} 项。");
            return;
        }

        SelectedTabIndex = 1;
        StartDraining();
    }

    private void StartDraining() {
        _isDrainingQueue = true;
        ActiveDrainTask = DrainQueueAsync();
    }

    private async Task DrainQueueAsync() {
        var errors = new List<string>();
        string? historyWarning = null;
        var success = 0;
        var cancelledAll = false;

        try {
            await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Downloads, "准备下载…", Key: DownloadQueueKey,
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
                async (bgTask, token) => {
                    while (true) {
                        if (token.IsCancellationRequested) {
                            cancelledAll = true;
                            break;
                        }
                        if (ActiveTasks.Count == 0)
                            break;

                        var task = ActiveTasks[0];
                        _current = task;
                        PublishProgress(bgTask, task, new(0, null, task.Title));
                        using var taskCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                        task.BindCancellation(taskCancellation);
                        try {
                            var progress = new Progress<TransferProgress>(transfer => PublishProgress(bgTask, task, transfer));
                            var path = await DownloadHandler(task.Root, task.Item, task.WriteMetadata, progress, taskCancellation.Token);
                            success++;
                            Record(task, "已完成", path, ref historyWarning);
                        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                            Record(task, "已取消", null, ref historyWarning);
                            cancelledAll = true;
                            break;
                        } catch (OperationCanceledException) when (taskCancellation.IsCancellationRequested) {
                            Record(task, "已取消", null, ref historyWarning);
                        } catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                                                             UnauthorizedAccessException or TimeoutException or OperationCanceledException) {
                            errors.Add($"{task.Title} · {exception.Message}");
                            Record(task, "失败", null, ref historyWarning);
                        } finally {
                            task.BindCancellation(null);
                            _current = null;
                            ActiveTasks.Remove(task);
                            HasActiveTasks = ActiveTasks.Count > 0;
                        }
                    }

                    if (cancelledAll) {
                        while (ActiveTasks.Count > 0) {
                            var remaining = ActiveTasks[0];
                            ActiveTasks.RemoveAt(0);
                            Record(remaining, "已取消", null, ref historyWarning);
                        }
                        HasActiveTasks = false;
                    }
                });
        } finally {
            _isDrainingQueue = false;
            if (ActiveTasks.Count > 0 && !cancelledAll)
                StartDraining();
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
        } else {
            _workspace.SetStatus("下载任务已取消。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Information, "下载已取消", "所有下载任务已取消。");
        }
    }

    private void PublishProgress(ActiveTaskItem bgTask, DownloadTaskViewModel task, TransferProgress transfer) {
        if (!ReferenceEquals(_current, task))
            return;
        task.Transfer = transfer;
        bgTask.Report(transfer);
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

    private void RefreshSelectedTasks() {
        HasSelectedTasks = SelectedTasks.Count > 0;
        CancelSelectedLabel = $"取消已选（{SelectedTasks.Count}）";
    }

    [RelayCommand]
    private void CancelSelectedDownloads() {
        var selected = SelectedTasks.ToArray();
        if (selected.Length == 0)
            return;

        string? warning = null;
        foreach (var task in selected) {
            SelectedTasks.Remove(task);
            if (ReferenceEquals(_current, task)) {
                task.Cancel();
            } else if (ActiveTasks.Remove(task)) {
                Record(task, "已取消", null, ref warning);
            }
        }
        HasActiveTasks = ActiveTasks.Count > 0;
        _workspace.SetStatus($"已取消 {selected.Length} 项下载任务。");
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
