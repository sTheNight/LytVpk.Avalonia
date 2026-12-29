using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lucide.Avalonia;
using LytVpk.Avalonia.Controls;
using LytVpk.Avalonia.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(LytVpk.Avalonia.Tests.TestApp))]

namespace LytVpk.Avalonia.Tests;

public static class TestApp {
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions {
            SupportsWindowPositioning = false,
            UseLogicalDesktopCoordinates = true
        });
}

public class PageLayoutTests {
    [AvaloniaFact]
    public void CardGridKeepsLastRowAlignedAcrossResizes() {
        var grid = new AdaptiveUniformGrid { ColumnSpacing = 12 };
        Assert.Equal(216d, grid.MinItemWidth);
        Assert.Throws<ArgumentException>(() => grid.MinItemWidth = 0);
        for (var i = 0; i < 5; i++)
            grid.Children.Add(new Border { Height = 40 });

        foreach (var (width, columns) in new[] { (964, 4), (595, 2), (180, 1) }) {
            grid.Measure(new Size(width, double.PositiveInfinity));
            grid.Arrange(new Rect(0, 0, width, grid.DesiredSize.Height));
            Assert.Equal(columns, grid.Columns);
            Assert.Equal(grid.Children[0].Bounds.Width, grid.Children[^1].Bounds.Width);
            Assert.Equal(0d, grid.Children[^1].Bounds.Left);
        }
    }

    [AvaloniaFact]
    public void DownloadTabsRenderTheirIcons() {
        var window = new Window { Content = new DownloadsPage(), Width = 650, Height = 600 };
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var tabs = window.GetVisualDescendants().OfType<TabItem>().ToArray();
            Assert.Equal(2, tabs.Length);
            Assert.All(tabs, tab => {
                var icon = Assert.IsType<LucideIcon>(tab.Icon);
                Assert.True(icon.Bounds.Width > 0);
            });
        } finally {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ServerMenusOpenWithCompositorManagedWindowPosition() {
        var window = new Window { Content = new ServersPage(), Width = 650, Height = 600 };
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var buttons = window.GetVisualDescendants().OfType<DropDownButton>().ToArray();
            Assert.Equal(2, buttons.Length);
            foreach (var button in buttons) {
                Assert.NotNull(button.Flyout);
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
                Assert.NotNull(center);
                window.MouseDown(center.Value, MouseButton.Left);
                window.MouseUp(center.Value, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.True(button.Flyout.IsOpen);
                button.Flyout.Hide();
                Dispatcher.UIThread.RunJobs();
            }
        } finally {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(650, false)]
    [InlineData(585, true)]
    public void WorkshopActionsFillAvailableSpaceWithoutClipping(int width, bool wraps) {
        var page = new WorkshopPage();
        var window = new Window { Content = page, Width = width, Height = 600 };
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var detail = page.FindControl<Grid>("DetailPage")!;
            detail.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var actions = detail.GetVisualDescendants().OfType<WrapPanel>()
                .Single(panel => panel.ItemsAlignment == WrapPanelItemsAlignment.StretchAll);
            var first = actions.Children[0].Bounds;
            var last = actions.Children[1].Bounds;
            Assert.True(first.Width > 0);
            Assert.Equal(wraps, last.Top >= first.Bottom);
            Assert.InRange(Math.Abs(first.Width - last.Width), 0, 1);
            Assert.InRange(Math.Abs(actions.Bounds.Width - last.Right), 0, 1);
        } finally {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ModsListVirtualizesItemsInBoundedViewport() {
        var page = new ModsPage();
        var window = new Window { Content = page, Width = 1050, Height = 760 };
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var list = page.GetVisualDescendants().OfType<ListBox>()
                .Single(box => !box.Classes.Contains("modCards"));
            Assert.Equal(global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                ScrollViewer.GetVerticalScrollBarVisibility(list));
            Assert.True(list.Bounds.Height > 0 && list.Bounds.Height < window.Height);

            list.ItemTemplate = null;
            list.ItemsSource = Enumerable.Range(0, 200).Select(i => $"Mod {i}").ToArray();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.IsType<VirtualizingStackPanel>(list.ItemsPanelRoot);
            var realized = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
            Assert.InRange(realized, 1, 50);
        } finally {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WorkshopGridVirtualizesItemsInBoundedViewport() {
        var page = new WorkshopPage();
        var window = new Window { Content = page, Width = 1050, Height = 760 };
        try {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var repeater = page.FindControl<ItemsRepeater>("WorkshopResults")!;
            repeater.IsVisible = true;
            repeater.ItemsSource = Enumerable.Range(1, 50)
                .Select(i => new LytVpk.Avalonia.ViewModels.WorkshopTileViewModel(
                    new LytVpk.Avalonia.Services.WorkshopItem { Id = i.ToString(), Title = $"Workshop Item {i}" }))
                .ToArray();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.IsType<global::Avalonia.Layout.UniformGridLayout>(repeater.Layout);
            var realized = repeater.GetVisualDescendants().OfType<Button>()
                .Count(button => button.Classes.Contains("workshopTile"));
            Assert.InRange(realized, 1, 30);
        } finally {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MainWindowTemplateProvidesTheRequestedCaptionButtons() {
        var window = new MainWindow();
        try {
            var parts = WindowDrawnDecorations.GetTitleBarDecorations(window);
            Assert.Equal(TitleBarDecorations.Title | TitleBarDecorations.MinimizeButton |
                         TitleBarDecorations.MaximizeButton | TitleBarDecorations.CloseButton, parts);

            // Headless has no native title bar. Build the application's decoration template directly.
            var chrome = new WindowDrawnDecorations { Theme = window.WindowDecorationsTheme };
            chrome.ApplyStyling();
            Assert.NotNull(chrome.Template);
            var template = chrome.Template.Build();
            var buttons = template.Result.GetLogicalDescendants().OfType<Button>().Select(b => b.Name);
            Assert.Equal(["PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton"], buttons);
        } finally {
            window.Close();
        }
    }
}
