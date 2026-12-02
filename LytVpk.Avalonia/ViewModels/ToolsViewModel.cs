using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ToolsViewModel(WorkspaceViewModel workspace) : ObservableObject {
    [RelayCommand]
    private async Task ConflictsAsync() {
        ModConflictReport? report = null;
        await workspace.RunAsync(TaskScope.ModLibrary, "正在运行资源冲突…", async token => {
            workspace.RequireAddons();
            report = await Task.Run(() => LibraryTools.FindConflicts(workspace.Mods.Items, token), token);
            workspace.SetStatus("资源冲突完成。");
        });

        if (report is null)
            return;

        if (report.Conflicts.Count == 0) {
            await workspace.Desktop.ShowAsync("资源冲突", $"已检查 {report.CheckedCount} 个启用的 Mod，未发现同路径资源。");
            return;
        }

        using var viewModel = new ConflictResultsViewModel(report, workspace);
        await workspace.Desktop.ShowConflictsAsync(viewModel);
    }

    [RelayCommand]
    private Task CheckAsync() => ReportAsync("VPK 完整性检查", token =>
        LibraryTools.CheckMods(workspace.RequireAddons(), workspace.Mods.Items, token));

    [RelayCommand]
    private Task ModelsAsync() => ReportAsync("模型面数统计", token => {
        workspace.RequireAddons();
        return ModelGeometry.Report(workspace.Mods.Items, token);
    });

    [RelayCommand]
    private Task DumpAsync() => workspace.RunAsync("正在打开转储…", async token => {
        var dumps = await workspace.Desktop.OpenAsync("选择 MiniDump 文件", ["*.mdmp", "*.dmp"]);
        if (dumps is [var dump])
            await ShowDumpAsync(dump, token);
        else
            workspace.SetStatus("已取消打开。");
    });

    internal Task OpenDroppedDumpAsync(string path) => workspace.RunAsync("正在读取转储…", token => ShowDumpAsync(path, token));

    private async Task ShowDumpAsync(string path, CancellationToken token) {
        var result = await Task.Run(() => MiniDumpReport.Read(path, token), token);
        workspace.SetStatus($"已读取转储 · {Path.GetFileName(path)}");
        await workspace.Desktop.ShowAsync("崩溃转储", result);
    }

    private Task ReportAsync(string title, Func<CancellationToken, string> action) =>
        workspace.RunAsync(TaskScope.ModLibrary, $"正在运行{title}…", async token => {
            var result = await Task.Run(() => action(token), token);
            workspace.SetStatus($"{title}完成。");
            await workspace.Desktop.ShowAsync(title, result);
        });

    [RelayCommand]
    private Task SnapshotAsync() => workspace.RunAsync(TaskScope.ModLibrary, "正在创建 Mod 快照…", async token => {
        var root = workspace.RequireAddons();
        var folder = workspace.State.SnapshotDirectory;
        if (!await workspace.Desktop.ConfirmAsync("创建 Mod 快照", $"将当前 addons 目录和加载顺序保存到\n{folder}？", "创建")) {
            workspace.SetStatus("已取消创建快照。");
            return;
        }
        var result = await Task.Run(() => LibraryTools.Snapshot(root, folder, token), token);
        workspace.SetStatus($"已保存快照 · {result}");
    });

    [RelayCommand]
    private Task RestoreAsync() => workspace.RunAsync(TaskScope.ModLibrary, "正在打开 Mod 快照…", async token => {
        var snapshots = await workspace.Desktop.OpenAsync("选择 LytVPK 快照 ZIP", ["*.zip"]);
        if (snapshots is not [var snapshot] || await workspace.Desktop.FolderAsync("选择恢复位置，将创建新目录") is not { } target) {
            workspace.SetStatus("已取消恢复。");
            return;
        }
        var folder = await Task.Run(() => LibraryTools.RestoreSnapshot(snapshot, target, token), token);
        workspace.SetStatus($"已恢复快照到 {folder}");
        await workspace.Desktop.ShowAsync("已恢复快照", folder);
    });

    [RelayCommand]
    private Task LoadOrderAsync() => workspace.RunAsync(TaskScope.ModLibrary, "正在读取加载顺序…", async token => {
        var root = workspace.RequireAddons();
        var order = await Task.Run(() => LibraryTools.GetOrder(root), token);
        if (string.IsNullOrEmpty(order))
            order = string.Join('\n', workspace.Mods.Items.Where(item => item.Location != ModLocation.Disabled && !item.Hidden)
                .Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase));
        var updated = await workspace.Desktop.EditAsync("编辑加载顺序", "每行一个 VPK 文件名。按从上到下的顺序写入 addonlist.txt。",
            order, "保存", multiline: true);
        if (updated is null) {
            workspace.SetStatus("已取消编辑。");
            return;
        }
        await Task.Run(() => LibraryTools.SaveOrder(root, updated), token);
        workspace.SetStatus("已保存加载顺序。");
    });
}