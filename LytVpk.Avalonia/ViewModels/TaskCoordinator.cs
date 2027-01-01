using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Sockets;
using System.Security;
using System.Text.Json;

namespace LytVpk.Avalonia.ViewModels;

internal enum TaskKind {
    ModLibrary,
    Workshop,
    Servers,
    Downloads,
    Tools,
    Network
}

internal enum TaskConflictPolicy {
    AllowConcurrent,
    RejectIfRunning,
    ReplacePrevious,
    Queue
}

internal enum TaskRunStatus {
    Completed,
    Cancelled,
    Superseded,
    Rejected,
    Failed
}

internal sealed record TaskOptions(
    TaskKind Kind,
    string Message,
    string? Key = null,
    TaskConflictPolicy Conflict = TaskConflictPolicy.AllowConcurrent,
    bool BlocksExit = false,
    string? ErrorNotificationTitle = null,
    string? BusyMessage = null);

internal sealed partial class ActiveTaskItem : ObservableObject {
    private readonly Lock _cancelLock = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Action<ActiveTaskItem>? _onUpdated;
    private bool _disposed;

    public long Id { get; }
    public TaskKind Kind { get; }
    public string? Key { get; }
    public bool BlocksExit { get; }
    public bool Superseded { get; internal set; }

    internal CancellationToken Token => _cancellation.Token;
    internal bool IsCancellationRequested {
        get {
            lock (_cancelLock)
                return !_disposed && _cancellation.IsCancellationRequested;
        }
    }

    [ObservableProperty] public partial string Message { get; set; }
    [ObservableProperty] public partial bool IsIndeterminate { get; set; } = true;
    [ObservableProperty] public partial double Progress { get; set; }
    [ObservableProperty] public partial bool IsWaiting { get; internal set; }

    public string ScopeLabel => Kind switch {
        TaskKind.ModLibrary => "Mod 管理",
        TaskKind.Workshop => "创意工坊",
        TaskKind.Servers => "服务器",
        TaskKind.Downloads => "下载队列",
        TaskKind.Tools => "工具箱",
        TaskKind.Network => "网络",
        _ => "后台任务"
    };

    internal ActiveTaskItem(long id, TaskOptions options, Action<ActiveTaskItem>? onUpdated = null) {
        Id = id;
        Kind = options.Kind;
        Key = options.Key;
        BlocksExit = options.BlocksExit;
        Message = options.Message;
        _onUpdated = onUpdated;
    }

    internal void SetMessage(string message) {
        Message = message;
        _onUpdated?.Invoke(this);
    }

    internal void Report(TransferProgress transfer) {
        IsIndeterminate = transfer.Total is not > 0;
        Progress = transfer.Percent;
        Message = transfer.Text;
        _onUpdated?.Invoke(this);
    }

    [RelayCommand]
    public void Cancel() {
        lock (_cancelLock) {
            if (_disposed)
                return;
            _cancellation.Cancel();
        }
    }

    internal void DisposeCancellation() {
        lock (_cancelLock) {
            if (_disposed)
                return;
            _disposed = true;
            _cancellation.Dispose();
        }
    }
}

internal sealed class TaskCoordinator {
    private sealed class KeySlot {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public ActiveTaskItem? Current { get; set; }
    }

    private readonly Lock _slotLock = new();
    private readonly Dictionary<string, KeySlot> _slots = new(StringComparer.Ordinal);
    private long _nextId;
    private ActiveTaskItem? _primaryTask;

