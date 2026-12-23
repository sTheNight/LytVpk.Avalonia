using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed record SelectOption(string Label, string Value);

internal sealed partial class WorkshopTileViewModel(WorkshopItem item) : ObservableObject {
    public WorkshopItem Item { get; } = item;
    private readonly string[] _categories = WorkshopCategories.FromTags(item.Tags);
    public bool HasCategories => _categories.Length > 0;
    public string CategoryLabel => _categories.Length > 2
        ? $"{_categories[0]} +{_categories.Length - 1}" : string.Join(" · ", _categories);
    public string CategoryTip => string.Join("、", _categories);

    public bool HasCover => Cover is not null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasCover))]
    public partial Bitmap? Cover { get; set; }
    [ObservableProperty]
    public partial string? Author { get; set; } = WorkshopService.TryGetCachedCreatorName(item.Creator) ?? item.Author;
}

internal sealed partial class WorkshopViewModel(WorkspaceViewModel workspace) : ObservableObject {
    private const int PageSize = 50;
    private const string WatchListHint = "在物品详情页点击「稍后再看」，就能在这里找到它。";
    private static readonly IReadOnlyList<SelectOption> SortList = [
        new("热门趋势", "trend"),
        new("最近更新", "recent"),
        new("评分最高", "top"),
        new("订阅最多", "subs"),
        new("相关性", "relevance")
    ];
    private static readonly IReadOnlyList<SelectOption> TypeList = [
        new("物品", "0"),
        new("合集", "1")
    ];
    private int _page = 1;
    private bool _hasRequestedResults;
    private bool _updatingCategory;
    private (string Query, string Sort, string Type, string? Tag) _search;
    private CancellationTokenSource? _previewRequest;
    private CancellationTokenSource? _coverRequest;
    private CancellationTokenSource? _authorRequest;
    private CancellationTokenSource? _listAuthorRequest;

