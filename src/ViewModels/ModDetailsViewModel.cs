using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModDetailsViewModel : ObservableObject, IDisposable {
    private readonly CancellationTokenSource _lifetime = new();
    private readonly WorkspaceViewModel _workspace;
    private readonly Action<ModItem>? _onItemUpdated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Author), nameof(DirectoryPath), nameof(WorkshopId), nameof(HasWorkshopId),
        nameof(HasTags), nameof(HasDescription), nameof(CanDisable), nameof(CanEnable))]
    public partial ModItem Item { get; private set; }

    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "未知作者" : Item.Author.Trim();
    public string DirectoryPath => Path.GetDirectoryName(Item.Path) ?? Item.Path;
    public string? WorkshopId => WorkshopService.TryParseId(Item.WorkshopId);
    public bool HasWorkshopId => WorkshopId is not null;
    public bool HasTags => Item.Tags.Length > 0;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);
    public bool CanDisable => Item.Location == ModLocation.Addons;
    public bool CanEnable => Item.Location == ModLocation.Disabled;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    public bool HasPreview => Preview is not null;

    internal ModDetailsViewModel(ModItem item, WorkspaceViewModel workspace, Action<ModItem>? onItemUpdated = null) {
        Item = item;
        _workspace = workspace;
        _onItemUpdated = onItemUpdated;
    }

    internal async Task LoadPreviewAsync() {
        var token = _lifetime.Token;
        try {
            var preview = await Task.Run(() => {
                var bytes = ModLibrary.ReadPreview(Item);
                if (bytes is null || token.IsCancellationRequested)
                    return null;

                using var input = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(input, 640);
            }, token);

            if (token.IsCancellationRequested)
                preview?.Dispose();
            else
                Preview = preview;
        } catch (OperationCanceledException) when (token.IsCancellationRequested) { } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                                                                                                         or ArgumentException or InvalidOperationException) { }
    }

    [RelayCommand]
    private Task DisableModAsync() => ChangeLocationAsync(ModLocation.Disabled, "禁用");

    [RelayCommand]
    private Task EnableModAsync() => ChangeLocationAsync(ModLocation.Addons, "启用");

    private async Task ChangeLocationAsync(ModLocation target, string action) {
        try {
            var root = _workspace.RequireAddons();
            var newPath = await Task.Run(() => ModLibrary.ChangeState(root, Item, target));
            await _workspace.Mods.ScanAsync(CancellationToken.None);
            var updated = _workspace.Mods.Items.FirstOrDefault(mod => Files.PathComparer.Equals(mod.Path, newPath))
                ?? Item with { Path = newPath, Location = target };
            Item = updated;
            _onItemUpdated?.Invoke(updated);
            _workspace.SetStatus($"已{action} {updated.Title}。");
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, $"已{action} Mod", updated.Title);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Error, $"{action}失败", exception.Message);
        }
    }

    [RelayCommand]
    private Task OpenFolderAsync() => _workspace.OpenAsync(DirectoryPath);

    [RelayCommand]
    private Task OpenWorkshopAsync() => WorkshopId is { } id
        ? _workspace.OpenAsync(WorkshopService.BrowserUrl(id))
        : Task.CompletedTask;

    [RelayCommand]
    private Task CopyFileNameAsync() => CopyTextAsync("文件名", Item.Name);

    [RelayCommand]
    private Task CopyPathAsync() => CopyTextAsync("文件路径", Item.Path);

    [RelayCommand]
    private Task CopyWorkshopIdAsync() => WorkshopId is { } id
        ? CopyTextAsync("工坊 ID", id)
        : Task.CompletedTask;

    private async Task CopyTextAsync(string label, string text) {
        try {
            await _workspace.Desktop.WriteClipboardAsync(text);
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Success, $"已复制{label}", text);
        } catch (Exception exception) when (exception is InvalidOperationException or IOException) {
            _workspace.Desktop.ShowNotification(DesktopNotificationType.Warning, $"无法复制{label}", exception.Message);
        }
    }

    public void Dispose() {
        _lifetime.Cancel();
        _lifetime.Dispose();
        Preview?.Dispose();
    }
}
