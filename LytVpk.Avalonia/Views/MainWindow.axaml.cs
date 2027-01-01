using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

public sealed partial class MainWindow : Window, IDesktopDialogs {
    private readonly Dialogs _dialogs;

    public MainWindow() {
        InitializeComponent();
        _dialogs = new(this, WorkspaceSurface, DialogLayer, DialogBackdrop, DialogContent);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    internal void InitializeWorkspace(StateStore state, string[] args) {
        var viewModel = new WorkspaceViewModel(state, this);
        DataContext = viewModel;
        Opened += async (_, _) => await viewModel.InitializeAsync(args);
        Closing += (_, eventArgs) => {
            if (_dialogs.TryDismiss()) {
                eventArgs.Cancel = true;
                return;
            }
            if (!viewModel.HasBlockingTasks) {
                viewModel.CancelNonBlockingTasks();
                return;
            }
            eventArgs.Cancel = true;
            viewModel.SetStatus("请等待文件操作或下载任务结束，或先取消任务。");
        };
    }

    private void OnDragOver(object? sender, DragEventArgs args) {
        if (_dialogs.IsOpen) {
            args.DragEffects = DragDropEffects.None;
            args.Handled = true;
            return;
        }
        if (DataContext is WorkspaceViewModel && GetDumpPath(args) is not null) {
            args.DragEffects = DragDropEffects.Copy;
            args.Handled = true;
        }
    }

    private async void OnDrop(object? sender, DragEventArgs args) {
        if (_dialogs.IsOpen) {
            args.Handled = true;
            return;
        }
        if (DataContext is not WorkspaceViewModel viewModel || GetDumpPath(args) is not { } path)
            return;
        args.Handled = true;
        viewModel.SelectedPage = 4;
        await viewModel.Tools.OpenDroppedDumpAsync(path);
    }

    private static string? GetDumpPath(DragEventArgs args) =>
        (args.DataTransfer.TryGetFiles() ?? []).Select(file => file.TryGetLocalPath())
            .OfType<string>().FirstOrDefault(path => Path.GetExtension(path).ToLowerInvariant() is ".mdmp" or ".dmp");

    async Task<string?> IDesktopDialogs.FolderAsync(string title) {
        var selected = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return selected.FirstOrDefault()?.TryGetLocalPath();
    }

    async Task<string[]> IDesktopDialogs.OpenAsync(string title, string[] patterns, bool multiple) {
        var selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
            Title = title,
            AllowMultiple = multiple,
            FileTypeFilter = [new FilePickerFileType("支持的文件") { Patterns = patterns }]
        });
        return selected.Select(item => item.TryGetLocalPath()).OfType<string>().ToArray();
    }

    async Task<string?> IDesktopDialogs.SaveAsync(string title, string name, string extension) {
        var result = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions {
            Title = title,
            SuggestedFileName = name,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = [$"*.{extension}"] }]
        });
        return result?.TryGetLocalPath();
    }

    Task IDesktopDialogs.ShowAsync(string title, string message) => _dialogs.ShowAsync(title, message);

    Task IDesktopDialogs.ShowModDetailsAsync(ModDetailsViewModel details) =>
        _dialogs.ShowModDetailsAsync(details);

    Task IDesktopDialogs.ShowConflictsAsync(ConflictResultsViewModel conflicts) =>
        _dialogs.ShowConflictsAsync(conflicts);

    Task IDesktopDialogs.ShowProblemModScanAsync(ProblemModScanViewModel scanner) =>
        _dialogs.ShowProblemModScanAsync(scanner);

    Task IDesktopDialogs.ShowModUpdatesAsync(ModUpdatesViewModel updates) =>
        _dialogs.ShowModUpdatesAsync(updates);

    Task<bool> IDesktopDialogs.ConfirmAsync(string title, string message, string action) =>
        _dialogs.ConfirmAsync(title, message, action);

    Task<string?> IDesktopDialogs.EditAsync(string title, string label, string value, string action, bool multiline) =>
        _dialogs.EditAsync(title, label, value, action, multiline);

    Task<ServerInput?> IDesktopDialogs.EditServerAsync(SavedServer? existing, bool direct) =>
        _dialogs.ServerAsync(existing, direct);

    async Task<string?> IDesktopDialogs.ReadClipboardAsync() =>
        Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;

    async Task IDesktopDialogs.WriteClipboardAsync(string text) {
        var clipboard = Clipboard ?? throw new InvalidOperationException("无法访问系统剪贴板。");
        await clipboard.SetTextAsync(text);
    }

    void IDesktopDialogs.ShowNotification(DesktopNotificationType type, string title, string message) {
        var (severity, seconds) = type switch {
            DesktopNotificationType.Success => (NotificationType.Success, 3),
            DesktopNotificationType.Warning => (NotificationType.Warning, 5),
            DesktopNotificationType.Error => (NotificationType.Error, 6),
            _ => (NotificationType.Information, 3)
        };
        Notifications.Show(new Notification(title, message, severity, TimeSpan.FromSeconds(seconds)));
    }

    Task IDesktopDialogs.OpenExternalAsync(string target) =>
        ExternalLauncher.OpenAsync(this, target);
}