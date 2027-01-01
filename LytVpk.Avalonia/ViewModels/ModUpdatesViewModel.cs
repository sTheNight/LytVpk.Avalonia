using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModUpdateRow(ModUpdateEntry entry, Action onSelectionChanged) : ObservableObject {
    public ModUpdateEntry Entry { get; } = entry;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = entry.CanDownload;

    partial void OnIsSelectedChanged(bool value) => onSelectionChanged();
}

internal sealed partial class ModUpdatesViewModel : ObservableObject, IDisposable {
    private const string CheckKey = "mod-updates-check";
    private readonly WorkspaceViewModel _workspace;

    [ObservableProperty] public partial IReadOnlyList<ModUpdateRow> AvailableUpdates { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ModUpdateEntry> UnavailableItems { get; private set; } = [];
    [ObservableProperty] public partial bool IsChecking { get; private set; }
    [ObservableProperty] public partial string Summary { get; private set; } = "正在检查更新…";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanUpdateSelected), nameof(UpdateSelectedLabel))]
    public partial int SelectedCount { get; private set; }
    [ObservableProperty] public partial bool HasUpdates { get; private set; }
    [ObservableProperty] public partial bool HasUnavailable { get; private set; }
    [ObservableProperty] public partial bool IsEmpty { get; private set; } = true;

    public bool CanUpdateSelected => SelectedCount > 0 && !IsChecking;
    public string UpdateSelectedLabel => $"更新所选 ({SelectedCount})";

    internal event Action? CloseRequested;

    internal ModUpdatesViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
    }

    partial void OnIsCheckingChanged(bool value) => OnPropertyChanged(nameof(CanUpdateSelected));

    [RelayCommand]
    internal async Task RefreshAsync() {
        IsChecking = true;
        Summary = "正在检查更新…";
        try {
            ModUpdateReport? report = null;
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Workshop, "正在检查工坊 Mod 更新…", Key: CheckKey,
                    Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false, ErrorNotificationTitle: "检查更新失败"),
                async token => {
                    var mods = _workspace.Mods.Items.ToArray();
                    report = await ModUpdateService.CheckUpdatesAsync(_workspace.State.Settings.ApiLine, mods, token);
                });

            if (status == TaskRunStatus.Completed && report is not null) {
                AvailableUpdates = report.Updates.Select(entry => new ModUpdateRow(entry, RefreshSelection)).ToArray();
                UnavailableItems = report.Unavailable;
                HasUpdates = AvailableUpdates.Count > 0;
                HasUnavailable = UnavailableItems.Count > 0;
                IsEmpty = !HasUpdates;
                RefreshSelection();
                Summary = report.CheckedCount == 0
                    ? "无关联工坊 ID 的本地 Mod。"
                    : $"已检查 {report.CheckedCount} 个 · {AvailableUpdates.Count} 个可更新" +
                      (UnavailableItems.Count > 0 ? $" · {UnavailableItems.Count} 个已失效" : "");
            } else if (status == TaskRunStatus.Failed) {
                Summary = "检查更新失败。";
            }
        } finally {
            IsChecking = false;
        }
    }

    private void RefreshSelection() =>
        SelectedCount = AvailableUpdates.Count(row => row.IsSelected && row.Entry.CanDownload);

    [RelayCommand]
    private Task UpdateSingleAsync(ModUpdateRow? row) =>
        row is null || !row.Entry.CanDownload ? Task.CompletedTask : QueueUpdatesAsync([row.Entry]);

    [RelayCommand]
    private Task UpdateSelectedAsync() {
        var targets = AvailableUpdates.Where(row => row.IsSelected && row.Entry.CanDownload).Select(row => row.Entry).ToArray();
        return targets.Length == 0 ? Task.CompletedTask : QueueUpdatesAsync(targets);
    }

    private async Task QueueUpdatesAsync(IReadOnlyList<ModUpdateEntry> targets) {
        var added = await _workspace.Downloads.EnqueueModUpdatesAsync(targets);
        if (added > 0) {
            _workspace.SelectedPage = 2;
            CloseRequested?.Invoke();
        }
    }

    [RelayCommand]
    private Task OpenWorkshopAsync(ModUpdateEntry? entry) =>
        entry is not null && WorkshopService.TryParseId(entry.Mod.WorkshopId) is { } id
            ? _workspace.OpenAsync(WorkshopService.BrowserUrl(id))
            : Task.CompletedTask;

    public void Dispose() {
        _workspace.Tasks.CancelByKey(CheckKey, supersede: true);
    }
}
