using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ToolsViewModel(WorkspaceViewModel workspace) : ObservableObject {
    [RelayCommand]
    private async Task ConflictsAsync() {
        ModConflictReport? report = null;
        var status = await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Tools, "正在运行资源冲突…", Key: "tools-conflicts",
                Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: false),
            async token => {
                workspace.RequireAddons();
                var items = workspace.Mods.Items;
                report = await Task.Run(() => LibraryTools.FindConflicts(items, token), token);
                workspace.SetStatus("资源冲突完成。");
            });

        if (status != TaskRunStatus.Completed || report is null)
            return;

        if (report.Conflicts.Count == 0) {
            await workspace.Desktop.ShowAsync("资源冲突", $"已检查 {report.CheckedCount} 个启用的 Mod，未发现同路径资源。");
            return;
        }

        using var viewModel = new ConflictResultsViewModel(report, workspace);
        await workspace.Desktop.ShowConflictsAsync(viewModel);
    }

    [RelayCommand]
    private async Task ProblemScanAsync() {
        try {
            workspace.RequireAddons();
        } catch (InvalidOperationException exception) {
            workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, "无法开始排查", exception.Message);
            return;
        }
        var scanner = new ProblemModScanViewModel(workspace);
        await workspace.Desktop.ShowProblemModScanAsync(scanner);
    }

    [RelayCommand]
    private Task CheckAsync() => ReportAsync("tools-check", "VPK 完整性检查", token => {
        var root = workspace.RequireAddons();
        var items = workspace.Mods.Items;
        return LibraryTools.CheckMods(root, items, token);
    });

    [RelayCommand]
    private Task ModelsAsync() => ReportAsync("tools-models", "模型面数统计", token => {
        workspace.RequireAddons();
        var items = workspace.Mods.Items;
        return ModelGeometry.Report(items, token);
    });

    [RelayCommand]
    private async Task DumpAsync() {
        string[] dumps = [];
        await workspace.RunActionAsync(async () => {
            dumps = await workspace.Desktop.OpenAsync("选择 MiniDump 文件", ["*.mdmp", "*.dmp"]);
        });
        if (dumps is [var dump])
            await OpenDroppedDumpAsync(dump);
        else
            workspace.SetStatus("已取消打开。");
    }

    internal async Task OpenDroppedDumpAsync(string path) {
        string? result = null;
        var status = await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Tools, "正在读取转储…", Key: "tools-dump",
                Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false),
            async token => {
                result = await Task.Run(() => MiniDumpReport.Read(path, token), token);
                workspace.SetStatus($"已读取转储 · {Path.GetFileName(path)}");
            });

        if (status == TaskRunStatus.Completed && result is not null)
            await workspace.Desktop.ShowAsync("崩溃转储", result);
    }

    private async Task ReportAsync(string key, string title, Func<CancellationToken, string> action) {
        string? result = null;
        var status = await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Tools, $"正在运行{title}…", Key: key,
                Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: false),
            async token => {
                result = await Task.Run(() => action(token), token);
                workspace.SetStatus($"{title}完成。");
            });

        if (status == TaskRunStatus.Completed && result is not null)
            await workspace.Desktop.ShowAsync(title, result);
    }

    [RelayCommand]
    private async Task SnapshotAsync() {
        string? root = null;
        var folder = workspace.State.SnapshotDirectory;
        var confirmed = false;

        await workspace.RunActionAsync(async () => {
            root = workspace.RequireAddons();
            confirmed = await workspace.Desktop.ConfirmAsync("创建 Mod 快照", $"将当前 addons 目录和加载顺序保存到\n{folder}？", "创建");
        });

        if (root is null)
            return;
        if (!confirmed) {
            workspace.SetStatus("已取消创建快照。");
            return;
        }

        await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.ModLibrary, "正在创建 Mod 快照…", Key: WorkspaceViewModel.ModLibraryKey,
                Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async token => {
                var result = await Task.Run(() => LibraryTools.Snapshot(root, folder, token), token);
                workspace.SetStatus($"已保存快照 · {result}");
            });
    }

    [RelayCommand]
    private async Task RestoreAsync() {
        string? snapshot = null;
        string? target = null;

        await workspace.RunActionAsync(async () => {
            var snapshots = await workspace.Desktop.OpenAsync("选择 LytVPK 快照 ZIP", ["*.zip"]);
            if (snapshots is [var selected]) {
                snapshot = selected;
                target = await workspace.Desktop.FolderAsync("选择恢复位置，将创建新目录");
            }
        });

        if (snapshot is null || target is null) {
            workspace.SetStatus("已取消恢复。");
            return;
        }

        string? folder = null;
        var status = await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.Tools, "正在恢复 Mod 快照…", Key: "tools-restore",
                Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async token => {
                folder = await Task.Run(() => LibraryTools.RestoreSnapshot(snapshot, target, token), token);
                workspace.SetStatus($"已恢复快照到 {folder}");
            });

        if (status == TaskRunStatus.Completed && folder is not null)
            await workspace.Desktop.ShowAsync("已恢复快照", folder);
    }

    [RelayCommand]
    private async Task LoadOrderAsync() {
        string? root = null;
        string? order = null;

        var readStatus = await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.ModLibrary, "正在读取加载顺序…", Key: WorkspaceViewModel.ModLibraryKey,
                Conflict: TaskConflictPolicy.Queue, BlocksExit: false),
            async token => {
                root = workspace.RequireAddons();
                order = await Task.Run(() => LibraryTools.GetOrder(root), token);
                if (string.IsNullOrEmpty(order))
                    order = string.Join('\n', workspace.Mods.Items.Where(item => item.Location != ModLocation.Disabled)
                        .Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase));
            });

        if (readStatus != TaskRunStatus.Completed || root is null || order is null)
            return;

        var updated = await workspace.Desktop.EditAsync("编辑加载顺序", "每行一个 VPK 文件名。按从上到下的顺序写入 addonlist.txt。",
            order, "保存", multiline: true);
        if (updated is null) {
            workspace.SetStatus("已取消编辑。");
            return;
        }

        await workspace.RunTaskAsync(
            new TaskOptions(TaskKind.ModLibrary, "正在保存加载顺序…", Key: WorkspaceViewModel.ModLibraryKey,
                Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async token => {
                await Task.Run(() => LibraryTools.SaveOrder(root, updated), token);
                workspace.SetStatus("已保存加载顺序。");
            });
    }
}
