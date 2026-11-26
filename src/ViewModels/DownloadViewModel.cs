using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class DownloadTaskViewModel(WorkshopItem item) : ObservableObject
{
    internal WorkshopItem Item { get; } = item;
    public string Title => Item.Label;
    public string Status => IsRunning ? "下载中" : "等待中";
    public bool IsRunning => Transfer is not null;
    public bool IsIndeterminate => Transfer?.Total is not > 0;
    public double Percent => Transfer?.Percent ?? 0;
    public string SizeText => Transfer?.SizeText ?? "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Status)), NotifyPropertyChangedFor(nameof(IsRunning)),
        NotifyPropertyChangedFor(nameof(IsIndeterminate)), NotifyPropertyChangedFor(nameof(Percent)), NotifyPropertyChangedFor(nameof(SizeText))]
    public partial TransferProgress? Transfer { get; set; }
}

internal sealed partial class DownloadViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private DownloadTaskViewModel? _current;

    internal DownloadViewModel(WorkspaceViewModel workspace)
    {
        _workspace = workspace;
        History = workspace.State.DownloadHistory;
    }

    [ObservableProperty] public partial ObservableCollection<DownloadTaskViewModel> ActiveTasks { get; private set; } = [];
    [ObservableProperty] public partial bool HasActiveTasks { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty))]
    public partial IReadOnlyList<DownloadRecord> History { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanOpenFolder)), NotifyPropertyChangedFor(nameof(CanOpenWorkshop))]
    public partial DownloadRecord? Selected { get; set; }

    public bool Empty => History.Count == 0;
    public bool CanOpenFolder => Selected is { Path: { } path } && File.Exists(path);
    public bool CanOpenWorkshop => Selected is { } record && WorkshopService.TryParseId(record.Id) == record.Id;

    internal Task DownloadAsync(WorkshopItem item) =>
        _workspace.RunAsync("正在解析可下载的工坊物品…", async token =>
        {
            var root = _workspace.RequireAddons();
            var settings = _workspace.State.Settings;
            var downloads = await WorkshopService.GetDownloadsAsync(settings.ApiLine, item, token);
            if (!await _workspace.Desktop.ConfirmAsync("下载工坊物品",
                    $"将 {downloads.Length} 个工坊物品安装到\n{root}？", "下载"))
            {
                _workspace.SetStatus("已取消下载。");
                return;
            }

            await RunBatchAsync(root, downloads, settings.WorkshopMetaEnabled != false, token);
        });

    private async Task RunBatchAsync(string root, WorkshopItem[] downloads, bool writeMetadata, CancellationToken token)
    {
        var tasks = downloads.Select(item => new DownloadTaskViewModel(item)).ToArray();
        ActiveTasks = new ObservableCollection<DownloadTaskViewModel>(tasks);
        HasActiveTasks = tasks.Length > 0;
        var errors = new List<string>();
        string? historyWarning = null;
        var success = 0;
        try
        {
            foreach (var task in tasks)
            {
                token.ThrowIfCancellationRequested();
                _current = task;
                PublishProgress(task, new(0, null, task.Title));
                try
                {
                    var progress = new Progress<TransferProgress>(transfer => PublishProgress(task, transfer));
                    var path = await WorkshopService.DownloadAsync(root, task.Item, writeMetadata, progress, token);
                    success++;
                    Record(task, "已完成", path, ref historyWarning);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    Record(task, "已取消", null, ref historyWarning);
                    throw;
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                                                   UnauthorizedAccessException or TimeoutException or OperationCanceledException)
                {
                    errors.Add($"{task.Title} · {exception.Message}");
                    Record(task, "失败", null, ref historyWarning);
                }
                finally
                {
                    _current = null;
                    ActiveTasks.Remove(task);
                    HasActiveTasks = ActiveTasks.Count > 0;
                }
            }
        }
        finally
        {
            ActiveTasks.Clear();
            HasActiveTasks = false;
            if (success > 0)
            {
                _workspace.BeginProgress("正在刷新 Mod 列表…");
                await _workspace.Mods.ScanAsync(CancellationToken.None);
            }
        }

        var result = new BatchResult(success, errors).Summary("下载");
        if (historyWarning is not null)
            result += $"\n部分下载记录暂时无法保存到磁盘。{historyWarning}";
        _workspace.SetStatus(result);
        if (errors.Count > 0 || historyWarning is not null)
            await _workspace.Desktop.ShowAsync("下载结果", result);
    }

    private void PublishProgress(DownloadTaskViewModel task, TransferProgress transfer)
    {
        if (!ReferenceEquals(_current, task))
            return;
        task.Transfer = transfer;
        _workspace.ReportTransfer(transfer);
    }

    private void Record(DownloadTaskViewModel task, string status, string? path, ref string? warning)
    {
        try
        {
            _workspace.State.AddDownload(new(task.Item.Id, task.Title, status, path, DateTimeOffset.Now));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            warning = exception.Message;
        }
        finally
        {
            History = _workspace.State.DownloadHistory;
        }
    }

    [RelayCommand]
    private void CancelDownloads()
    {
        if (HasActiveTasks)
            _workspace.CancelCommand.Execute(null);
    }

    [RelayCommand]
    private Task OpenFolderAsync() => Selected is { Path: { } path }
        ? _workspace.OpenAsync(Path.GetDirectoryName(path)!) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenWorkshopAsync() => Selected is { } record && CanOpenWorkshop
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(record.Id)) : Task.CompletedTask;
}