    public IReadOnlyList<SelectOption> SortOptions => SortList;
    public IReadOnlyList<SelectOption> TypeOptions => TypeList;
    public IReadOnlyList<WorkshopCategoryGroup> CategoryGroups => WorkshopCategories.Groups;
    [ObservableProperty] public partial string? Query { get; set; }
    [ObservableProperty] public partial SelectOption? SelectedSort { get; set; } = SortList[0];
    [ObservableProperty] public partial SelectOption? SelectedType { get; set; } = TypeList[0];
    [ObservableProperty] public partial WorkshopCategoryGroup? SelectedCategory { get; set; } = WorkshopCategories.Groups[0];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSubCategories))]
    public partial IReadOnlyList<WorkshopTagOption> SubCategories { get; private set; } = [];
    [ObservableProperty] public partial WorkshopTagOption? SelectedSubCategory { get; set; }
    public bool HasSubCategories => SubCategories.Count > 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WatchToggle), nameof(PageTitle), nameof(EmptyTitle))]
    public partial bool IsWatchList { get; private set; }
    public string PageTitle => IsWatchList ? "稍后再看" : "创意工坊";
    public string EmptyTitle => IsWatchList ? "还没有暂存的物品" : "暂无搜索结果";
    public string WatchToggle => IsWatchList ? "返回搜索" : "稍后再看";
    [ObservableProperty] public partial string ListHint { get; private set; } = "输入关键词搜索，或点击搜索查看热门物品。";
    [ObservableProperty] public partial string PageLabel { get; private set; } = "";
    [ObservableProperty] public partial string WatchAction { get; private set; } = "稍后再看";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPages))] public partial bool CanPrevious { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPages))] public partial bool CanNext { get; private set; }
    public bool HasPages => CanPrevious || CanNext;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty))]
    public partial IReadOnlyList<WorkshopTileViewModel> Results { get; private set; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDetail)), NotifyPropertyChangedFor(nameof(Description)),
        NotifyPropertyChangedFor(nameof(Children)), NotifyPropertyChangedFor(nameof(Requirements)),
        NotifyPropertyChangedFor(nameof(HasChildren)), NotifyPropertyChangedFor(nameof(HasRequirements))]
    public partial WorkshopItem? Detail { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDetailCategories))]
    public partial string[] DetailCategories { get; private set; } = [];
    public bool HasDetailCategories => DetailCategories.Length > 0;

    partial void OnDetailChanged(WorkshopItem? value) => DetailCategories = WorkshopCategories.FromTags(value?.Tags);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Description))]
    public partial bool IsLoadingDetail { get; private set; }
    [ObservableProperty] public partial bool HasCreator { get; private set; }
    public bool Empty => Results.Count == 0;
    public bool HasDetail => Detail is not null;
    public bool HasPreview => Preview is not null;
    public string Description => Detail?.Description
        ?? (IsLoadingDetail ? "正在加载简介…" : "暂无简介");
    public IReadOnlyList<WorkshopItem> Children => Detail?.ChildItems ?? [];
    public IReadOnlyList<WorkshopItem> Requirements => Detail?.RequiredItems ?? [];
    public bool HasChildren => Children.Count > 0;
    public bool HasRequirements => Requirements.Count > 0;
    public WorkspaceViewModel Workspace => workspace;

    private string Line => workspace.State.Settings.ApiLine;
    private string CurrentQuery => Query?.Trim() ?? "";

    internal Task EnsureInitialResultsAsync() => _hasRequestedResults || IsWatchList || HasDetail || workspace.IsWorkshopBusy
        ? Task.CompletedTask : SearchResultsAsync();

    [RelayCommand]
    private async Task DirectAsync() {
        var id = WorkshopService.TryParseId(CurrentQuery);
        if (id is null) {
            var input = await workspace.Desktop.EditAsync("ID 直达", "Steam 创意工坊链接或物品 ID", CurrentQuery, "前往");
            if (input is null)
                return;
            id = WorkshopService.TryParseId(input);
            if (id is null) {
                await workspace.Desktop.ShowAsync("无效的工坊 ID", "请输入 Steam 创意工坊链接或数字 ID。");
                return;
            }
        }
        await OpenIdAsync(id);
    }

    [RelayCommand]
    private Task SearchAsync() => SearchResultsAsync();

    partial void OnSelectedSortChanged(SelectOption? value) => ApplyFilter(value is not null);
    partial void OnSelectedTypeChanged(SelectOption? value) => ApplyFilter(value is not null);
    partial void OnSelectedCategoryChanged(WorkshopCategoryGroup? value) {
        var group = value ?? CategoryGroups[0];
        _updatingCategory = true;
        try {
            SubCategories = group.Items;
            SelectedSubCategory = group.Items.Count > 0 ? group.Items[0] : null;
        } finally {
            _updatingCategory = false;
        }
        ApplyFilter(value is not null);
    }

    partial void OnSelectedSubCategoryChanged(WorkshopTagOption? value) {
        if (!_updatingCategory)
            ApplyFilter(value is not null);
    }

    private void ApplyFilter(bool hasSelection) {
        if (hasSelection && !IsWatchList && !HasDetail)
            _ = SearchResultsAsync();
    }

    private string? SelectedTag => SelectedSubCategory?.Tag;

    private Task SearchResultsAsync() => LoadPageAsync(1, (
        CurrentQuery,
        SelectedSort?.Value ?? SortList[0].Value,
        SelectedType?.Value ?? TypeList[0].Value,
        SelectedTag));

    private Task LoadPageAsync(int page, (string Query, string Sort, string Type, string? Tag)? request = null) =>
        workspace.RunAsync(TaskScope.Workshop, "正在读取创意工坊…", async token => {
            _hasRequestedResults = true;
            var search = request ?? _search;
            var result = await WorkshopService.SearchAsync(Line, page, search.Query, search.Sort, search.Type, search.Tag, token);
            token.ThrowIfCancellationRequested();
            _search = search;
            IsWatchList = false;
            _page = page;
            SetList(result.Items, "试试其他关键词或放宽筛选条件。");
            var totalPages = Math.Max(1, (result.Total + (long)PageSize - 1) / PageSize);
            PageLabel = $"第 {page} 页 / 共 {totalPages} 页";
            CanPrevious = page > 1;
            CanNext = page < totalPages;
            if (!token.IsCancellationRequested)
                workspace.SetStatus($"工坊返回 {result.Total:N0} 个结果。");
        }, replacePrevious: true);

    [RelayCommand] private Task PreviousAsync() => LoadPageAsync(_page - 1);
    [RelayCommand] private Task NextAsync() => LoadPageAsync(_page + 1);

    [RelayCommand]
    private async Task ToggleWatchAsync() {
        if (IsWatchList) {
            IsWatchList = false;
            SetList([], "点击搜索查看工坊物品。");
            await SearchAsync();
            return;
        }

        IsWatchList = true;
        PageLabel = "";
        CanPrevious = CanNext = false;
        SetList(workspace.State.WatchLater, WatchListHint);
    }

    private void SetList(IReadOnlyList<WorkshopItem> items, string empty) {
        _coverRequest?.Cancel();
        _listAuthorRequest?.Cancel();
        var previous = Results;
        Results = items.Select(item => new WorkshopTileViewModel(item)).ToArray();
        ListHint = empty;
        foreach (var tile in previous) {
            var bitmap = tile.Cover;
            tile.Cover = null;
            bitmap?.Dispose();
        }
        if (Results.Count > 0) {
            _ = LoadCoversAsync(Results);
            _ = LoadTileAuthorsAsync(Results);
        }
    }

    private async Task LoadTileAuthorsAsync(IReadOnlyList<WorkshopTileViewModel> tiles) {
        using var request = new CancellationTokenSource();
        using var slots = new SemaphoreSlim(4);
        _listAuthorRequest = request;
        try {
            await Task.WhenAll(tiles.Where(tile => string.IsNullOrWhiteSpace(tile.Author) && !string.IsNullOrWhiteSpace(tile.Item.Creator))
                .Select(async tile => {
                    await slots.WaitAsync(request.Token);
                    try {
                        var name = await WorkshopService.GetCreatorNameAsync(tile.Item.Creator, request.Token);
                        if (!request.IsCancellationRequested && !string.IsNullOrWhiteSpace(name))
                            tile.Author = name;
                    } finally { slots.Release(); }
                }));
        } catch (OperationCanceledException) when (request.IsCancellationRequested) { } finally {
            if (ReferenceEquals(_listAuthorRequest, request))
                _listAuthorRequest = null;
        }
    }

    private async Task LoadCoversAsync(IReadOnlyList<WorkshopTileViewModel> tiles) {
        using var request = new CancellationTokenSource();
        using var slots = new SemaphoreSlim(5);
        _coverRequest = request;
        try {
            await Task.WhenAll(tiles.Where(tile => !string.IsNullOrEmpty(tile.Item.PreviewUrl)).Select(async tile => {
                await slots.WaitAsync(request.Token);
                try {
                    var bitmap = await WorkshopService.LoadPreviewAsync(tile.Item.PreviewUrl, 480, request.Token);
                    if (request.IsCancellationRequested)
                        bitmap?.Dispose();
                    else
                        tile.Cover = bitmap;
                } finally { slots.Release(); }
            }));
        } catch (OperationCanceledException) when (request.IsCancellationRequested) { } finally {
            if (ReferenceEquals(_coverRequest, request))
                _coverRequest = null;
        }
    }

    internal Task OpenIdAsync(string id) => OpenDetailAsync(new WorkshopItem { Id = id });

    [RelayCommand]
    private Task OpenDetailAsync(WorkshopItem? item) => item is null ? Task.CompletedTask
        : workspace.RunAsync(TaskScope.Workshop, "正在读取工坊详情…", async token => {
            if (WorkshopService.TryParseId(item.Id) != item.Id)
                throw new InvalidDataException("工坊物品 ID 无效。");
            IsLoadingDetail = true;
            ShowDetail(item);
            try {
                var detail = await WorkshopService.DetailAsync(Line, item.Id, token);
                if (token.IsCancellationRequested || Detail?.Id != item.Id)
                    return;

                var merged = detail with {
                    Creator = string.IsNullOrWhiteSpace(detail.Creator) ? item.Creator : detail.Creator,
                    Subscriptions = detail.Subscriptions ?? item.Subscriptions,
                    Views = detail.Views ?? item.Views,
                    FileType = item.FileType == 2 ? item.FileType : detail.FileType,
                    Tags = detail.Tags is { Length: > 0 } ? detail.Tags : item.Tags,
                    DetailDescription = detail.Description ?? item.Description,
                    Title = string.IsNullOrWhiteSpace(detail.Title) ? item.Title : detail.Title,
                    PreviewUrl = string.IsNullOrWhiteSpace(detail.PreviewUrl) ? item.PreviewUrl : detail.PreviewUrl
                };
                ShowDetail(merged);
                workspace.SetStatus($"已加载 {merged.Label}");
            } finally {
                if (Detail?.Id == item.Id)
                    IsLoadingDetail = false;
            }
        }, replacePrevious: true);

    private void ShowDetail(WorkshopItem item) {
        var previous = Detail;
        var sameItem = previous?.Id == item.Id;
        var author = !string.IsNullOrWhiteSpace(item.Author) ? item.Author
            : sameItem && previous?.Creator == item.Creator && !string.IsNullOrWhiteSpace(previous?.Author) ? previous.Author
            : WorkshopService.TryGetCachedCreatorName(item.Creator);
        if (author != item.Author)
            item = item with { Author = author };

        Detail = item;
        HasCreator = item.Creator is { } creator && WorkshopService.TryParseId(creator) == creator;
        if (string.IsNullOrWhiteSpace(author) && HasCreator &&
            (!sameItem || previous?.Creator != item.Creator || _authorRequest is null))
            _ = LoadAuthorAsync(item);

        SyncWatchButton();
        if (sameItem && previous?.PreviewUrl == item.PreviewUrl)
            return;

        _previewRequest?.Cancel();
        if (!sameItem)
            ReplacePreview(null);
        if (item.PreviewUrl is { } url)
            _ = LoadPreviewAsync(url);
    }

    private async Task LoadAuthorAsync(WorkshopItem item) {
        _authorRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _authorRequest = request;
        try {
            var name = await WorkshopService.GetCreatorNameAsync(item.Creator, request.Token);
            if (request.IsCancellationRequested || Detail?.Id != item.Id || Detail.Creator != item.Creator || string.IsNullOrWhiteSpace(name))
                return;
            Detail = Detail with { Author = name };
        } finally {
            if (ReferenceEquals(_authorRequest, request))
                _authorRequest = null;
        }
    }

    [RelayCommand]
    private Task BackAsync() {
        Detail = null;
        HasCreator = false;
        _authorRequest?.Cancel();
        _previewRequest?.Cancel();
        ReplacePreview(null);
        workspace.SetStatus("已返回工坊结果。");
        return EnsureInitialResultsAsync();
    }

    private void ReplacePreview(Bitmap? bitmap) {
        var previous = Preview;
        Preview = bitmap;
        previous?.Dispose();
    }

    private async Task LoadPreviewAsync(string url) {
        using var request = new CancellationTokenSource();
        _previewRequest = request;
        try {
            var bitmap = await WorkshopService.LoadPreviewAsync(url, 680, request.Token);
            if (request.IsCancellationRequested || Detail?.PreviewUrl != url)
                bitmap?.Dispose();
            else
                ReplacePreview(bitmap);
        } finally {
            if (ReferenceEquals(_previewRequest, request))
                _previewRequest = null;
        }
    }

    private void SyncWatchButton() => WatchAction = workspace.State.WatchLater.Any(item => item.Id == Detail?.Id)
        ? "从稍后再看移除" : "稍后再看";

    [RelayCommand]
    private Task SaveWatchAsync() => Detail is not { } item ? Task.CompletedTask
        : workspace.RunAsync("正在保存…", _ => {
            var list = workspace.State.WatchLater.ToList();
            var removed = list.RemoveAll(other => other.Id == item.Id);
            if (removed == 0)
                list.Insert(0, new WorkshopItem {
                    Id = item.Id, Title = item.Title, FileType = item.FileType, PreviewUrl = item.PreviewUrl,
                    Creator = item.Creator, Author = item.Author,
                    Tags = item.Tags, Views = item.Views, Subscriptions = item.Subscriptions, DetailDescription = item.Description
                });
            workspace.State.SaveWatchLater(list);
            SyncWatchButton();
            if (IsWatchList)
                SetList(list, WatchListHint);
            workspace.SetStatus(removed == 0 ? "已加入稍后再看。" : "已移除稍后再看。");
            return Task.CompletedTask;
        });

    [RelayCommand]
    private Task DownloadAsync() => Detail is { } item ? workspace.Downloads.DownloadAsync(item) : Task.CompletedTask;

    [RelayCommand] private Task OpenHomeAsync() => workspace.OpenAsync(WorkshopService.BrowserHome);
    [RelayCommand]
    private async Task OpenAuthorAsync() {
        if (Detail?.Creator is not { } creator || !HasCreator)
            return;
        var label = string.IsNullOrWhiteSpace(Detail.Author) ? creator : $"{Detail.Author} ({creator})";
        if (!await workspace.Desktop.ConfirmAsync("打开作者主页", $"在浏览器中打开 {label} 的 Steam 个人主页？", "打开"))
            return;
        await workspace.OpenAsync(WorkshopService.ProfileUrl(creator));
    }
    [RelayCommand]
    private Task OpenItemAsync() => Detail is { } item
        ? workspace.OpenAsync(WorkshopService.BrowserUrl(item.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyItemIdAsync() => Detail is { } item
        ? CopyAsync(item.Id, "工坊 ID", item.Label) : Task.CompletedTask;

    [RelayCommand]
    private Task CopyItemLinkAsync() => Detail is { } item
        ? CopyAsync(WorkshopService.BrowserUrl(item.Id), "Steam 链接", item.Label) : Task.CompletedTask;

    private Task CopyAsync(string text, string label, string itemLabel) =>
        workspace.RunAsync($"正在复制 {label}…", async _ => {
            await workspace.Desktop.WriteClipboardAsync(text);
            var title = $"已复制 {label}";
            workspace.SetStatus(title + "。");
            workspace.Desktop.ShowNotification(DesktopNotificationType.Success, title, itemLabel);
        }, errorNotificationTitle: "复制失败");
}