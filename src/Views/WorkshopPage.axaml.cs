using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using KeyFrameAnimation = Avalonia.Animation.Animation;

namespace LytVpk.Avalonia.Views;

public partial class WorkshopPage : UserControl
{
    private const double MinTileWidth = 211;
    private const double TileSpacing = 12;

    public WorkshopPage() => InitializeComponent();

    private void OnResultsLoaded(object? sender, RoutedEventArgs args) => UpdateColumns(WorkshopResults.Bounds.Width);

    private void OnResultsSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateColumns(args.NewSize.Width);

    private void UpdateColumns(double width)
    {
        if (WorkshopResults.ItemsPanelRoot is not UniformGrid grid || width <= 0)
            return;

        var columns = Math.Max(1, (int)Math.Floor((width + TileSpacing) / (MinTileWidth + TileSpacing)));
        if (grid.Columns != columns)
            grid.Columns = columns;
    }

    private async void OnTileLoaded(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button tile || tile.FindAncestorOfType<ContentPresenter>() is not { } container)
            return;

        var index = WorkshopResults.IndexFromContainer(container);
        if (index is < 0 or >= 12)
            return;

        using var lifetime = new CancellationTokenSource();
        void OnUnloaded(object? _, RoutedEventArgs e) => lifetime.Cancel();

        tile.Unloaded += OnUnloaded;
        try
        {
            var entrance = new KeyFrameAnimation
            {
                Duration = TimeSpan.FromMilliseconds(220),
                Delay = TimeSpan.FromMilliseconds(Math.Min(index, 5) * 22),
                FillMode = FillMode.Backward,
                Easing = new CubicEaseOut(),
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0),
                        Setters = { new Setter(Visual.OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 14d) }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1),
                        Setters = { new Setter(Visual.OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) }
                    }
                }
            };
            await entrance.RunAsync(container, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            tile.Unloaded -= OnUnloaded;
        }
    }
}
