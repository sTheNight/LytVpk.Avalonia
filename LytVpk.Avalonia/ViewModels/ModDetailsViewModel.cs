using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModDetailsViewModel : ObservableObject, IDisposable {
    private const string EditFetchKey = "mod-edit-fetch";
    private const string TranslateKey = "mod-detail-translate";
    private readonly CancellationTokenSource _lifetime = new();
    private readonly WorkspaceViewModel _workspace;
    private readonly Action<ModItem>? _onItemUpdated;
    private DateTimeOffset? _fetchedUpdatedAt;
    private string? _fetchedPreviewUrl;
    private string? _fetchedCoverUrl;
    private bool _ownsEditPreview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Author), nameof(HasAuthor), nameof(DirectoryPath), nameof(WorkshopId), nameof(HasWorkshopId),
        nameof(HasTags), nameof(HasDescription), nameof(CanDisable), nameof(CanEnable), nameof(CanEditInfo))]
    public partial ModItem Item { get; private set; }

    public string Author => Item.Author?.Trim() ?? "";
    public bool HasAuthor => !string.IsNullOrWhiteSpace(Item.Author);
    public string DirectoryPath => Path.GetDirectoryName(Item.Path) ?? Item.Path;
    public string? WorkshopId => WorkshopService.TryParseId(Item.WorkshopId);
    public bool HasWorkshopId => WorkshopId is not null;
    public bool HasTags => Item.Tags.Length > 0;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);
    public bool CanDisable => Item.Location == ModLocation.Addons;
    public bool CanEnable => Item.Location == ModLocation.Disabled;
    public bool CanEditInfo => Item.Location != ModLocation.Workshop;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    public bool HasPreview => Preview is not null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFooterActions))]
    public partial bool IsEditing { get; private set; }
    public bool ShowFooterActions => !IsEditing;

    [ObservableProperty] public partial string EditTitle { get; set; } = "";
    [ObservableProperty] public partial string EditAuthor { get; set; } = "";
    [ObservableProperty] public partial string EditDescription { get; set; } = "";
    [ObservableProperty] public partial string EditWorkshopId { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasEditPreview))]
    public partial Bitmap? EditPreview { get; private set; }
    public bool HasEditPreview => EditPreview is not null;
    [ObservableProperty] public partial bool CanRemoveThumbnail { get; private set; }
    [ObservableProperty] public partial bool IsFetchingWorkshop { get; private set; }
    [ObservableProperty] public partial bool IsSavingEdit { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasEditError))]
    public partial string? EditError { get; private set; }
    public bool HasEditError => !string.IsNullOrEmpty(EditError);
    [ObservableProperty] public partial string? ThumbnailHint { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(TranslateButtonLabel), nameof(CanTranslate))]
    public partial bool IsTranslating { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TranslateButtonLabel), nameof(ShowTranslatedTitle), nameof(ActiveDescriptionTranslations))]
    public partial bool IsShowingTranslation { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTranslatedTitle))]
    public partial string? TranslatedTitle { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ActiveDescriptionTranslations))]
    public partial IReadOnlyDictionary<string, string>? DescriptionTranslations { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTranslationError))]
    public partial string? TranslationError { get; private set; }
    public bool HasTranslationError => !string.IsNullOrEmpty(TranslationError);
    public bool ShowTranslatedTitle => IsShowingTranslation && !string.IsNullOrWhiteSpace(TranslatedTitle);
    public IReadOnlyDictionary<string, string>? ActiveDescriptionTranslations =>
        IsShowingTranslation ? DescriptionTranslations : null;
    public bool CanTranslate => !IsTranslating && (HasDescription || !string.IsNullOrWhiteSpace(Item.Title));
    public string TranslateButtonLabel => IsTranslating ? "翻译中…" : IsShowingTranslation ? "显示原文" : "翻译";
    private bool _hasTranslationCache;

    private string? _pendingThumbnailPath;
    private string? _pendingCoverUrl;
    private bool _pendingRemoveThumbnail;

    internal ModDetailsViewModel(ModItem item, WorkspaceViewModel workspace, Action<ModItem>? onItemUpdated = null) {
        Item = item;
        _workspace = workspace;
        _onItemUpdated = onItemUpdated;
    }

    internal async Task LoadPreviewAsync() {
        var token = _lifetime.Token;
        try {
            var preview = await Task.Run(() => {
                var bytes = ModLibrary.ReadPreview(Item);
                if (bytes is null || token.IsCancellationRequested)
                    return null;

                using var input = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(input, 640);
            }, token);

            if (token.IsCancellationRequested)
                preview?.Dispose();
            else {
                var previous = Preview;
                Preview = preview;
                if (!ReferenceEquals(previous, EditPreview))
                    previous?.Dispose();
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                                                                                                         or ArgumentException or InvalidOperationException) { }
    }

    [RelayCommand]
    private void BeginEdit() {
        if (!CanEditInfo)
            return;
        _workspace.Tasks.CancelByKey(TranslateKey, supersede: true);
        EditTitle = Item.Title;
        EditAuthor = Item.Author ?? "";
        EditDescription = Item.Description ?? "";
        EditWorkshopId = WorkshopId ?? "";
        EditError = null;
        _pendingThumbnailPath = null;
        _pendingCoverUrl = null;
        _pendingRemoveThumbnail = false;
        _fetchedUpdatedAt = null;
        _fetchedPreviewUrl = null;
        _fetchedCoverUrl = null;
        ReplaceEditPreview(Preview, takeOwnership: false);
        var hasSidecar = ModLibrary.FindSidecarThumbnail(Item.Path) is not null;
        CanRemoveThumbnail = hasSidecar;
        ThumbnailHint = hasSidecar ? "自定义封面" : "默认封面";
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() {
        _workspace.Tasks.CancelByKey(EditFetchKey, supersede: true);
        ReplaceEditPreview(null, takeOwnership: false);
        _pendingThumbnailPath = null;
        _pendingCoverUrl = null;
        _pendingRemoveThumbnail = false;
        EditError = null;
        IsEditing = false;
    }

    [RelayCommand]
    private async Task FetchWorkshopInfoAsync() {
        EditError = null;
        var id = WorkshopService.TryParseId(EditWorkshopId);
        if (id is null) {
            EditError = "工坊 ID 无效。";
            return;
        }

        IsFetchingWorkshop = true;
        try {
            WorkshopItem? fetched = null;
            string? authorName = null;
            Bitmap? coverBitmap = null;
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Workshop, "正在从工坊获取 Mod 信息…", Key: EditFetchKey,
                    Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false, ErrorNotificationTitle: "获取工坊信息失败"),
                async token => {
                    var line = _workspace.State.Settings.ApiLine;
                    fetched = await WorkshopService.DetailAsync(line, id, token);
                    authorName = !string.IsNullOrWhiteSpace(fetched.Author)
                        ? fetched.Author
                        : await WorkshopService.GetCreatorNameAsync(fetched.Creator, token);
                    if (fetched.BestCoverUrl is { } coverUrl)
                        coverBitmap = await WorkshopService.LoadPreviewAsync(coverUrl, 320, token);
                });

            if (status == TaskRunStatus.Completed && fetched is not null && IsEditing) {
                EditWorkshopId = fetched.Id;
                if (!string.IsNullOrWhiteSpace(fetched.Title))
                    EditTitle = fetched.Title.Trim();
                if (!string.IsNullOrWhiteSpace(authorName))
                    EditAuthor = authorName.Trim();
                if (!string.IsNullOrWhiteSpace(fetched.Description))
                    EditDescription = fetched.Description.Trim();
                _fetchedUpdatedAt = fetched.UpdatedAt;
                _fetchedPreviewUrl = fetched.PreviewUrl;
                _fetchedCoverUrl = fetched.BestCoverUrl;

                if (fetched.BestCoverUrl is { } url) {
                    _pendingCoverUrl = url;
                    _pendingThumbnailPath = null;
                    _pendingRemoveThumbnail = false;
                    CanRemoveThumbnail = true;
                    ThumbnailHint = "待应用工坊封面";
                    if (coverBitmap is not null)
                        ReplaceEditPreview(coverBitmap, takeOwnership: true);
                    else
                        coverBitmap?.Dispose();
                } else {
                    coverBitmap?.Dispose();
                }
                _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已获取工坊信息", fetched.Label);
            } else {
                coverBitmap?.Dispose();
            }
        } finally {
            IsFetchingWorkshop = false;
        }
    }

    [RelayCommand]
    private async Task ChooseThumbnailAsync() {
        EditError = null;
        string[] files = [];
        await _workspace.RunActionAsync(async () => {
            files = await _workspace.Desktop.OpenAsync("选择封面图片", ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.gif"]);
        });
        if (files is not [var file])
            return;

        try {
            var info = new FileInfo(file);
            if (info.Length is 0 or > 8 * 1024 * 1024)
                throw new InvalidDataException("封面图片大小必须在 1 字节到 8 MB 之间。");
            var bitmap = await Task.Run(() => {
                using var stream = File.OpenRead(file);
                return Bitmap.DecodeToWidth(stream, 320);
            });
            ReplaceEditPreview(bitmap, takeOwnership: true);
            _pendingThumbnailPath = file;
            _pendingCoverUrl = null;
            _pendingRemoveThumbnail = false;
            CanRemoveThumbnail = true;
            ThumbnailHint = $"待保存：{Path.GetFileName(file)}";
        } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) {
            EditError = exception.Message;
        }
    }

    [RelayCommand]
    private void RemoveThumbnail() {
        _pendingRemoveThumbnail = true;
        _pendingThumbnailPath = null;
        _pendingCoverUrl = null;
        ReplaceEditPreview(null, takeOwnership: false);
        CanRemoveThumbnail = false;
        ThumbnailHint = "待移除封面";
    }

    [RelayCommand]
    private async Task SaveEditAsync() {
        if (!CanEditInfo || IsSavingEdit)
            return;
        EditError = null;
        var rawId = EditWorkshopId.Trim();
        if (!string.IsNullOrEmpty(rawId) && WorkshopService.TryParseId(rawId) is null) {
            EditError = "工坊 ID 无效。";
            return;
        }

        IsSavingEdit = true;
        try {
            ModItem? updated = null;
            string? coverWarning = null;
            var edit = new ModMetadataEdit(
                EditTitle,
                EditAuthor,
                EditDescription,
                EditWorkshopId,
                _fetchedUpdatedAt,
                _fetchedPreviewUrl,
                _fetchedCoverUrl);
            var pendingThumb = _pendingThumbnailPath;
            var pendingCover = _pendingCoverUrl;
            var pendingRemove = _pendingRemoveThumbnail;

            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "正在保存 Mod 信息…", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.Queue, BlocksExit: true, ErrorNotificationTitle: "保存 Mod 信息失败"),
                async token => {
                    if (pendingRemove) {
                        ModLibrary.RemoveThumbnail(Item.Path);
                    } else if (pendingThumb is not null) {
                        ModLibrary.SaveThumbnailFile(Item.Path, pendingThumb);
                    } else if (pendingCover is not null) {
                        try {
                            await WorkshopService.DownloadCoverAsync(Item.Path, pendingCover, token);
                        } catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or TaskCanceledException) {
                            coverWarning = $"文字信息已保存，但封面下载失败：{exception.Message}";
                        }
                    }

                    ModLibrary.SaveMetadata(Item, edit);
                    await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                    updated = _workspace.Mods.Items.FirstOrDefault(mod => Files.PathComparer.Equals(mod.Path, Item.Path));
                });

            if (status == TaskRunStatus.Completed) {
                if (updated is not null) {
                    Item = updated;
                    _onItemUpdated?.Invoke(updated);
                    ClearTranslation();
                }
                ReplaceEditPreview(null, takeOwnership: false);
                IsEditing = false;
                _ = LoadPreviewAsync();
                if (coverWarning is not null)
                    _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "已保存（封面未更新）", coverWarning);
                else
                    _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "已保存 Mod 信息", Item.Title);
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            EditError = exception.Message;
        } finally {
            IsSavingEdit = false;
        }
    }

    private void ReplaceEditPreview(Bitmap? bitmap, bool takeOwnership) {
        var previous = EditPreview;
        var ownedPrevious = _ownsEditPreview;
        EditPreview = bitmap;
        _ownsEditPreview = takeOwnership;
        if (ownedPrevious && previous is not null && !ReferenceEquals(previous, Preview) && !ReferenceEquals(previous, bitmap))
            previous.Dispose();
    }

    [RelayCommand]
    private Task DisableModAsync() => ChangeLocationAsync(ModLocation.Disabled, "禁用");

    [RelayCommand]
    private Task EnableModAsync() => ChangeLocationAsync(ModLocation.Addons, "启用");

    private async Task ChangeLocationAsync(ModLocation target, string action) {
        ModItem? updated = null;
        var status = await _workspace.RunTaskAsync(
            new TaskOptions(TaskKind.ModLibrary, $"正在{action} Mod…", Key: WorkspaceViewModel.ModLibraryKey,
                Conflict: TaskConflictPolicy.Queue, BlocksExit: true, ErrorNotificationTitle: $"{action}失败"),
            async _ => {
                var root = _workspace.RequireAddons();
                var newPath = await Task.Run(() => ModLibrary.ChangeState(root, Item, target));
                await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                updated = _workspace.Mods.Items.FirstOrDefault(mod => Files.PathComparer.Equals(mod.Path, newPath))
                    ?? Item with { Path = newPath, Location = target };
            });

        if (status == TaskRunStatus.Completed && updated is not null) {
            Item = updated;
            _onItemUpdated?.Invoke(updated);
            _workspace.SetStatus($"已{action} {updated.Title}。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, $"已{action} Mod", updated.Title);
        }
    }

    [RelayCommand]
    private Task OpenFolderAsync() => _workspace.OpenAsync(DirectoryPath);

    [RelayCommand]
    private Task OpenWorkshopAsync() => WorkshopId is { } id
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(id))
        : Task.CompletedTask;

    [RelayCommand]
    private Task CopyFileNameAsync() => CopyTextAsync("文件名", Item.Name);

    [RelayCommand]
    private Task CopyPathAsync() => CopyTextAsync("文件路径", Item.Path);

    [RelayCommand]
    private Task CopyWorkshopIdAsync() => WorkshopId is { } id
        ? CopyTextAsync("工坊 ID", id)
        : Task.CompletedTask;

    private async Task CopyTextAsync(string label, string text) {
        try {
            await _workspace.Desktop.WriteClipboardAsync(text);
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, $"已复制{label}", text);
        } catch (Exception exception) when (exception is InvalidOperationException or IOException) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, $"无法复制{label}", exception.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleTranslateAsync() {
        if (IsTranslating)
            return;

        if (IsShowingTranslation) {
            IsShowingTranslation = false;
            TranslationError = null;
            return;
        }

        if (_hasTranslationCache) {
            IsShowingTranslation = true;
            TranslationError = null;
            return;
        }

        TranslationError = null;
        IsTranslating = true;
        try {
            ModTranslationResult? result = null;
            var config = TranslationConfig.FromSettings(_workspace.State.Settings);
            var title = Item.Title;
            var description = Item.Description;
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Network, "正在翻译 Mod 信息…", Key: TranslateKey,
                    Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false, ErrorNotificationTitle: "翻译失败"),
                async token => {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                    result = await TranslationService.Shared.TranslateModAsync(title, description, config, linked.Token);
                });

            if (status == TaskRunStatus.Completed && result is not null && !_lifetime.IsCancellationRequested) {
                TranslatedTitle = result.Title;
                DescriptionTranslations = result.ToLookup();
                _hasTranslationCache = true;
                IsShowingTranslation = true;
            } else if (status == TaskRunStatus.Failed && !_lifetime.IsCancellationRequested) {
                TranslationError = "翻译失败，请稍后重试。";
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            TranslationError = exception.Message;
        } finally {
            IsTranslating = false;
        }
    }

    private void ClearTranslation() {
        _workspace.Tasks.CancelByKey(TranslateKey, supersede: true);
        _hasTranslationCache = false;
        IsShowingTranslation = false;
        TranslatedTitle = null;
        DescriptionTranslations = null;
        TranslationError = null;
    }

    public void Dispose() {
        _workspace.Tasks.CancelByKey(EditFetchKey, supersede: true);
        _workspace.Tasks.CancelByKey(TranslateKey, supersede: true);
        _lifetime.Cancel();
        _lifetime.Dispose();
        ReplaceEditPreview(null, takeOwnership: false);
        Preview?.Dispose();
    }
}
