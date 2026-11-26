using System.Net;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class WorkshopTileViewModel(WorkshopItem item) : ObservableObject
{
    public WorkshopItem Item { get; } = item;
    public bool IsCollection => Item.FileType == 2;
    public bool HasCover => Cover is not null;
    public string Summary
    {
        get
        {
            var counts = new[]
            {
                Item.Subscriptions is { } subscriptions ? $"订阅 {subscriptions:N0}" : null,
                Item.Views is { } views ? $"浏览 {views:N0}" : null
            };
            var summary = string.Join("  ·  ", counts.OfType<string>());
            return summary.Length == 0 ? Item.Caption : summary;
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCover))]
    public partial Bitmap? Cover { get; set; }
}

internal sealed partial class WorkshopViewModel(WorkspaceViewModel workspace) : ObservableObject
{
    private const int PageSize = 50;
    private static readonly string[] SortValues = ["trend", "recent", "top", "relevance"];
    private static readonly string?[] Tags = [null, "Survivors", "Infected", "Campaigns", "Weapons", "Sounds"];
    private int _page = 1;
    private bool _watch;
    private (string Query, string Sort, string Type, string? Tag) _search;
    private CancellationTokenSource? _previewRequest;
    private CancellationTokenSource? _coverRequest;

    [ObservableProperty] public partial string? Query { get; set; }
    [ObservableProperty] public partial int SortIndex { get; set; }
    [ObservableProperty] public partial int TypeIndex { get; set; }
    [ObservableProperty] public partial int CategoryIndex { get; set; }
    [ObservableProperty] public partial string WatchToggle { get; private set; } = "稍后再看";
    [ObservableProperty] public partial string ListTitle { get; private set; } = "搜索结果";
    [ObservableProperty] public partial string ListHint { get; private set; } = "输入关键词搜索，或点击搜索查看热门物品。";
    [ObservableProperty] public partial string PageLabel { get; private set; } = "";
    [ObservableProperty] public partial string WatchAction { get; private set; } = "稍后再看";
    [ObservableProperty] public partial bool CanPrevious { get; private set; }
    [ObservableProperty] public partial bool CanNext { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty))]
    public partial IReadOnlyList<WorkshopTileViewModel> Results { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDetail)), NotifyPropertyChangedFor(nameof(Description)),
        NotifyPropertyChangedFor(nameof(Children)), NotifyPropertyChangedFor(nameof(Requirements)),
        NotifyPropertyChangedFor(nameof(HasChildren)), NotifyPropertyChangedFor(nameof(HasRequirements))]
    public partial WorkshopItem? Detail { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Description))]
    public partial bool IsLoadingDetail { get; private set; }
    public bool Empty => Results.Count == 0;
    public bool HasDetail => Detail is not null;
    public bool HasPreview => Preview is not null;
    public string Description => WebUtility.HtmlDecode(Detail?.Description)
        ?? (IsLoadingDetail ? "正在加载简介…" : "暂无简介");
    public IReadOnlyList<WorkshopItem> Children => Detail?.ChildItems ?? [];
    public IReadOnlyList<WorkshopItem> Requirements => Detail?.RequiredItems ?? [];
    public bool HasChildren => Children.Count > 0;
    public bool HasRequirements => Requirements.Count > 0;

    private string Line => workspace.State.Settings.ApiLine;
    private string CurrentQuery => Query?.Trim() ?? "";

    [RelayCommand]
    private async Task DirectAsync()
    {
        var id = WorkshopService.TryParseId(CurrentQuery);
        if (id is null)
        {
            var input = await workspace.Desktop.EditAsync("ID 直达", "Steam 创意工坊链接或物品 ID", CurrentQuery, "前往");
            if (input is null)
                return;
            id = WorkshopService.TryParseId(input);
            if (id is null)
            {
                await workspace.Desktop.ShowAsync("无效的工坊 ID", "请输入 Steam 创意工坊链接或数字 ID。");
                return;
            }
        }
        await OpenIdAsync(id);
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (WorkshopService.TryParseId(CurrentQuery) is { } id)
        {
            await OpenIdAsync(id);
            return;
        }

        _search = (CurrentQuery, SortValues[Math.Clamp(SortIndex, 0, SortValues.Length - 1)], TypeIndex == 1 ? "1" : "0",
            Tags[Math.Clamp(CategoryIndex, 0, Tags.Length - 1)]);
        await LoadPageAsync(1);
    }

    private Task LoadPageAsync(int page) => workspace.RunAsync("正在读取创意工坊…", async token =>
    {
        var result = await WorkshopService.SearchAsync(Line, page, _search.Query, _search.Sort, _search.Type, _search.Tag, token);
        _watch = false;
        _page = page;
        WatchToggle = "稍后再看";
        ListTitle = "搜索结果";
        SetList(result.Items, "没有找到符合条件的工坊物品。");
        var totalPages = Math.Max(1, (result.Total + (long)PageSize - 1) / PageSize);
        PageLabel = $"第 {page} 页 / 共 {totalPages} 页";
        CanPrevious = page > 1;
        CanNext = page < totalPages;
        workspace.SetStatus($"工坊返回 {result.Total:N0} 个结果。");
    });

    [RelayCommand] private Task PreviousAsync() => LoadPageAsync(_page - 1);
    [RelayCommand] private Task NextAsync() => LoadPageAsync(_page + 1);

    [RelayCommand]
    private async Task ToggleWatchAsync()
    {
        if (_watch)
        {
            await SearchAsync();
            return;
        }

        _watch = true;
        WatchToggle = "返回搜索";
        ListTitle = "稍后再看";
        PageLabel = "";
        CanPrevious = CanNext = false;
        SetList(workspace.State.WatchLater, "没有暂存的工坊物品。");
    }

    private void SetList(IReadOnlyList<WorkshopItem> items, string empty)
    {
        _coverRequest?.Cancel();
        var previous = Results;
        Results = items.Select(item => new WorkshopTileViewModel(item)).ToArray();
        ListHint = empty;
        foreach (var tile in previous)
        {
            var bitmap = tile.Cover;
            tile.Cover = null;
            bitmap?.Dispose();
        }
        if (Results.Count > 0)
            _ = LoadCoversAsync(Results);
    }

    private async Task LoadCoversAsync(IReadOnlyList<WorkshopTileViewModel> tiles)
    {
        using var request = new CancellationTokenSource();
        using var slots = new SemaphoreSlim(5);
        _coverRequest = request;
        try
        {
            await Task.WhenAll(tiles.Where(tile => !string.IsNullOrEmpty(tile.Item.PreviewUrl)).Select(async tile =>
            {
                await slots.WaitAsync(request.Token);
                try
                {
                    var bitmap = await ReadPreviewAsync(tile.Item.PreviewUrl, 480, request.Token);
                    if (request.IsCancellationRequested)
                        bitmap?.Dispose();
                    else
                        tile.Cover = bitmap;
                }
                finally { slots.Release(); }
            }));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_coverRequest, request))
                _coverRequest = null;
        }
    }

    internal Task OpenIdAsync(string id) => OpenDetailAsync(new WorkshopItem { Id = id });

    [RelayCommand]
    private Task OpenDetailAsync(WorkshopItem? item) => item is null ? Task.CompletedTask
        : workspace.RunAsync("正在读取工坊详情…", async token =>
        {
            if (WorkshopService.TryParseId(item.Id) != item.Id)
                throw new InvalidDataException("工坊物品 ID 无效。");
            IsLoadingDetail = true;
            ShowDetail(item);
            try
            {
                var detail = await WorkshopService.DetailAsync(Line, item.Id, token);
                if (!ReferenceEquals(Detail, item))
                    return;

                var merged = detail with
                {
                    DetailDescription = detail.Description ?? item.Description,
                    Title = string.IsNullOrWhiteSpace(detail.Title) ? item.Title : detail.Title,
                    PreviewUrl = string.IsNullOrWhiteSpace(detail.PreviewUrl) ? item.PreviewUrl : detail.PreviewUrl
                };
                ShowDetail(merged);
                workspace.SetStatus($"已加载 {merged.Label}");
            }
            finally
            {
                IsLoadingDetail = false;
            }
        });

    private void ShowDetail(WorkshopItem item)
    {
        var previous = Detail;
        var sameItem = previous?.Id == item.Id;
        Detail = item;
        SyncWatchButton();
        if (sameItem && previous?.PreviewUrl == item.PreviewUrl)
            return;

        _previewRequest?.Cancel();
        if (!sameItem)
            ReplacePreview(null);
        if (item.PreviewUrl is { } url)
            _ = LoadPreviewAsync(url);
    }

    [RelayCommand]
    private void Back()
    {
        Detail = null;
        _previewRequest?.Cancel();
        ReplacePreview(null);
        workspace.SetStatus("已返回工坊结果。");
    }

    private void ReplacePreview(Bitmap? bitmap)
    {
        var previous = Preview;
        Preview = bitmap;
        previous?.Dispose();
    }

    private async Task LoadPreviewAsync(string url)
    {
        using var request = new CancellationTokenSource();
        _previewRequest = request;
        try
        {
            var bitmap = await ReadPreviewAsync(url, 680, request.Token);
            if (request.IsCancellationRequested || Detail?.PreviewUrl != url)
                bitmap?.Dispose();
            else
                ReplacePreview(bitmap);
        }
        finally
        {
            if (ReferenceEquals(_previewRequest, request))
                _previewRequest = null;
        }
    }

    private static async Task<Bitmap?> ReadPreviewAsync(string? url, int width, CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        request.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var bytes = await WorkshopService.PreviewAsync(url, request.Token);
            if (bytes is null || request.IsCancellationRequested)
                return null;
            using var input = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(input, width);
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or
                                           IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private void SyncWatchButton() => WatchAction = workspace.State.WatchLater.Any(item => item.Id == Detail?.Id)
        ? "从稍后再看移除" : "稍后再看";

    [RelayCommand]
    private Task SaveWatchAsync() => Detail is not { } item ? Task.CompletedTask
        : workspace.RunAsync("正在保存…", _ =>
        {
            var list = workspace.State.WatchLater.ToList();
            var removed = list.RemoveAll(other => other.Id == item.Id);
            if (removed == 0)
                list.Insert(0, new WorkshopItem
                {
                    Id = item.Id, Title = item.Title, FileType = item.FileType, PreviewUrl = item.PreviewUrl,
                    Views = item.Views, Subscriptions = item.Subscriptions, DetailDescription = item.Description
                });
            workspace.State.SaveWatchLater(list);
            SyncWatchButton();
            if (_watch)
                SetList(list, "没有暂存的工坊物品。");
            workspace.SetStatus(removed == 0 ? "已加入稍后再看。" : "已移除稍后再看。");
            return Task.CompletedTask;
        });

    [RelayCommand]
    private Task DownloadAsync() => Detail is { } item ? workspace.Downloads.DownloadAsync(item) : Task.CompletedTask;

    [RelayCommand] private Task OpenHomeAsync() => workspace.OpenAsync(WorkshopService.BrowserHome);
    [RelayCommand] private Task OpenItemAsync() => Detail is { } item
        ? workspace.OpenAsync(WorkshopService.BrowserUrl(item.Id)) : Task.CompletedTask;
}
