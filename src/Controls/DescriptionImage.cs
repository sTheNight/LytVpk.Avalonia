using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Lucide.Avalonia;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.Controls;

internal sealed class DescriptionImage : Panel
{
    private static readonly SemaphoreSlim LoadSlots = new(4);

    private readonly Uri _uri;
    private readonly Uri? _link;
    private readonly Border _placeholder;
    private readonly TextBlock _placeholderText;
    private readonly Button _retryButton;
    private CancellationTokenSource? _request;
    private Bitmap? _bitmap;
    private Image? _image;

    internal DescriptionImage(Uri uri, Uri? link = null)
    {
        _uri = uri;
        _link = link;

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Top;
        Background = Brushes.Transparent;

        _placeholderText = new TextBlock
        {
            Text = "正在加载图片…",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        _placeholderText[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var placeholderIcon = new LucideIcon { Kind = LucideIconKind.Image, Size = 16 };
        placeholderIcon[!LucideIcon.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        _placeholder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6),
            CornerRadius = new CornerRadius(4),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { placeholderIcon, _placeholderText }
            }
        };
        _placeholder[!Border.BackgroundProperty] = this.GetResourceObservable("SurfaceBrush").ToBinding();

        var retryIcon = new LucideIcon { Kind = LucideIconKind.RefreshCw, Size = 14 };
        _retryButton = new Button
        {
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { retryIcon, new TextBlock { Text = "图片加载失败，点击重试", FontSize = 12 } }
            }
        };
        _retryButton.Click += async (_, _) => await LoadAsync();

        Children.Add(_placeholder);
        Children.Add(_retryButton);

        ToolTip.SetTip(this, (link ?? uri).AbsoluteUri);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_bitmap is null && _request is null)
            _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _request?.Cancel();
        _request = null;
        if (_image is not null)
        {
            Children.Remove(_image);
            _image = null;
        }
        _bitmap?.Dispose();
        _bitmap = null;
        _placeholder.IsVisible = true;
        _retryButton.IsVisible = false;
        Cursor = Cursor.Default;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_bitmap is null || e.InitialPressMouseButton != MouseButton.Left)
            return;

        var target = _link ?? _uri;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target.AbsoluteUri, UseShellExecute = true });
            e.Handled = true;
        }
        catch (Exception) { }
    }

    private async Task LoadAsync()
    {
        if (_request is not null)
            return;

        using var request = new CancellationTokenSource();
        _request = request;
        _placeholder.IsVisible = true;
        _placeholderText.Text = "正在加载图片…";
        _retryButton.IsVisible = false;

        try
        {
            await LoadSlots.WaitAsync(request.Token);
            try
            {
                var bitmap = await WorkshopService.LoadPreviewAsync(_uri.AbsoluteUri, 0, request.Token);
                if (request.IsCancellationRequested)
                {
                    bitmap?.Dispose();
                    return;
                }

                if (bitmap is null)
                {
                    _placeholder.IsVisible = false;
                    _retryButton.IsVisible = true;
                    return;
                }

                _bitmap = bitmap;
                var image = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly,
                    MaxWidth = bitmap.PixelSize.Width,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Opacity = 0,
                    Transitions = new Transitions
                    {
                        new DoubleTransition
                        {
                            Property = OpacityProperty,
                            Duration = TimeSpan.FromMilliseconds(180),
                            Easing = new CubicEaseOut()
                        }
                    }
                };
                AutomationProperties.SetName(image, "简介图片");
                _image = image;
                _placeholder.IsVisible = false;
                _retryButton.IsVisible = false;
                Children.Add(image);
                Cursor = new Cursor(StandardCursorType.Hand);
                image.Opacity = 1;
            }
            finally
            {
                LoadSlots.Release();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_request, request))
                _request = null;
        }
    }
}
