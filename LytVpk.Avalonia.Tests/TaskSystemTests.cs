using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;
using LytVpk.Avalonia.Views;
using Xunit;

namespace LytVpk.Avalonia.Tests;

public class TaskSystemTests {
    private sealed class FakeDesktopDialogs : IDesktopDialogs {
        public Func<string, string, string, Task<bool>>? OnConfirm { get; set; }
        public Func<string, string, Task>? OnShow { get; set; }
        public List<(DesktopNotificationType Type, string Title, string Message)> Notifications { get; } = [];
        public List<(string Title, string Message)> ShownMessages { get; } = [];

        public Task<string?> FolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string[]> OpenAsync(string title, string[] patterns, bool multiple = false) => Task.FromResult(Array.Empty<string>());
        public Task<string?> SaveAsync(string title, string name, string extension) => Task.FromResult<string?>(null);
        public Task ShowAsync(string title, string message) {
            ShownMessages.Add((title, message));
            return OnShow?.Invoke(title, message) ?? Task.CompletedTask;
        }
        public Task ShowModDetailsAsync(ModDetailsViewModel details) => Task.CompletedTask;
        public Task ShowConflictsAsync(ConflictResultsViewModel conflicts) => Task.CompletedTask;
        public Task ShowProblemModScanAsync(ProblemModScanViewModel scanner) => Task.CompletedTask;
        public Task ShowModUpdatesAsync(ModUpdatesViewModel updates) => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string action) =>
            OnConfirm?.Invoke(title, message, action) ?? Task.FromResult(true);
        public Task<string?> EditAsync(string title, string label, string value, string action, bool multiline = false) => Task.FromResult<string?>(null);
        public Task<ServerInput?> EditServerAsync(SavedServer? existing, bool direct) => Task.FromResult<ServerInput?>(null);
        public Task<string?> ReadClipboardAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardAsync(string text) => Task.CompletedTask;
        public void ShowNotification(DesktopNotificationType type, string title, string message) => Notifications.Add((type, title, message));
        public Task OpenExternalAsync(string target) => Task.CompletedTask;
    }

    [Fact]
    public async Task ConcurrentTasksOfDifferentKindsRunSimultaneously() {
        var coordinator = new TaskCoordinator();
        var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = coordinator.RunAsync(
            new TaskOptions(TaskKind.Downloads, "下载中", Key: "dl", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async _ => { started1.SetResult(); await gate1.Task; });
        await started1.Task;

        var t2 = coordinator.RunAsync(
            new TaskOptions(TaskKind.Workshop, "搜索工坊", Key: "ws", Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false),
            async _ => { started2.SetResult(); await gate2.Task; });
        await started2.Task;

        Assert.True(coordinator.Busy);
        Assert.True(coordinator.HasMultipleTasks);
        Assert.True(coordinator.IsDownloadsBusy);
        Assert.True(coordinator.IsWorkshopBusy);
        Assert.True(coordinator.HasBlockingTasks);
        Assert.Equal(2, coordinator.ActiveTasks.Count);

        gate2.SetResult();
        Assert.Equal(TaskRunStatus.Completed, await t2);
        Assert.False(coordinator.IsWorkshopBusy);
        Assert.True(coordinator.IsDownloadsBusy);
        Assert.False(coordinator.HasMultipleTasks);

        gate1.SetResult();
        Assert.Equal(TaskRunStatus.Completed, await t1);
        Assert.False(coordinator.Busy);
        Assert.False(coordinator.HasBlockingTasks);
        Assert.Empty(coordinator.ActiveTasks);
    }

    [Fact]
    public async Task RejectIfRunningRejectsDuplicateKeyAndCoexistsWithQueue() {
        var coordinator = new TaskCoordinator();
        var rejected = new List<string>();
        coordinator.RejectedMessage += rejected.Add;

        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        var first = coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "导出中", Key: "mod-library", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async _ => {
                order.Add("export-start");
                firstStarted.SetResult();
                await releaseFirst.Task;
                order.Add("export-end");
            });
        await firstStarted.Task;

        // Another RejectIfRunning on the same key is rejected immediately.
        var duplicate = await coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "删除中", Key: "mod-library", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            _ => {
                order.Add("should-not-run");
                return Task.CompletedTask;
            });
        Assert.Equal(TaskRunStatus.Rejected, duplicate);
        Assert.Single(rejected);

        // A Queue task on the same key waits in line and runs right after.
        var queued = coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "刷新列表", Key: "mod-library", Conflict: TaskConflictPolicy.Queue, BlocksExit: false),
            _ => {
                order.Add("rescan");
                return Task.CompletedTask;
            });

        Assert.Equal(2, coordinator.ActiveTasks.Count);
        Assert.True(coordinator.ActiveTasks[1].IsWaiting);

        releaseFirst.SetResult();
        Assert.Equal(TaskRunStatus.Completed, await first);
        Assert.Equal(TaskRunStatus.Completed, await queued);
        Assert.Equal(["export-start", "export-end", "rescan"], order);
    }

    [Fact]
    public async Task CancellingQueuedTaskDoesNotBlockFollowingQueuedTasks() {
        var coordinator = new TaskCoordinator();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var executed = new List<string>();

        var t1 = coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "任务 1", Key: "k", Conflict: TaskConflictPolicy.Queue),
            async _ => { executed.Add("1"); firstStarted.SetResult(); await releaseFirst.Task; });
        await firstStarted.Task;

        var t2 = coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "任务 2", Key: "k", Conflict: TaskConflictPolicy.Queue),
            _ => { executed.Add("2"); return Task.CompletedTask; });
        var t3 = coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "任务 3", Key: "k", Conflict: TaskConflictPolicy.Queue),
            _ => { executed.Add("3"); return Task.CompletedTask; });

        var secondItem = coordinator.ActiveTasks.Single(t => t.Message == "任务 2");
        secondItem.Cancel();
        Assert.Equal(TaskRunStatus.Cancelled, await t2);

        releaseFirst.SetResult();
        Assert.Equal(TaskRunStatus.Completed, await t1);
        Assert.Equal(TaskRunStatus.Completed, await t3);
        Assert.Equal(["1", "3"], executed);
    }

    [Fact]
    public async Task ReplacePreviousCancelsOldTaskAndSuppressesItsNotifications() {
        var coordinator = new TaskCoordinator();
        var cancelNotifications = 0;
        var errorNotifications = 0;
        coordinator.TaskCancelled += _ => cancelNotifications++;
        coordinator.TaskFailed += (_, _) => { errorNotifications++; return Task.CompletedTask; };

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = coordinator.RunAsync(
            new TaskOptions(TaskKind.Workshop, "第 1 页", Key: "ws", Conflict: TaskConflictPolicy.ReplacePrevious),
            async token => {
                firstStarted.SetResult();
                try {
                    await Task.Delay(Timeout.Infinite, token);
                } finally {
                    firstCancelled.SetResult();
                }
            });
        await firstStarted.Task;

        var t2 = coordinator.RunAsync(
            new TaskOptions(TaskKind.Workshop, "第 2 页", Key: "ws", Conflict: TaskConflictPolicy.ReplacePrevious),
            _ => Task.CompletedTask);

        Assert.Equal(TaskRunStatus.Completed, await t2);
        await firstCancelled.Task;
        Assert.Equal(TaskRunStatus.Superseded, await t1);
        Assert.Equal(0, cancelNotifications);
        Assert.Equal(0, errorNotifications);
        Assert.Empty(coordinator.ActiveTasks);
    }

    [Fact]
    public async Task FailureCallbackRunsAfterLockReleaseAndTaskRemoval() {
        var coordinator = new TaskCoordinator();
        var busyDuringError = true;
        var blockingDuringError = true;
        var canReacquireDuringError = false;

        coordinator.TaskFailed += async (_, _) => {
            busyDuringError = coordinator.Busy;
            blockingDuringError = coordinator.HasBlockingTasks;
            var probe = await coordinator.RunAsync(
                new TaskOptions(TaskKind.ModLibrary, "后续操作", Key: "mod-library", Conflict: TaskConflictPolicy.RejectIfRunning),
                _ => Task.CompletedTask);
            canReacquireDuringError = probe == TaskRunStatus.Completed;
        };

        var status = await coordinator.RunAsync(
            new TaskOptions(TaskKind.ModLibrary, "失败操作", Key: "mod-library", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            _ => throw new IOException("模拟磁盘错误"));

        Assert.Equal(TaskRunStatus.Failed, status);
        Assert.False(busyDuringError);
        Assert.False(blockingDuringError);
        Assert.True(canReacquireDuringError);
    }

    [Fact]
    public async Task CancelNonBlockingTasksLeavesBlockingTasksRunning() {
        var coordinator = new TaskCoordinator();
        var releaseBlocking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readOnlyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var blocking = coordinator.RunAsync(
            new TaskOptions(TaskKind.Downloads, "下载中", Key: "dl", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
            async token => { blockingStarted.SetResult(); await releaseBlocking.Task.WaitAsync(token); });
        var readOnly = coordinator.RunAsync(
            new TaskOptions(TaskKind.Tools, "模型统计", Key: "models", Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: false),
            async token => { readOnlyStarted.SetResult(); await Task.Delay(Timeout.Infinite, token); });

        await Task.WhenAll(blockingStarted.Task, readOnlyStarted.Task);
        Assert.True(coordinator.HasBlockingTasks);

        coordinator.CancelNonBlockingTasks();
        Assert.Equal(TaskRunStatus.Superseded, await readOnly);
        Assert.False(blocking.IsCompleted);
        Assert.True(coordinator.HasBlockingTasks);

        releaseBlocking.SetResult();
        Assert.Equal(TaskRunStatus.Completed, await blocking);
        Assert.False(coordinator.HasBlockingTasks);
    }

    [Fact]
    public void ActiveTaskCancelAfterDisposeDoesNotThrow() {
        var item = new ActiveTaskItem(1, new TaskOptions(TaskKind.Tools, "测试"));
        item.DisposeCancellation();
        item.Cancel();
        item.DisposeCancellation();
    }

    [Fact]
    public async Task ModRescanQueuesBehindWriteAndCoalescesDuplicateRequests() {
        var tempDir = Directory.CreateTempSubdirectory("lytvpk-rescan-test");
        try {
            var addons = Path.Combine(tempDir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(tempDir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons });
            var desktop = new FakeDesktopDialogs();
            var workspace = new WorkspaceViewModel(state, desktop);

            var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var writeTask = workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "写入中", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
                async _ => {
                    writeStarted.SetResult();
                    await releaseWrite.Task;
                });
            await writeStarted.Task;

            // Multiple rescans requested while a write holds the lock must coalesce to one queued scan.
            var scan1 = workspace.Mods.RequestRescanAsync("刷新 1");
            var scan2 = workspace.Mods.RequestRescanAsync("刷新 2");
            Assert.Same(scan1, scan2);

            releaseWrite.SetResult();
            Assert.Equal(TaskRunStatus.Completed, await writeTask);
            Assert.Equal(TaskRunStatus.Completed, await scan1);
            Assert.False(workspace.IsModLibraryBusy);
        } finally {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DownloadQueueEnqueuedDuringPostDownloadRescanDoesNotBecomeZombie() {
        var tempDir = Directory.CreateTempSubdirectory("lytvpk-download-test");
        try {
            var addons = Path.Combine(tempDir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(tempDir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons });
            var desktop = new FakeDesktopDialogs();
            var workspace = new WorkspaceViewModel(state, desktop);

            var downloadedIds = new List<string>();
            var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            workspace.Downloads.DownloadHandler = (_, item, _, _, _, _) => {
                downloadedIds.Add(item.Id);
                var file = Path.Combine(addons, $"{item.Id}.vpk");
                File.WriteAllText(file, "stub");
                if (item.Id == "1001")
                    firstFinished.TrySetResult();
                if (item.Id == "1002")
                    secondFinished.TrySetResult();
                return Task.FromResult(file);
            };

            // Hold ModLibrary so post-download rescan waits while we enqueue a second item.
            var releaseModLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var modLockStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var modTask = workspace.RunTaskAsync(
                new TaskOptions(TaskKind.ModLibrary, "占用 Mod 库", Key: WorkspaceViewModel.ModLibraryKey,
                    Conflict: TaskConflictPolicy.RejectIfRunning, BlocksExit: true),
                async _ => {
                    modLockStarted.SetResult();
                    await releaseModLock.Task;
                });
            await modLockStarted.Task;

            await workspace.Downloads.EnqueueConfirmedAsync(addons, [new WorkshopItem { Id = "1001", Title = "First" }], false);
            await firstFinished.Task;

            // Give DrainQueueAsync a moment to exit the download task and enter RequestRescanAsync().
            while (workspace.IsDownloadsBusy)
                await Task.Delay(5, TestContext.Current.CancellationToken);

            // Enqueue item #2 while post-download rescan is still queued behind modTask.
            await workspace.Downloads.EnqueueConfirmedAsync(addons, [new WorkshopItem { Id = "1002", Title = "Second" }], false);
            await secondFinished.Task;

            releaseModLock.SetResult();
            await modTask;
            if (workspace.Downloads.ActiveDrainTask is { } drain)
                await drain;

            Assert.Equal(["1001", "1002"], downloadedIds);
            Assert.Empty(workspace.Downloads.ActiveTasks);
            Assert.False(workspace.Downloads.HasActiveTasks);
            Assert.Equal(2, workspace.Downloads.History.Count);
        } finally {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CancelAllDownloadsRecordsQueuedItemsAndClearsQueue() {
        var tempDir = Directory.CreateTempSubdirectory("lytvpk-cancel-download-test");
        try {
            var addons = Path.Combine(tempDir.FullName, "addons");
            Directory.CreateDirectory(addons);
            var state = new StateStore(tempDir.FullName);
            state.SaveSettings(state.Settings with { LastActiveDirectory = addons });
            var desktop = new FakeDesktopDialogs();
            var workspace = new WorkspaceViewModel(state, desktop);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.Downloads.DownloadHandler = async (_, _, _, _, _, token) => {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                return "";
            };

            await workspace.Downloads.EnqueueConfirmedAsync(addons, [
                new WorkshopItem { Id = "2001", Title = "Item 1" },
                new WorkshopItem { Id = "2002", Title = "Item 2" }
            ], false);

            await started.Task;
            Assert.Equal(2, workspace.Downloads.ActiveTasks.Count);

            workspace.Downloads.CancelDownloadsCommand.Execute(null);
            if (workspace.Downloads.ActiveDrainTask is { } drain)
                await drain;

            Assert.Empty(workspace.Downloads.ActiveTasks);
            Assert.False(workspace.Downloads.HasActiveTasks);
            Assert.False(workspace.IsDownloadsBusy);
            Assert.Equal(2, workspace.Downloads.History.Count);
            Assert.All(workspace.Downloads.History, record => Assert.Equal("已取消", record.Status));
        } finally {
            tempDir.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ModalDialogBlocksInteractionWithoutDisablingWorkspace() {
        var window = new MainWindow();
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var workspaceSurface = window.FindControl<Grid>("WorkspaceSurface")!;
            var dialogLayer = window.FindControl<Grid>("DialogLayer")!;
            Assert.True(workspaceSurface.IsEnabled);
            Assert.True(workspaceSurface.IsHitTestVisible);

            var showTask = ((IDesktopDialogs)window).ShowAsync("提示", "测试内容");
            Dispatcher.UIThread.RunJobs();

            Assert.True(dialogLayer.IsVisible);
            Assert.True(workspaceSurface.IsEnabled);
            Assert.False(workspaceSurface.IsHitTestVisible);
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(workspaceSurface));

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            await showTask;
            Dispatcher.UIThread.RunJobs();

            Assert.False(dialogLayer.IsVisible);
            Assert.True(workspaceSurface.IsEnabled);
            Assert.True(workspaceSurface.IsHitTestVisible);
            Assert.NotEqual(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(workspaceSurface));
        } finally {
            window.Close();
        }
    }
}
