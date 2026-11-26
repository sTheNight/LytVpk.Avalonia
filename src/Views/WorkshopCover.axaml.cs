using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.Views;

public partial class WorkshopCover : UserControl
{
    public static readonly StyledProperty<string?> PreviewUrlProperty =
        AvaloniaProperty.Register<WorkshopCover, string?>(nameof(PreviewUrl));

    private static readonly SemaphoreSlim LoadSlots = new(5);
    private CancellationTokenSource? _request;

    public WorkshopCover() => InitializeComponent();

    public string? PreviewUrl
    {
        get => GetValue(PreviewUrlProperty);
        set => SetValue(PreviewUrlProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PreviewUrlProperty && this.IsAttachedToVisualTree())
            Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _request?.Cancel();
        ReplaceImage(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Refresh()
    {
        _request?.Cancel();
        ReplaceImage(null);
        if (!string.IsNullOrWhiteSpace(PreviewUrl))
            _ = LoadAsync(PreviewUrl);
    }

    private async Task LoadAsync(string url)
    {
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            await LoadSlots.WaitAsync(request.Token);
            try
            {
                var bitmap = await WorkshopService.LoadPreviewAsync(url, 256, request.Token);
                if (request.IsCancellationRequested)
                    bitmap?.Dispose();
                else
                    ReplaceImage(bitmap);
            }
            finally { LoadSlots.Release(); }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_request, request))
                _request = null;
        }
    }

    private void ReplaceImage(Bitmap? bitmap)
    {
        var previous = CoverImage.Source as Bitmap;
        CoverImage.Source = bitmap;
        CoverImage.Opacity = bitmap is null ? 0 : 1;
        previous?.Dispose();
    }
}