    public ObservableCollection<ActiveTaskItem> ActiveTasks { get; } = [];
    public ActiveTaskItem? PrimaryTask { get { lock (_slotLock) return _primaryTask; } }
    public bool Busy { get { lock (_slotLock) return ActiveTasks.Count > 0; } }
    public bool HasMultipleTasks { get { lock (_slotLock) return ActiveTasks.Count > 1; } }
    public bool HasBlockingTasks { get { lock (_slotLock) return ActiveTasks.Any(item => item.BlocksExit); } }
    public bool IsModLibraryBusy { get { lock (_slotLock) return ActiveTasks.Any(item => item.Kind == TaskKind.ModLibrary); } }
    public bool IsWorkshopBusy { get { lock (_slotLock) return ActiveTasks.Any(item => item.Kind == TaskKind.Workshop); } }
    public bool IsServersBusy { get { lock (_slotLock) return ActiveTasks.Any(item => item.Kind == TaskKind.Servers); } }
    public bool IsDownloadsBusy { get { lock (_slotLock) return ActiveTasks.Any(item => item.Kind == TaskKind.Downloads); } }
    public bool IsIndeterminate => PrimaryTask?.IsIndeterminate ?? false;
    public double Progress => PrimaryTask?.Progress ?? 0;
    public string CancelPrimaryTip => PrimaryTask is { } primary ? $"取消「{primary.ScopeLabel}」任务" : "取消任务";

    public string? PrimaryStatusText {
        get {
            lock (_slotLock) {
                if (_primaryTask is not { } task)
                    return null;
                var prefix = task.IsWaiting ? "等待中 · " : "";
                var suffix = ActiveTasks.Count > 1 ? $"（另有 {ActiveTasks.Count - 1} 个后台任务）" : "";
                return prefix + task.Message + suffix;
            }
        }
    }

    internal event Action? StateChanged;
    internal event Action<string>? RejectedMessage;
    internal event Action<ActiveTaskItem>? TaskCancelled;
    internal event Func<Exception, string?, Task>? TaskFailed;

    internal bool IsKeyActive(string key) {
        lock (_slotLock)
            return ActiveTasks.Any(item => item.Key == key);
    }

    internal Task<TaskRunStatus> RunAsync(TaskOptions options, Func<CancellationToken, Task> operation) =>
        RunAsync(options, (_, token) => operation(token));

    internal async Task<TaskRunStatus> RunAsync(TaskOptions options, Func<ActiveTaskItem, CancellationToken, Task> operation) {
        if (options.Conflict != TaskConflictPolicy.AllowConcurrent && string.IsNullOrWhiteSpace(options.Key))
            throw new ArgumentException("Non-concurrent task conflict policies require a non-empty Key.", nameof(options));

        KeySlot? slot = options.Key is not null ? GetOrCreateSlot(options.Key) : null;
        var holdsGate = false;

        if (slot is not null && options.Conflict == TaskConflictPolicy.RejectIfRunning) {
            if (!slot.Gate.Wait(0)) {
                RejectedMessage?.Invoke(options.BusyMessage ?? DefaultBusyMessage(options.Kind));
                return TaskRunStatus.Rejected;
            }
            holdsGate = true;
        }

        var task = new ActiveTaskItem(Interlocked.Increment(ref _nextId), options, OnTaskUpdated);

        ActiveTaskItem? previousToCancel = null;
        lock (_slotLock) {
            if (slot is not null && options.Conflict == TaskConflictPolicy.ReplacePrevious) {
                previousToCancel = slot.Current;
                slot.Current = task;
                if (previousToCancel is not null) {
                    previousToCancel.Superseded = true;
                    ActiveTasks.Remove(previousToCancel);
                }
            } else if (slot is not null && options.Conflict == TaskConflictPolicy.RejectIfRunning) {
                slot.Current = task;
            }

            if (slot is not null && options.Conflict == TaskConflictPolicy.Queue && slot.Gate.CurrentCount == 0)
                task.IsWaiting = true;

            ActiveTasks.Add(task);
            if (!task.IsWaiting || _primaryTask is null)
                _primaryTask = task;
        }
        previousToCancel?.Cancel();
        NotifyStateChanged();

        var status = TaskRunStatus.Completed;
        var notifyCancelled = false;
        Exception? failure = null;
        try {
            if (slot is not null && options.Conflict == TaskConflictPolicy.Queue) {
                await slot.Gate.WaitAsync(task.Token);
                holdsGate = true;
                var wasWaiting = false;
                lock (_slotLock) {
                    slot.Current = task;
                    if (task.IsWaiting) {
                        task.IsWaiting = false;
                        _primaryTask = task;
                        wasWaiting = true;
                    }
                }
                if (wasWaiting)
                    NotifyStateChanged();
            }

            await operation(task, task.Token);
            if (task.Superseded)
                status = TaskRunStatus.Superseded;
            else if (task.IsCancellationRequested)
                status = TaskRunStatus.Cancelled;
        } catch (OperationCanceledException) when (task.IsCancellationRequested) {
            status = task.Superseded ? TaskRunStatus.Superseded : TaskRunStatus.Cancelled;
            notifyCancelled = !task.Superseded;
        } catch (Exception exception) when (IsHandledException(exception)) {
            status = task.Superseded ? TaskRunStatus.Superseded : TaskRunStatus.Failed;
            if (!task.Superseded)
                failure = exception;
        } finally {
            lock (_slotLock) {
                if (slot is not null && ReferenceEquals(slot.Current, task))
                    slot.Current = null;

                ActiveTasks.Remove(task);
                if (ReferenceEquals(_primaryTask, task))
                    _primaryTask = ActiveTasks.LastOrDefault(item => !item.IsWaiting) ?? ActiveTasks.LastOrDefault();
            }

            if (holdsGate)
                slot!.Gate.Release();

            task.DisposeCancellation();
            NotifyStateChanged();
        }

        if (notifyCancelled)
            TaskCancelled?.Invoke(task);
        else if (failure is not null && TaskFailed is not null)
            await TaskFailed.Invoke(failure, options.ErrorNotificationTitle);

        return status;
    }

