using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class ModDetailsViewModel(ModItem item) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();

    public ModItem Item { get; } = item;
    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "未注明" : Item.Author;
    public bool HasTags => Item.Tags.Length > 0;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial Bitmap? Preview { get; private set; }
    public bool HasPreview => Preview is not null;

    internal async Task LoadPreviewAsync()
    {
        var token = _lifetime.Token;
        try
        {
            var preview = await Task.Run(() =>
            {
                var bytes = ModLibrary.ReadPreview(Item);
                if (bytes is null || token.IsCancellationRequested)
                    return null;

                using var input = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(input, 480);
            }, token);

            if (token.IsCancellationRequested)
                preview?.Dispose();
            else
                Preview = preview;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                           or ArgumentException or InvalidOperationException) { }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        Preview?.Dispose();
    }
}
