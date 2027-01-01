using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;
using KeyFrameAnimation = Avalonia.Animation.Animation;

namespace LytVpk.Avalonia.Views;

internal sealed class Dialogs {
    private const double ExpandedScale = 1.05;

    private readonly Window _owner;
    private readonly Panel _workspace;
    private readonly Panel _layer;
    private readonly Border _backdrop;
    private readonly ContentControl _host;
    private readonly SemaphoreSlim _gate = new(1);
    private Action? _dismiss;
    private bool _dismissOnBackdrop;

    internal bool IsOpen => _dismiss is not null;

    internal Dialogs(Window owner, Panel workspace, Panel layer, Border backdrop, ContentControl host) {
        _owner = owner;
        _workspace = workspace;
        _layer = layer;
        _backdrop = backdrop;
        _host = host;
        _layer.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        _layer.AddHandler(InputElement.PointerPressedEvent, OnBackdropPointerPressed, RoutingStrategies.Bubble);
    }

    internal bool TryDismiss() {
        if (_dismiss is not { } dismiss)
            return false;
        dismiss();
        return true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs args) {
        if (args.Key == Key.Escape && TryDismiss())
            args.Handled = true;
    }

    private void OnBackdropPointerPressed(object? sender, PointerPressedEventArgs args) {
        if (!_dismissOnBackdrop || !IsOpen)
            return;
        if (_host.Content is Visual card && args.Source is Visual source &&
            (ReferenceEquals(card, source) || card.IsVisualAncestorOf(source)))
            return;
        if (TryDismiss())
            args.Handled = true;
    }

    internal async Task<ServerInput?> ServerAsync(SavedServer? existing, bool direct) {
        var address = new TextBox { Text = existing?.Address, PlaceholderText = "例如 127.0.0.1:27015" };
        var name = new TextBox { Text = existing?.Name, PlaceholderText = "服务器名称" };
        var weight = new NumericUpDown {
            Minimum = int.MinValue, Maximum = int.MaxValue, Value = existing?.Weight ?? 0,
            FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left
        };
        if (direct && _owner.Clipboard is { } clipboard) {
            var text = (await clipboard.TryGetTextAsync())?.Trim();
            if (!string.IsNullOrEmpty(text) && (text.Contains('.') || text.Contains(':') ||
                text.Equals("localhost", StringComparison.OrdinalIgnoreCase))) {
                try { address.Text = ServerAddress.Parse(text).Value; } catch (FormatException) { }
            }
        }
        var fields = new StackPanel { Spacing = 8 };
        if (!direct) {
            fields.Children.Add(new TextBlock { Text = "名称" });
            fields.Children.Add(name);
        }
        fields.Children.Add(new TextBlock { Text = "服务器地址" });
        fields.Children.Add(address);
        if (!direct) {
            fields.Children.Add(new TextBlock { Text = "排序权重" });
            fields.Children.Add(weight);
        }

        return await OpenAsync<ServerInput?>(direct ? "IP 直连" : existing is null ? "添加服务器" : "编辑服务器",
            fields, direct ? "连接" : "保存",
            () => new(name.Text ?? "", address.Text ?? "", (int)(weight.Value ?? 0)),
            direct ? address : name, true);
    }

    internal Task ShowAsync(string title, string message) =>
        OpenAsync(title, Detail(message), "关闭", () => true, null, false);

    internal Task ShowModDetailsAsync(ModDetailsViewModel details) {
        var view = new ModDetailsView { DataContext = details };
        return OpenCustomAsync("Mod 详情", view, width: 640, focus: view.PrimaryFocusTarget,
            dismissOnBackdrop: true, bindClose: close => view.CloseRequested += close,
            unbindClose: close => view.CloseRequested -= close);
    }