    internal void CancelPrimary() => _primaryTask?.Cancel();

    internal void CancelByKey(string key, bool supersede = false) {
        ActiveTaskItem[] matching;
        lock (_slotLock) {
            matching = ActiveTasks.Where(item => item.Key == key).ToArray();
            if (supersede) {
                if (_slots.TryGetValue(key, out var slot) && slot.Current is not null && matching.Contains(slot.Current))
                    slot.Current = null;
                foreach (var task in matching) {
                    task.Superseded = true;
                    ActiveTasks.Remove(task);
                }
                if (_primaryTask is not null && !ActiveTasks.Contains(_primaryTask))
                    _primaryTask = ActiveTasks.LastOrDefault(item => !item.IsWaiting) ?? ActiveTasks.LastOrDefault();
            }
        }
        foreach (var task in matching)
            task.Cancel();
        if (supersede && matching.Length > 0)
            NotifyStateChanged();
    }

    internal void CancelNonBlockingTasks() {
        ActiveTaskItem[] targets;
        lock (_slotLock)
            targets = ActiveTasks.Where(item => !item.BlocksExit).ToArray();
        foreach (var task in targets) {
            task.Superseded = true;
            task.Cancel();
        }
    }

    private KeySlot GetOrCreateSlot(string key) {
        lock (_slotLock) {
            if (!_slots.TryGetValue(key, out var slot)) {
                slot = new KeySlot();
                _slots[key] = slot;
            }
            return slot;
        }
    }

    private void OnTaskUpdated(ActiveTaskItem task) {
        if (ReferenceEquals(_primaryTask, task))
            NotifyStateChanged();
    }

    private void NotifyStateChanged() {
        if (StateChanged is not { } handler)
            return;
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
            handler();
        else
            Dispatcher.UIThread.Post(handler);
    }

    internal static bool IsHandledException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or FormatException or InvalidOperationException or JsonException or
            TimeoutException or OperationCanceledException or SocketException or Win32Exception or
            ArgumentException or SecurityException;

    private static string DefaultBusyMessage(TaskKind kind) => kind switch {
        TaskKind.ModLibrary => "当前有 Mod 操作正在运行。",
        TaskKind.Workshop => "创意工坊正在加载。",
        TaskKind.Servers => "当前有服务器查询正在运行。",
        TaskKind.Downloads => "当前有下载或解析任务正在运行。",
        TaskKind.Tools => "当前有工具任务正在运行。",
        TaskKind.Network => "当前有网络测速正在运行。",
        _ => "当前任务仍在运行。"
    };
}
