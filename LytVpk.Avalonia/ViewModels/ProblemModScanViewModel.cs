using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class SelectableFixedMod(ModItem item, Action onChanged) : ObservableObject {
    public ModItem Item { get; } = item;

    [ObservableProperty]
    public partial bool IsFixed { get; set; }

    partial void OnIsFixedChanged(bool value) => onChanged();
}

internal sealed partial class ProblemModScanViewModel : ObservableObject {
    private readonly WorkspaceViewModel _workspace;
    private readonly List<SelectableFixedMod> _allFixedCandidates = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SelectableFixedMod> FilteredMods { get; private set; } = [];
    [ObservableProperty] public partial int FixedCount { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSetup), nameof(IsRunning), nameof(IsFinished), nameof(StepTitle), nameof(EnabledCountText), nameof(DisabledCountText), nameof(FixedSummaryText), nameof(HasFixedMods))]
    public partial ProblemScanSession? Session { get; private set; }
    [ObservableProperty] public partial string? ErrorMessage { get; private set; }
    [ObservableProperty] public partial bool IsBusy { get; private set; }

    public bool IsSetup => Session is null || (!Session.Active && Session.Status == ProblemScanStatus.Idle);
    public bool IsRunning => Session is { Active: true };
    public bool IsFinished => Session is { Active: false } s && s.Status != ProblemScanStatus.Idle;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool HasFixedMods => Session is { FixedMods.Length: > 0 };
    public string StepTitle => Session switch {
        { Active: true, Phase: ProblemScanPhase.FixedBaseline } => "第 1 步 · 验证固定 Mod",
        { Active: true, Phase: ProblemScanPhase.CandidateAlone } => $"第 {Session.Step} 步 · 独立验证候选 Mod",
        { Active: true } => $"第 {Session.Step} 步（预计约 {Session.TotalStepsEstimate} 步）",
        { Status: ProblemScanStatus.Found } => "已定位问题 Mod",
        { Status: ProblemScanStatus.ConflictWithFixed } => "已定位与固定 Mod 冲突",
        { Status: ProblemScanStatus.FixedProblem } => "问题出在固定 Mod 中",
        { Status: ProblemScanStatus.Restored } => "已取消并恢复",
        { Status: ProblemScanStatus.Inconclusive } => "未能复现问题",
        _ => "问题 Mod 排查"
    };
    public string EnabledCountText => Session is null ? "" : $"{Session.CurrentEnabled.Length} 个";
    public string DisabledCountText => Session is null ? "" : $"{Math.Max(0, Session.AllManaged.Length - Session.CurrentEnabled.Length)} 个";
    public string FixedSummaryText => Session is { FixedMods.Length: > 0 } ? $"固定保留：{string.Join("、", Session.FixedMods.Take(4))}" + (Session.FixedMods.Length > 4 ? $" 等 {Session.FixedMods.Length} 个" : "") : "";
    public bool HasSuspect => !string.IsNullOrEmpty(Session?.SuspectMod);
    public int TotalCandidateCount => _allFixedCandidates.Count;
    public bool CanStart => _allFixedCandidates.Count >= 2 && !IsBusy;

    internal ProblemModScanViewModel(WorkspaceViewModel workspace) {
        _workspace = workspace;
        var saved = workspace.State.ProblemScan;
        if (saved is { Active: true } && workspace.Addons is { } addons && Files.PathComparer.Equals(saved.Root, addons)) {
            Session = saved;
        } else {
            LoadCandidates();
        }
    }

    partial void OnSearchChanged(string? value) => Filter();
    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanStart));

    private void LoadCandidates() {
        _allFixedCandidates.Clear();
        foreach (var item in _workspace.Mods.Items
            .Where(item => item.Location == ModLocation.Addons && item.Warning is null)
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)) {
            _allFixedCandidates.Add(new SelectableFixedMod(item, RefreshFixedCount));
        }
        OnPropertyChanged(nameof(TotalCandidateCount));
        OnPropertyChanged(nameof(CanStart));
        RefreshFixedCount();
        Filter();
    }

    private void RefreshFixedCount() => FixedCount = _allFixedCandidates.Count(m => m.IsFixed);

    private void Filter() {
        var query = Search?.Trim() ?? "";
        FilteredMods = query.Length == 0
            ? _allFixedCandidates.ToArray()
            : _allFixedCandidates.Where(m =>
                m.Item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                m.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    [RelayCommand]
    private async Task StartScanAsync() {
        if (!CanStart)
            return;

        ErrorMessage = null;
        IsBusy = true;
        try {
            var root = _workspace.RequireAddons();
            var fixedNames = _allFixedCandidates.Where(m => m.IsFixed).Select(m => m.Item.Name).ToArray();
            var available = _workspace.Mods.Items.ToArray();
            ProblemScanSession? next = null;

            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "正在开始问题 Mod 排查…", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.Queue, BlocksExit: true),
                async _ => {
                    next = await Task.Run(() => ProblemModScanner.Start(root, available, fixedNames));
                    _workspace.State.SaveProblemScan(next);
                    await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                });

            if (status == TaskRunStatus.Completed && next is not null) {
                Session = next;
                _workspace.SetStatus(next.Message);
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            ErrorMessage = exception.Message;
        } finally {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task ReportStillExistsAsync() => SubmitAsync(true);

    [RelayCommand]
    private Task ReportGoneAsync() => SubmitAsync(false);

    private async Task SubmitAsync(bool stillExists) {
        if (Session is not { Active: true } current || IsBusy)
            return;

        ErrorMessage = null;
        IsBusy = true;
        try {
            ProblemScanSession? next = null;
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "正在切换排查 Mod 分组…", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.Queue, BlocksExit: true),
                async _ => {
                    next = await Task.Run(() => ProblemModScanner.SubmitResult(current, stillExists));
                    _workspace.State.SaveProblemScan(next);
                    await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                });

            if (status == TaskRunStatus.Completed && next is not null) {
                Session = next;
                OnPropertyChanged(nameof(HasSuspect));
                _workspace.SetStatus(next.Message);
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            ErrorMessage = exception.Message;
        } finally {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RestoreAndCancelAsync() {
        if (Session is not { Active: true } current || IsBusy)
            return;

        ErrorMessage = null;
        IsBusy = true;
        try {
            ProblemScanSession? next = null;
            var status = await _workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "正在恢复所有 Mod…", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.Queue, BlocksExit: true),
                async _ => {
                    next = await Task.Run(() => ProblemModScanner.Restore(current));
                    _workspace.State.SaveProblemScan(null);
                    await _workspace.Mods.ScanCoreAsync(CancellationToken.None);
                });

            if (status == TaskRunStatus.Completed && next is not null) {
                Session = next;
                _workspace.SetStatus(next.Message);
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            ErrorMessage = exception.Message;
        } finally {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ResetToSetup() {
        Session = null;
        ErrorMessage = null;
        OnPropertyChanged(nameof(HasSuspect));
        LoadCandidates();
    }

    [RelayCommand]
    private Task LaunchGameAsync() => _workspace.OpenAsync("steam://run/550");
}