    internal Task ShowConflictsAsync(ConflictResultsViewModel conflicts) {
        var view = new ConflictResultsView { DataContext = conflicts };
        return OpenCustomAsync("资源冲突", view, width: 680, focus: view.PrimaryFocusTarget,
            dismissOnBackdrop: true, bindClose: close => view.CloseRequested += close,
            unbindClose: close => view.CloseRequested -= close);
    }

    internal Task ShowProblemModScanAsync(ProblemModScanViewModel scanner) {
        var view = new ProblemModScanView { DataContext = scanner };
        return OpenCustomAsync("问题 Mod 排查", view, width: 660, focus: view.PrimaryFocusTarget,
            dismissOnBackdrop: false, bindClose: close => view.CloseRequested += close,
            unbindClose: close => view.CloseRequested -= close);
    }

    internal Task ShowModUpdatesAsync(ModUpdatesViewModel updates) {
        var view = new ModUpdatesView { DataContext = updates };
        return OpenCustomAsync("工坊 Mod 更新", view, width: 700, focus: view.PrimaryFocusTarget,
            dismissOnBackdrop: true,
            bindClose: close => {
                view.CloseRequested += close;
                updates.CloseRequested += close;
            },
            unbindClose: close => {
                view.CloseRequested -= close;
                updates.CloseRequested -= close;
            });
    }

    internal Task<bool> ConfirmAsync(string title, string message, string action) =>
        OpenAsync(title, Detail(message), action, () => true, null, true);

