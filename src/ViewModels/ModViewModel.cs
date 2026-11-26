using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using Microsoft.VisualBasic.FileIO;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModViewModel : ObservableObject
{
    private readonly WorkspaceViewModel _workspace;
    private string? _folder;
    private ModItem[] _items = [];
    private static readonly string[] Patterns = ["*.vpk", "*.zip", "*.rar", "*.7z"];

    internal IReadOnlyList<ModItem> Items => _items;
    public ObservableCollection<ModItem> Selection { get; } = [];

    [ObservableProperty] public partial IReadOnlyList<ModItem> Results { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<DirectoryEntry> Recent { get; private set; } = [];
    [ObservableProperty] public partial DirectoryEntry? RecentChoice { get; set; }
    [ObservableProperty] public partial IReadOnlyList<string> Categories { get; private set; } = ["全部类型"];
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial int LocationIndex { get; set; }
    [ObservableProperty] public partial int CategoryIndex { get; set; }
    [ObservableProperty] public partial int SortIndex { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Cards)), NotifyPropertyChangedFor(nameof(List))]
    public partial int ViewIndex { get; set; }
    [ObservableProperty] public partial string Folder { get; private set; } = "";
    [ObservableProperty] public partial bool HasFolder { get; private set; }
    [ObservableProperty] public partial string Status { get; private set; } = "";
    [ObservableProperty] public partial string EmptyTitle { get; private set; } = "";
    [ObservableProperty] public partial string EmptyText { get; private set; } = "";
    [ObservableProperty] public partial bool Empty { get; private set; } = true;
    [ObservableProperty] public partial string SelectionHint { get; private set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDetail)), NotifyPropertyChangedFor(nameof(ShowMove)),
        NotifyPropertyChangedFor(nameof(ShowWorkshop)), NotifyPropertyChangedFor(nameof(DetailInfo)), NotifyPropertyChangedFor(nameof(DetailMeta)),
        NotifyPropertyChangedFor(nameof(DetailDescription))]
    public partial ModItem? Detail { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    [ObservableProperty] public partial bool CanEnable { get; private set; }
    [ObservableProperty] public partial bool CanDisable { get; private set; }
    [ObservableProperty] public partial bool HasSelection { get; private set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial bool CanRename { get; private set; }
    [ObservableProperty] public partial bool CanRecycle { get; private set; }
    public bool HasDetail => Detail is not null;
    public bool HasPreview => Preview is not null;
    public bool ShowMove => Detail?.Location == ModLocation.Workshop;
    public bool ShowWorkshop => WorkshopService.TryParseId(Detail?.WorkshopId) is not null;
    public string DetailMeta => Detail is { } item ? $"{item.Category}  ·  {item.Source}" : "";
    public string DetailDescription => Detail?.Warning ?? Detail?.Description ?? "";
    public string DetailInfo => Detail is { } item
        ? string.Join('\n', new[] { item.Name, item.Author, item.TagsText,
            $"{item.FileCountText}  ·  {item.SizeText}", item.ModifiedText }.Where(text => !string.IsNullOrWhiteSpace(text))) : "";
    public bool Cards => ViewIndex == 1;
    public bool List => !Cards;

    internal ModViewModel(WorkspaceViewModel workspace)
    {
        _workspace = workspace;
        Selection.CollectionChanged += (_, _) => RefreshSelection();
        UpdateDirectory();
        Filter();
    }

    internal void UpdateDirectory()
    {
        Folder = _workspace.Addons ?? "尚未选择游戏目录";
        HasFolder = _workspace.Addons is not null;
        Recent = (_workspace.State.Settings.SavedDirectories ?? []).Where(entry => Directory.Exists(entry.Path)).ToArray();
    }

    internal async Task ScanAsync(CancellationToken token)
    {
        var path = _workspace.Addons;
        var same = Files.PathComparer.Equals(path, _folder);
        if (!same)
        {
            _folder = path;
            _items = [];
            Filter([]);
        }
        if (path is null)
            return;

        var selected = Selection.Select(item => item.Path).ToArray();
        var currentCategory = CategoryIndex >= 0 && CategoryIndex < Categories.Count ? Categories[CategoryIndex] : null;
        _items = await Task.Run(() => ModLibrary.Scan(path, _workspace.State.Settings.WorkshopMetaEnabled != false, token), token);
        var categories = _items.Select(item => item.Category).Distinct().Order().Prepend("全部类型").ToArray();
        Categories = categories;
        CategoryIndex = Math.Max(0, Array.IndexOf(categories, currentCategory));
        Filter(selected);
        var errors = _items.Count(item => item.Warning is not null);
        _workspace.SetStatus($"扫描完成 · {_items.Length} 个 Mod" + (errors > 0 ? $" · {errors} 个待检查" : ""));
    }

    partial void OnRecentChoiceChanged(DirectoryEntry? value)
    {
        if (value is null)
            return;
        RecentChoice = null;
        _ = _workspace.RunAsync("正在切换目录…", token => _workspace.SetAddonsAsync(value.Path, token));
    }

    partial void OnSearchChanged(string? value) => Filter();
    partial void OnLocationIndexChanged(int value) => Filter();
    partial void OnCategoryIndexChanged(int value) => Filter();
    partial void OnSortIndexChanged(int value) => Filter();

    private void Filter(string[]? preserve = null)
    {
        var preserved = (preserve ?? Selection.Select(item => item.Path).ToArray()).ToHashSet(Files.PathComparer);
        var query = Search?.Trim() ?? "";
        var category = CategoryIndex > 0 && CategoryIndex < Categories.Count ? Categories[CategoryIndex] : null;
        var filtered = _items.Where(item =>
            (LocationIndex <= 0 || (int)item.Location == LocationIndex - 1) && (category is null || category == item.Category) &&
            (query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || item.TagsText.Contains(query, StringComparison.OrdinalIgnoreCase)));
        Selection.Clear();
        Results = SortIndex switch
        {
            1 => filtered.OrderByDescending(item => item.Modified).ThenBy(item => item.Name).ToArray(),
            2 => filtered.OrderByDescending(item => item.Size).ThenBy(item => item.Name).ToArray(),
            _ => filtered.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray()
        };
        foreach (var item in Results.Where(item => preserved.Contains(item.Path)))
            Selection.Add(item);
        Empty = Results.Count == 0;
        EmptyTitle = !HasFolder ? "选择游戏目录" : _items.Length == 0 ? "还没有 Mod" : "没有匹配的 Mod";
        EmptyText = !HasFolder ? "选择 Left 4 Dead 2 安装目录或 addons 文件夹开始扫描。"
            : _items.Length == 0 ? "点击「导入 Mod」，或将 VPK、ZIP、RAR、7z 拖到这里。"
            : "更换搜索词或筛选条件。";
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        CanEnable = Selection.Any(mod => mod.Location == ModLocation.Disabled);
        CanDisable = Selection.Any(mod => mod.Location == ModLocation.Addons);
        HasSelection = Selection.Count > 0;
        CanEdit = HasSelection && Selection.All(item => item.Location != ModLocation.Workshop);
        CanRename = CanEdit && Selection.Count == 1;
        CanRecycle = CanEdit && OperatingSystem.IsWindows();
        Status = $"{Results.Count} / {_items.Length} 个 Mod" +
            (HasSelection ? $"  ·  已选 {Selection.Count} 个" : "");
        SelectionHint = Selection.Count > 1 ? $"已选择 {Selection.Count} 个 Mod，可批量启用、禁用或导出。"
            : "从列表选择 Mod，查看来源、资源和文件信息。";
        var detail = Selection.Count == 1 ? Selection[0] : null;
        if (ReferenceEquals(Detail, detail))
            return;
        Detail = detail;
        var previous = Preview;
        Preview = null;
        previous?.Dispose();
        if (detail is not null)
            _ = LoadPreviewAsync(detail);
    }

    private async Task LoadPreviewAsync(ModItem item)
    {
        try
        {
            var bytes = await Task.Run(() => ModLibrary.ReadPreview(item));
            if (bytes is not null && ReferenceEquals(Detail, item))
            {
                using var input = new MemoryStream(bytes);
                Preview = Bitmap.DecodeToWidth(input, 400);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                           or ArgumentException or InvalidOperationException) { }
    }

    [RelayCommand]
    private Task PickFolderAsync() => _workspace.RunAsync("正在选择游戏目录…", async token =>
    {
        if (await _workspace.Desktop.FolderAsync("选择 Left 4 Dead 2 安装目录或 addons 文件夹") is { } path)
            await _workspace.SetAddonsAsync(path, token);
        else
            _workspace.SetStatus("已取消选择目录。");
    });

    [RelayCommand]
    private Task DetectAsync() => _workspace.RunAsync("正在查找 Steam 游戏目录…", async token =>
    {
        var path = await Task.Run(ModLibrary.DetectSteamFolder, token)
            ?? throw new DirectoryNotFoundException("Steam 库中未找到 Left 4 Dead 2，请手动选择目录。");
        await _workspace.SetAddonsAsync(path, token);
    });

    [RelayCommand]
    private Task RefreshAsync() => _workspace.RunAsync("正在扫描 Mod…", ScanAsync);

    [RelayCommand]
    private Task ImportAsync() => _workspace.RunAsync("正在选择文件…", async token =>
    {
        var files = await _workspace.Desktop.OpenAsync("导入 VPK 或压缩包", Patterns, multiple: true);
        if (files.Length > 0)
            await ImportPathsAsync(files, token);
        else
            _workspace.SetStatus("已取消导入。");
    });

    internal bool CanDrop => HasFolder && !_workspace.Busy;
    internal bool CanOpenContextMenu => !_workspace.Busy;
    internal Task DropAsync(string[] paths) =>
        _workspace.RunAsync("正在导入 Mod…", token => ImportPathsAsync(paths, token));

    private async Task ImportPathsAsync(string[] paths, CancellationToken token)
    {
        var root = _workspace.RequireAddons();
        BatchResult result;
        try { result = await Task.Run(() => ModLibrary.Import(root, paths, token), token); }
        finally { await ScanAsync(CancellationToken.None); }
        await ShowResultAsync(result, "导入");
    }

    [RelayCommand]
    private Task EnableAsync() => ChangeAsync(ModLocation.Addons, ModLocation.Disabled, "启用", notifyOnSuccess: false);

    [RelayCommand]
    private Task DisableAsync() => ChangeAsync(ModLocation.Disabled, ModLocation.Addons, "禁用", notifyOnSuccess: false);

    [RelayCommand]
    private Task MoveWorkshopAsync() => ChangeAsync(ModLocation.Addons, ModLocation.Workshop, "转移");

    private Task ChangeAsync(ModLocation target, ModLocation from, string action, bool notifyOnSuccess = true)
    {
        var selected = Selection.Where(item => item.Location == from).ToArray();
        return MutateAsync(selected, action, item => ModLibrary.ChangeState(_workspace.RequireAddons(), item, target), notifyOnSuccess);
    }

    private Task MutateAsync(ModItem[] selection, string action, Action<ModItem> modify, bool notifyOnSuccess = true) =>
        _workspace.RunAsync($"正在{action} Mod…", async token =>
        {
            var errors = new List<string>();
            var changed = 0;
            try
            {
                await Task.Run(() =>
                {
                    foreach (var item in selection)
                    {
                        token.ThrowIfCancellationRequested();
                        try { modify(item); changed++; }
                        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
                        {
                            errors.Add($"{item.Name} · {exception.Message}");
                        }
                    }
                }, token);
            }
            finally
            {
                await ScanAsync(CancellationToken.None);
            }
            await ShowResultAsync(new(changed, errors), action, notifyOnSuccess);
        });

    private async Task ShowResultAsync(BatchResult result, string action, bool notifyOnSuccess = true)
    {
        var summary = result.Summary(action);
        _workspace.SetStatus(summary);
        if (result.Errors.Count > 0)
            await _workspace.Desktop.ShowAsync("操作结果", summary);
        else if (notifyOnSuccess && result.Count > 0)
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "Mod 操作完成", summary);
    }

    [RelayCommand]
    private Task ViewWorkshopAsync() => WorkshopService.TryParseId(Detail?.WorkshopId) is { } id
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(id)) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenFolderAsync() => Detail is { } item
        ? _workspace.OpenAsync(Path.GetDirectoryName(item.Path)!) : Task.CompletedTask;

    [RelayCommand]
    private Task ExportAsync()
    {
        var selected = Selection.ToArray();
        return _workspace.RunAsync("正在导出…", async token =>
        {
            if (await _workspace.Desktop.SaveAsync("导出所选 Mod", "LytVPK-Mods.zip", "zip") is { } target)
            {
                await Task.Run(() => ModLibrary.ExportZip(selected, target, token), token);
                _workspace.SetStatus($"已导出到 {target}");
                _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, "Mod 已导出", Path.GetFileName(target));
            }
            else
                _workspace.SetStatus("已取消导出。");
        }, errorNotificationTitle: "导出失败");
    }

    [RelayCommand]
    private async Task TagAsync()
    {
        var selected = Selection.ToArray();
        if (selected.Length == 0)
            return;
        var hint = selected[0];
        var value = await _workspace.Desktop.EditAsync("修改标签", "输入主标签和子标签，以 + 分隔。留空可清除自定义标签。",
            selected.Length == 1 ? string.Join('+', new[] { hint.Category }.Concat(hint.Tags)) : "", "保存");
        if (value is not null)
            await MutateAsync(selected, "标记", item => ModLibrary.Tag(item, value));
    }

    [RelayCommand]
    private Task ToggleHiddenAsync() => MutateAsync(Selection.ToArray(), "切换隐藏状态", item =>
        ModLibrary.Rename(item, item.Hidden ? item.Name[1..] : "_" + item.Name), notifyOnSuccess: false);

    [RelayCommand]
    private async Task RenameAsync()
    {
        if (Detail is { } item && await _workspace.Desktop.EditAsync("重命名 Mod", "文件名", item.Name, "保存") is { } name)
            await MutateAsync([item], "重命名", item => ModLibrary.Rename(item, name));
    }

    [RelayCommand]
    private async Task RecycleAsync()
    {
        var items = Selection.ToArray();
        if (!OperatingSystem.IsWindows() ||
            !await _workspace.Desktop.ConfirmAsync("移到回收站", $"将 {items.Length} 个 Mod 及其同名伴随文件移到回收站？", "移到回收站"))
            return;
        await MutateAsync(items, "移到回收站", item =>
        {
            if (!OperatingSystem.IsWindows())
                return;
            foreach (var path in ModLibrary.Bundle(item.Path))
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        });
    }
}
