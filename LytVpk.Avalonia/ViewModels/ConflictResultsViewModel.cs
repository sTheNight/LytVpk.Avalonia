using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ConflictModEntry : ObservableObject {
    private readonly Action _onChanged;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanDisable))]
    public partial ModItem Item { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public bool CanDisable => Item.Location == ModLocation.Addons;

    internal ConflictModEntry(ModItem item, Action onChanged) {
        Item = item;
        _onChanged = onChanged;
    }

    partial void OnItemChanged(ModItem value) => _onChanged?.Invoke();
    partial void OnIsSelectedChanged(bool value) => _onChanged?.Invoke();
}

internal sealed record ConflictRow(string ResourcePath, IReadOnlyList<ConflictModEntry> Mods);

internal sealed partial class ConflictResultsViewModel : ObservableObject, IDisposable {
    private const int DisplayLimit = 500;
    private readonly WorkspaceViewModel _workspace;
    private readonly List<ConflictModEntry> _allMods = [];
    private readonly IReadOnlyList<ConflictRow> _allRows;

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFilteredEmpty))]
    public partial IReadOnlyList<ConflictRow> Results { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? TruncatedNotice { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveDetail))]
    public partial ModDetailsViewModel? ActiveDetail { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanDisableSelected), nameof(DisableSelectedLabel))]
    public partial int SelectedDisableCount { get; private set; }

    public bool HasActiveDetail => ActiveDetail is not null;
    public bool IsFilteredEmpty => Results.Count == 0;
    public bool HasTruncatedNotice => !string.IsNullOrEmpty(TruncatedNotice);
    public bool CanDisableSelected => SelectedDisableCount > 0;
    public string DisableSelectedLabel => $"禁用所选模组 ({SelectedDisableCount})";

    internal ConflictResultsViewModel(ModConflictReport report, WorkspaceViewModel workspace) {
        _workspace = workspace;
        var modLookup = new Dictionary<string, ConflictModEntry>(Files.PathComparer);
        var rows = new List<ConflictRow>(report.Conflicts.Count);

        foreach (var conflict in report.Conflicts) {
            var mods = new List<ConflictModEntry>(conflict.Mods.Count);
            foreach (var mod in conflict.Mods) {
                if (!modLookup.TryGetValue(mod.Path, out var entry)) {
                    entry = new ConflictModEntry(mod, RefreshSelection);
                    modLookup[mod.Path] = entry;
                    _allMods.Add(entry);
                }
                mods.Add(entry);
            }
            rows.Add(new ConflictRow(conflict.ResourcePath, mods));
        }

        _allRows = rows;
        Summary = $"已检查 {report.CheckedCount} 个已启用 Mod，发现 {report.Conflicts.Count} 处同路径资源冲突";
        Filter();
        RefreshSelection();
    }

    partial void OnSearchChanged(string? value) => Filter();

    partial void OnTruncatedNoticeChanged(string? value) => OnPropertyChanged(nameof(HasTruncatedNotice));

    private void RefreshSelection() {
        SelectedDisableCount = _allMods.Count(mod => mod.IsSelected && mod.CanDisable);
    }

    private void Filter() {
        var query = Search?.Trim() ?? "";
        var matched = query.Length == 0
            ? _allRows
            : _allRows.Where(entry =>
                entry.ResourcePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Mods.Any(mod =>
                    mod.Item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    mod.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();

        if (matched.Count > DisplayLimit) {
            Results = matched.Take(DisplayLimit).ToArray();
            TruncatedNotice = $"仅显示前 {DisplayLimit} 条（共匹配 {matched.Count} 条），可通过上方搜索框缩小范围。";
        } else {
            Results = matched;
            TruncatedNotice = null;
        }
    }

    [RelayCommand]
    private void OpenModDetail(ConflictModEntry? entry) {
        if (entry is null)
            return;

        ActiveDetail?.Dispose();
        var details = new ModDetailsViewModel(entry.Item, _workspace, updated => {
            entry.Item = updated;
            entry.IsSelected = false;
            RefreshSelection();
        });
        ActiveDetail = details;
        _ = details.LoadPreviewAsync();
    }

    [RelayCommand]
    private void BackToList() {
        ActiveDetail?.Dispose();
        ActiveDetail = null;
    }

    [RelayCommand]
    private async Task DisableSelectedAsync() {
        var targets = _allMods.Where(mod => mod.IsSelected && mod.CanDisable).ToArray();
        if (targets.Length == 0)
            return;

        var changed = new List<(ConflictModEntry Entry, string NewPath)>();
        var errors = new List<string>();

        var status = await _workspace.RunTaskAsync(
            new TaskOptions(TaskKind.ModLibrary, "正在禁用所选模组…", Key: WorkspaceViewModel.ModLibraryKey,
                Conflict: TaskConflictPolicy.Queue, BlocksExit: true, ErrorNotificationTitle: "禁用模组失败"),
            async token => {
                var root = _workspace.RequireAddons();
                try {
                    await Task.Run(() => {
                        foreach (var entry in targets) {
                            token.ThrowIfCancellationRequested();
                            try {
                                var newPath = ModLibrary.ChangeState(root, entry.Item, ModLocation.Disabled);
                                changed.Add((entry, newPath));
                            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) {
                                errors.Add($"{entry.Item.Name} · {exception.Message}");
                            }
                        }
                    }, token);
                } finally {
                    await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                }
            });

        if (changed.Count > 0) {
            foreach (var (entry, newPath) in changed) {
                var updated = _workspace.Mods.Items.FirstOrDefault(mod => Files.PathComparer.Equals(mod.Path, newPath))
                    ?? entry.Item with { Path = newPath, Location = ModLocation.Disabled };
                entry.Item = updated;
                entry.IsSelected = false;
            }
            RefreshSelection();
        }

        if (status != TaskRunStatus.Completed)
            return;

        if (errors.Count > 0) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning,
                $"已禁用 {changed.Count} 个，{errors.Count} 个失败", errors[0]);
        } else if (changed.Count > 0) {
            _workspace.SetStatus($"已禁用 {changed.Count} 个 Mod。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success,
                "已禁用所选模组", $"共禁用 {changed.Count} 个 Mod。");
        }
    }

    public void Dispose() {
        ActiveDetail?.Dispose();
        ActiveDetail = null;
    }
}