using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ConflictResultsViewModel : ObservableObject, IDisposable {
    private const int DisplayLimit = 500;
    private readonly ModConflictReport _report;
    private readonly WorkspaceViewModel _workspace;

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsFilteredEmpty))]
    public partial IReadOnlyList<ModConflictEntry> Results { get; private set; } = [];
    [ObservableProperty] public partial string Summary { get; private set; } = "";
    [ObservableProperty] public partial string? TruncatedNotice { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveDetail))]
    public partial ModDetailsViewModel? ActiveDetail { get; private set; }

    public bool HasActiveDetail => ActiveDetail is not null;
    public bool IsFilteredEmpty => Results.Count == 0;
    public bool HasTruncatedNotice => !string.IsNullOrEmpty(TruncatedNotice);

    internal ConflictResultsViewModel(ModConflictReport report, WorkspaceViewModel workspace) {
        _report = report;
        _workspace = workspace;
        Summary = $"已检查 {report.CheckedCount} 个已启用 Mod，发现 {report.Conflicts.Count} 处同路径资源冲突";
        Filter();
    }

    partial void OnSearchChanged(string? value) => Filter();

    partial void OnTruncatedNoticeChanged(string? value) => OnPropertyChanged(nameof(HasTruncatedNotice));

    private void Filter() {
        var query = Search?.Trim() ?? "";
        var matched = query.Length == 0
            ? _report.Conflicts
            : _report.Conflicts.Where(entry =>
                entry.ResourcePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.Mods.Any(mod =>
                    mod.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    mod.Name.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();

        if (matched.Count > DisplayLimit) {
            Results = matched.Take(DisplayLimit).ToArray();
            TruncatedNotice = $"仅显示前 {DisplayLimit} 条（共匹配 {matched.Count} 条），可通过上方搜索框缩小范围。";
        } else {
            Results = matched;
            TruncatedNotice = null;
        }
    }

    [RelayCommand]
    private void OpenModDetail(ModItem? item) {
        if (item is null)
            return;

        ActiveDetail?.Dispose();
        var details = new ModDetailsViewModel(item, _workspace);
        ActiveDetail = details;
        _ = details.LoadPreviewAsync();
    }

    [RelayCommand]
    private void BackToList() {
        ActiveDetail?.Dispose();
        ActiveDetail = null;
    }

    public void Dispose() {
        ActiveDetail?.Dispose();
        ActiveDetail = null;
    }
}
