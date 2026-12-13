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
using LytVpk.Avalonia.Animation;
using LytVpk.Avalonia.ViewModels;
using System.ComponentModel;
using KeyFrameAnimation = Avalonia.Animation.Animation;

namespace LytVpk.Avalonia.Views;

public partial class WorkshopPage : UserControl {
    private const double MinTileWidth = 211;
    private const double TileSpacing = 12;

    private readonly MyPageTransition _transition = new();
    private CancellationTokenSource? _navigation;
    private WorkshopViewModel? _workshop;
    private string? _detailId;

    public WorkshopPage() {
        InitializeComponent();
        Loaded += (_, _) => ObserveWorkshop(DataContext as WorkshopViewModel);
        Unloaded += (_, _) => ObserveWorkshop(null);
        DataContextChanged += (_, _) => {
            if (IsLoaded)
                ObserveWorkshop(DataContext as WorkshopViewModel);
        };
    }

    private void ObserveWorkshop(WorkshopViewModel? workshop) {
        _navigation?.Cancel();
        if (_workshop is not null)
            _workshop.PropertyChanged -= OnWorkshopChanged;
        _workshop = workshop;
        _detailId = workshop?.Detail?.Id;
        if (workshop is not null) {
            ListScroll.IsVisible = !workshop.HasDetail;
            DetailPage.IsVisible = workshop.HasDetail;
            workshop.PropertyChanged += OnWorkshopChanged;
        }
    }

    private void OnWorkshopChanged(object? sender, PropertyChangedEventArgs args) {
        if (sender is not WorkshopViewModel workshop)
            return;

        if (args.PropertyName == nameof(WorkshopViewModel.Results) && !workshop.HasDetail)
            ListScroll.ScrollToHome();

        // A preview, author or description update belongs to the current item.
        if (args.PropertyName == nameof(WorkshopViewModel.Detail) && _detailId != workshop.Detail?.Id) {
            var wasDetail = _detailId is not null;
            _detailId = workshop.Detail?.Id;
            DetailScroll.ScrollToHome();
            ShowRawDescription.IsChecked = false;
            if (!wasDetail && workshop.HasDetail)
                Navigate(true);
        }
    }

    private void OnBackClick(object? sender, RoutedEventArgs args) => Navigate(false);

    private async void Navigate(bool forward) {
        _navigation?.Cancel();
        using var navigation = new CancellationTokenSource();
        _navigation = navigation;
        try {
            if (forward) {
                await _transition.Start(ListScroll, DetailPage, true, navigation.Token);
            } else {
                // BackCommand clears the preview and description, so fade the intact page first.
                await _transition.Start(DetailPage, null, false, navigation.Token);
                if (navigation.IsCancellationRequested)
                    return;
                _workshop?.BackCommand.Execute(null);
                await _transition.Start(null, ListScroll, false, navigation.Token);
            }
        } catch (OperationCanceledException) when (navigation.IsCancellationRequested) { } finally {
            if (_navigation == navigation)
                _navigation = null;
        }
    }

    private void OnResultsLoaded(object? sender, RoutedEventArgs args) => UpdateColumns(WorkshopResults.Bounds.Width);

    private void OnResultsSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateColumns(args.NewSize.Width);

    private void UpdateColumns(double width) {
        if (WorkshopResults.ItemsPanelRoot is not UniformGrid grid || width <= 0)
            return;

        var columns = Math.Max(1, (int)Math.Floor((width + TileSpacing) / (MinTileWidth + TileSpacing)));
        if (grid.Columns != columns)
            grid.Columns = columns;
    }

    private async void OnTileLoaded(object? sender, RoutedEventArgs args) {
        if (sender is not Button tile || tile.FindAncestorOfType<ContentPresenter>() is not { } container)
            return;

        var index = WorkshopResults.IndexFromContainer(container);
        if (index is < 0 or >= 12)
            return;

        using var lifetime = new CancellationTokenSource();
        void OnUnloaded(object? _, RoutedEventArgs e) => lifetime.Cancel();

        tile.Unloaded += OnUnloaded;
        try {
            var entrance = new KeyFrameAnimation {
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
        } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { } finally {
            tile.Unloaded -= OnUnloaded;
        }
    }
}