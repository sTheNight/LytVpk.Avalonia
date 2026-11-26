using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;

namespace LytVpk.Avalonia.Views;

internal sealed class Dialogs
{
    private readonly Window _owner;
    private readonly Panel _workspace;
    private readonly Border _layer;
    private readonly ContentControl _host;
    private readonly SemaphoreSlim _gate = new(1);
    private Action? _dismiss;

    internal bool IsOpen => _dismiss is not null;

    internal Dialogs(Window owner, Panel workspace, Border layer, ContentControl host)
    {
        _owner = owner;
        _workspace = workspace;
        _layer = layer;
        _host = host;
        _layer.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    internal bool TryDismiss()
    {
        if (_dismiss is not { } dismiss)
            return false;
        dismiss();
        return true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && TryDismiss())
            args.Handled = true;
    }

    internal async Task<ServerInput?> ServerAsync(SavedServer? existing, bool direct)
    {
        var address = new TextBox { Text = existing?.Address, PlaceholderText = "例如 127.0.0.1:27015" };
        var name = new TextBox { Text = existing?.Name, PlaceholderText = "服务器名称" };
        var weight = new NumericUpDown
        {
            Minimum = int.MinValue, Maximum = int.MaxValue, Value = existing?.Weight ?? 0,
            FormatString = "0", Width = 120, HorizontalAlignment = HorizontalAlignment.Left
        };
        if (direct && _owner.Clipboard is { } clipboard)
        {
            var text = (await clipboard.TryGetTextAsync())?.Trim();
            if (!string.IsNullOrEmpty(text) && (text.Contains('.') || text.Contains(':') ||
                text.Equals("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                try { address.Text = ServerAddress.Parse(text).Value; }
                catch (FormatException) { }
            }
        }
        var fields = new StackPanel { Spacing = 8 };
        if (!direct)
        {
            fields.Children.Add(new TextBlock { Text = "名称" });
            fields.Children.Add(name);
        }
        fields.Children.Add(new TextBlock { Text = "服务器地址" });
        fields.Children.Add(address);
        if (!direct)
        {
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

    internal Task<bool> ConfirmAsync(string title, string message, string action) =>
        OpenAsync(title, Detail(message), action, () => true, null, true);

    internal Task<string?> EditAsync(string title, string label, string value, string action,
        bool multiline = false)
    {
        var input = new TextBox
        {
            Text = value, PlaceholderText = label, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinHeight = multiline ? 220 : 36, MaxHeight = multiline ? 360 : double.PositiveInfinity
        };
        var fields = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, input } };
        return OpenAsync<string?>(title, fields, action, () => input.Text ?? "", input, true, !multiline);
    }

    private static Control Detail(string message) => new ScrollViewer
    {
        MaxHeight = 385,
        Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
    };

    private async Task<T> OpenAsync<T>(string title, Control body, string action,
        Func<T> result, Control? focus, bool cancel, bool useDefault = true)
    {
        await _gate.WaitAsync();
        var previousFocus = _owner.FocusManager?.GetFocusedElement();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var primary = new Button { Content = action, MinWidth = 84, IsDefault = useDefault, Classes = { "accent" } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var card = new Border
        {
            Width = 520,
            ClipToBounds = true,
            RenderTransform = new TranslateTransform(),
            BoxShadow = BoxShadows.Parse("0 12 42 0 #50000000"),
            Classes = { "card", "dialogCard" },
            Child = new StackPanel
            {
                Children =
                {
                    new StackPanel
                    {
                        Margin = new Thickness(24), Spacing = 16,
                        Children = { new TextBlock { Text = title, Classes = { "sectionTitle" } }, body }
                    },
                    new Border { Classes = { "dialogFooter" }, Child = buttons }
                }
            }
        };
        AutomationProperties.SetName(card, title);
        _dismiss = () => completion.TrySetResult(default!);
        if (cancel)
        {
            var close = new Button { Content = "取消", MinWidth = 80 };
            close.Click += (_, _) => TryDismiss();
            buttons.Children.Add(close);
        }
        buttons.Children.Add(primary);
        primary.Click += (_, _) => completion.TrySetResult(result());
        card.Loaded += (_, _) =>
        {
            (focus ?? primary).Focus();
            if (focus is TextBox input)
                input.SelectAll();
        };

        try
        {
            _workspace.IsEnabled = false;
            _host.Content = card;
            _layer.IsVisible = true;
            return await completion.Task;
        }
        finally
        {
            _dismiss = null;
            _layer.IsVisible = false;
            _host.Content = null;
            _workspace.IsEnabled = true;
            previousFocus?.Focus();
            _gate.Release();
        }
    }
}