    internal Task<string?> EditAsync(string title, string label, string value, string action,
        bool multiline = false) {
        var input = new TextBox {
            Text = value, PlaceholderText = label, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 220 : 36, MaxHeight = multiline ? 360 : double.PositiveInfinity
        };
        var fields = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input } };
        return OpenAsync<string?>(title, fields, action, () => input.Text ?? "", input, true, !multiline);
    }

    private static Control Detail(string message) => new ScrollViewer {
        MaxHeight = 385,
        Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
    };

    private async Task OpenCustomAsync(string accessibleTitle, Control content, double width, Control? focus,
        bool dismissOnBackdrop, Action<Action> bindClose, Action<Action> unbindClose) {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Close() => completion.TrySetResult(true);
        bindClose(Close);
        try {
            await ShowCardAsync(accessibleTitle, content, width, cornerRadius: 8, focus,
                dismissOnBackdrop, completion, Close);
        } finally {
            unbindClose(Close);
        }
    }

    private Task<T> OpenAsync<T>(string title, Control body, string action,
        Func<T> result, Control? focus, bool cancel, bool useDefault = true) {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var primary = new Button { Content = action, IsDefault = useDefault, Classes = { "accent", "dialogAction" } };
        var buttons = new UniformGrid {
            Columns = cancel ? 2 : 1,
            ColumnSpacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        if (cancel) {
            var close = new Button { Content = "取消", Classes = { "dialogAction" } };
            close.Click += (_, _) => TryDismiss();
            buttons.Children.Add(close);
        }
        buttons.Children.Add(primary);
        primary.Click += (_, _) => {
            if (!completion.Task.IsCompleted)
                completion.TrySetResult(result());
        };
        var content = new StackPanel {
            Children =
            {
                new StackPanel
                {
                    Margin = new Thickness(24), Spacing = 16,
                    Children = { new TextBlock { Text = title, Classes = { "sectionTitle" } }, body }
                },
                new Border { Classes = { "dialogFooter" }, Child = buttons }
            }
        };
        return ShowCardAsync(title, content, width: 520, cornerRadius: 8, focus ?? primary,
            dismissOnBackdrop: false, completion, () => completion.TrySetResult(default!));
    }

    private async Task<T> ShowCardAsync<T>(string accessibleTitle, Control content, double width, double cornerRadius,
        Control? focus, bool dismissOnBackdrop, TaskCompletionSource<T> completion, Action dismiss) {
        await _gate.WaitAsync();
        var previousFocus = _owner.FocusManager?.GetFocusedElement();
        var scale = new ScaleTransform(ExpandedScale, ExpandedScale);
        var card = new Border {
            Width = width,
            CornerRadius = new CornerRadius(cornerRadius),
            ClipToBounds = true,
            Opacity = 0,
            RenderTransform = scale,
            RenderTransformOrigin = RelativePoint.Center,
            BoxShadow = BoxShadows.Parse("0 12 42 0 #50000000"),
            Classes = { "card" },
            Child = content
        };
        AutomationProperties.SetName(card, accessibleTitle);
        _dismiss = dismiss;
        _dismissOnBackdrop = dismissOnBackdrop;
        card.Loaded += (_, _) => {
            focus?.Focus();
            if (focus is TextBox input)
                input.SelectAll();
        };

        var previousTabNavigation = KeyboardNavigation.GetTabNavigation(_workspace);
        using var entranceCancellation = new CancellationTokenSource();
        try {
            _workspace.IsHitTestVisible = false;
            KeyboardNavigation.SetTabNavigation(_workspace, KeyboardNavigationMode.None);
            _host.Content = card;
            _layer.IsVisible = true;
            var entrance = AnimateAsync(card, scale, opening: true, entranceCancellation.Token);
            var value = await completion.Task;

            _host.IsHitTestVisible = false;
            // Keep the current frame if dismissal interrupts the entrance.
            var frame = (card.Opacity, scale.ScaleX, scale.ScaleY, BackdropOpacity: _backdrop.Opacity);
            entranceCancellation.Cancel();
            card.Opacity = frame.Opacity;
            scale.ScaleX = frame.ScaleX;
            scale.ScaleY = frame.ScaleY;
            _backdrop.Opacity = frame.BackdropOpacity;
            try {
                await entrance;
            } catch (OperationCanceledException) when (entranceCancellation.IsCancellationRequested) { }

            await AnimateAsync(card, scale, opening: false, CancellationToken.None);
            return value;
        } finally {
            _dismiss = null;
            _dismissOnBackdrop = false;
            _layer.IsVisible = false;
            _host.Content = null;
            _host.IsHitTestVisible = true;
            _backdrop.Opacity = 0;
            KeyboardNavigation.SetTabNavigation(_workspace, previousTabNavigation);
            _workspace.IsHitTestVisible = true;
            previousFocus?.Focus();
            _gate.Release();
        }
    }

    private Task AnimateAsync(Border card, ScaleTransform scale, bool opening, CancellationToken token) {
        var duration = TimeSpan.FromMilliseconds(opening ? 250 : 167);
        var opacity = opening ? 1d : 0d;
        var targetScale = opening ? 1d : ExpandedScale;
        return Task.WhenAll(
            AnimatePropertiesAsync(card, duration, new SplineEasing(0, 0, 0, 1), token,
                (ScaleTransform.ScaleXProperty, scale.ScaleX, targetScale),
                (ScaleTransform.ScaleYProperty, scale.ScaleY, targetScale)),
            AnimatePropertiesAsync(card, TimeSpan.FromMilliseconds(83), new LinearEasing(), token,
                (Visual.OpacityProperty, card.Opacity, opacity)),
            AnimatePropertiesAsync(_backdrop, duration, new CubicEaseOut(), token,
                (Visual.OpacityProperty, _backdrop.Opacity, opacity)));
    }

    private static Task AnimatePropertiesAsync(Visual target, TimeSpan duration, Easing easing,
        CancellationToken token, params (StyledProperty<double> Property, double Start, double End)[] values) {
        var first = new KeyFrame { Cue = new Cue(0) };
        var last = new KeyFrame { Cue = new Cue(1) };
        foreach (var (property, start, end) in values) {
            first.Setters.Add(new Setter(property, start));
            last.Setters.Add(new Setter(property, end));
        }

        return new KeyFrameAnimation {
            Duration = duration,
            Easing = easing,
            FillMode = FillMode.Forward,
            Children = { first, last }
        }.RunAsync(target, token);
    }
}