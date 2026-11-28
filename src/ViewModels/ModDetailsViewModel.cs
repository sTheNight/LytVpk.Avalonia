using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModDetailsViewModel : ObservableObject, IDisposable {
    private readonly CancellationTokenSource _lifetime = new();
    private readonly WorkspaceViewModel _workspace;

    public ModItem Item { get; }
    public string Author { get; }
    public string DirectoryPath { get; }
    public string? WorkshopId { get; }
    public bool HasWorkshopId => WorkshopId is not null;
    public bool HasTags => Item.Tags.Length > 0;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    public bool HasPreview => Preview is not null;

    internal ModDetailsViewModel(ModItem item, WorkspaceViewModel workspace) {
        Item = item;
        _workspace = workspace;
        Author = string.IsNullOrWhiteSpace(item.Author) ? "未知作者" : item.Author.Trim();
        DirectoryPath = Path.GetDirectoryName(item.Path) ?? item.Path;
        WorkshopId = WorkshopService.TryParseId(item.WorkshopId);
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