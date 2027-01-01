using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LytVpk.Avalonia.Services;
using System.Net;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Controls;

public sealed partial class RichDescription : UserControl {
    private static readonly FontFamily CodeFont = new("Consolas, Cascadia Mono, Menlo, DejaVu Sans Mono");
    private bool _rebuildScheduled;

    [GeneratedStyledProperty]
    public partial string? Markup { get; set; }

    [GeneratedStyledProperty]
    public partial bool IsRaw { get; set; }

    [GeneratedStyledProperty]
    public partial IReadOnlyDictionary<string, string>? Translations { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == MarkupProperty || change.Property == IsRawProperty || change.Property == TranslationsProperty)
            ScheduleRebuild();
    }

    private void ScheduleRebuild() {
        if (_rebuildScheduled)
            return;
        _rebuildScheduled = true;
        Dispatcher.UIThread.Post(() => {
            _rebuildScheduled = false;
            Rebuild();
        }, DispatcherPriority.Render);
    }

    private void Rebuild() {
        var raw = Markup ?? "";
        if (IsRaw) {
            Content = new Border {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10),
                BorderThickness = new Thickness(1),
                [!Border.BackgroundProperty] = this.GetResourceObservable("ShellBrush").ToBinding(),
                [!Border.BorderBrushProperty] = this.GetResourceObservable("StrokeBrush").ToBinding(),
                Child = new SelectableTextBlock {
                    Text = raw,
                    FontFamily = CodeFont,
                    FontSize = 13,
                    LineHeight = 20,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            return;
        }

        var decoded = BbCodeParser.NormalizeLineEndings(WebUtility.HtmlDecode(raw) ?? "");
        Content = RenderBlocks(decoded, depth: 0);
    }

    private Control RenderBlocks(string text, int depth) {
        var panel = new StackPanel { Spacing = 10 };
        if (depth >= BbCodeParser.MaxDepth) {
            panel.Children.Add(CreateInlineBlock(text, fontSize: 14, lineHeight: 22));
            return panel;
        }

        var blocks = BbCodeParser.ParseBlocks(text);
        foreach (var block in blocks) {
            switch (block) {
                case HeadingBlock heading: {
                    var control = BuildHeading(heading, panel.Children.Count == 0);
                    panel.Children.Add(AppendTranslation(control, heading.Content));
                    break;
                }
                case QuoteBlock quote:
                    panel.Children.Add(BuildQuote(quote, depth + 1));
                    break;
                case CodeBlock code:
                    panel.Children.Add(BuildCodeBlock(code.Code));
                    break;
                case ListBlock list:
                    panel.Children.Add(BuildList(list, depth + 1));
                    break;
                case SpoilerBlock spoiler:
                    panel.Children.Add(BuildSpoiler(spoiler.Content, depth + 1));
                    break;
                case ImageGroupBlock gallery:
                    panel.Children.Add(BuildImageGroup(gallery));
                    break;
                case DividerBlock:
                    panel.Children.Add(new Separator { Margin = new Thickness(0, 4) });
                    break;
                case ParagraphBlock paragraph:
                    var trimmed = paragraph.Content.Trim('\n');
                    if (!string.IsNullOrWhiteSpace(trimmed)) {
                        var control = CreateInlineBlock(trimmed, fontSize: 14, lineHeight: 22);
                        panel.Children.Add(AppendTranslation(control, trimmed));
                    }
                    break;
            }
        }

        return panel;
    }

    private Control BuildHeading(HeadingBlock heading, bool isFirst) {
        var (fontSize, lineHeight, topMargin) = heading.Level switch {
            1 => (18d, 26d, isFirst ? 0d : 8d),
            2 => (16d, 24d, isFirst ? 0d : 6d),
            _ => (14.5d, 22d, isFirst ? 0d : 4d)
        };

        var textBlock = CreateInlineBlock(heading.Content.Trim(), fontSize, lineHeight, FontWeight.SemiBold);
        if (heading.Level == 1) {
            return new StackPanel {
                Margin = new Thickness(0, topMargin, 0, 2),
                Spacing = 6,
                Children = { textBlock, new Separator { Margin = new Thickness(0) } }
            };
        }

        textBlock.Margin = new Thickness(0, topMargin, 0, 0);
        return textBlock;
    }

    private Control BuildQuote(QuoteBlock quote, int depth) {
        var body = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(quote.Author)) {
            var author = new TextBlock {
                Text = $"{quote.Author} 写道：",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold
            };
            author[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
            body.Children.Add(author);
        }

        body.Children.Add(RenderBlocks(quote.Content.Trim(), depth));

        var accentBar = new Border {
            Width = 3,
            CornerRadius = new CornerRadius(2)
        };
        accentBar[!Border.BackgroundProperty] = this.GetResourceObservable("AccentTextBrush").ToBinding();

        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12
        };
        grid.Children.Add(accentBar);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(1),
            Child = grid
        };
        card[!Border.BackgroundProperty] = this.GetResourceObservable("SurfaceBrush").ToBinding();
        card[!Border.BorderBrushProperty] = this.GetResourceObservable("StrokeBrush").ToBinding();
        return card;
    }

    private Control BuildCodeBlock(string code) {
        var trimmed = code.Trim('\n');
        var border = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(1),
            Child = new SelectableTextBlock {
                Text = trimmed,
                FontFamily = CodeFont,
                FontSize = 13,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap
            }
        };
        border[!Border.BackgroundProperty] = this.GetResourceObservable("ShellBrush").ToBinding();
        border[!Border.BorderBrushProperty] = this.GetResourceObservable("StrokeBrush").ToBinding();
        return border;
    }

    private Control BuildList(ListBlock list, int depth) {
        var stack = new StackPanel { Spacing = 6, Margin = new Thickness(4, 0, 0, 0) };
        for (var i = 0; i < list.Items.Count; i++) {
            var marker = new TextBlock {
                Text = list.Ordered ? $"{i + 1}." : "•",
                FontSize = 14,
                LineHeight = 22,
                FontWeight = list.Ordered ? FontWeight.Medium : FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            };
            marker[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

            var content = RenderBlocks(list.Items[i].Trim(), depth);
            var row = new Grid {
                ColumnDefinitions = new ColumnDefinitions("20,*"),
                ColumnSpacing = 8
            };
            row.Children.Add(marker);
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            stack.Children.Add(row);
        }

        return stack;
    }

    private Control BuildSpoiler(string innerMarkup, int depth) {
        var content = RenderBlocks(innerMarkup.Trim(), depth);
        return new SpoilerReveal(content, inline: false);
    }

    private static Control BuildImageGroup(ImageGroupBlock gallery) {
        if (gallery.Images.Count == 1) {
            var (uri, link) = gallery.Images[0];
            return new DescriptionImage(uri, link);
        }

        var stack = new StackPanel { Spacing = 8 };
        foreach (var (uri, link) in gallery.Images)
            stack.Children.Add(new DescriptionImage(uri, link));
        return stack;
    }

    private static InteractiveTextBlock CreateInlineBlock(string markup, double fontSize, double lineHeight,
        FontWeight fontWeight = FontWeight.Normal) {
        var block = new InteractiveTextBlock {
            FontSize = fontSize,
            LineHeight = lineHeight,
            FontWeight = fontWeight,
            TextWrapping = TextWrapping.Wrap
        };
        block.SetFormattedInlines(markup);
        return block;
    }

    private Control AppendTranslation(Control original, string markup) {
        if (Translations is not { Count: > 0 } map)
            return original;

        var key = BbCodeParser.NormalizeTranslationKey(markup);
        if (string.IsNullOrEmpty(key) || !map.TryGetValue(key, out var translated))
            return original;

        var cleanTranslated = translated.Trim();
        if (string.IsNullOrEmpty(cleanTranslated) ||
            string.Equals(BbCodeParser.CollapseWhitespace(key), BbCodeParser.CollapseWhitespace(cleanTranslated), StringComparison.Ordinal))
            return original;

        var accentBar = new Border {
            Width = 2,
            CornerRadius = new CornerRadius(1)
        };
        accentBar[!Border.BackgroundProperty] = this.GetResourceObservable("AccentBrush").ToBinding();

        var text = new SelectableTextBlock {
            Text = cleanTranslated,
            FontSize = 13,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap
        };
        text[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var note = new Grid {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Margin = new Thickness(0, 2, 0, 2)
        };
        note.Children.Add(accentBar);
        Grid.SetColumn(text, 1);
        note.Children.Add(text);

        return new StackPanel {
            Spacing = 3,
            Children = { original, note }
        };
    }

    private sealed class InteractiveTextBlock : SelectableTextBlock {
        private readonly List<LinkRange> _links = [];
        private Point? _pressPoint;
        private Uri? _hoveredUri;

        protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

        internal void SetFormattedInlines(string markup) {
            _links.Clear();
            ClearSelection();
            var collection = new InlineCollection();
            var charOffset = 0;
            BuildInlines(markup, collection, ref charOffset, new InlineStyle(), autoLink: true);
            Inlines = collection;
        }

        private void BuildInlines(string text, InlineCollection target, ref int offset, InlineStyle style, bool autoLink) {
            var position = 0;
            foreach (Match match in BbCodeParser.InlineTag().Matches(text)) {
                if (match.Index < position)
                    continue;

                if (match.Index > position)
                    AppendPlainText(text[position..match.Index], target, ref offset, style, autoLink);

                var tagName = match.Groups["name"].Value.ToLowerInvariant();
                var argument = match.Groups["argument"].Value.Trim();
                var contentStart = match.Index + match.Length;

                if (tagName is "noparse" or "code") {
                    var closeTag = $"[/{tagName}]";
                    var closeIndex = text.IndexOf(closeTag, contentStart, StringComparison.OrdinalIgnoreCase);
                    if (closeIndex < 0) {
                        AppendPlainText(match.Value, target, ref offset, style, autoLink);
                        position = contentStart;
                        continue;
                    }

                    var literal = text[contentStart..closeIndex];
                    var childStyle = tagName == "code" ? style with { IsCode = true } : style;
                    AppendRun(literal, target, ref offset, childStyle, linkUri: null);
                    position = closeIndex + closeTag.Length;
                    continue;
                }

                var closePos = BbCodeParser.FindMatchingClose(text, tagName, contentStart);
                if (closePos < 0) {
                    AppendPlainText(match.Value, target, ref offset, style, autoLink);
                    position = contentStart;
                    continue;
                }

                var inner = text[contentStart..closePos];
                position = closePos + tagName.Length + 3;

                if (tagName == "spoiler") {
                    var innerBlock = new InteractiveTextBlock {
                        FontSize = FontSize,
                        LineHeight = LineHeight,
                        FontWeight = style.Bold ? FontWeight.SemiBold : FontWeight,
                        FontStyle = style.Italic ? FontStyle.Italic : FontStyle,
                        TextWrapping = TextWrapping.Wrap
                    };
                    innerBlock.SetFormattedInlines(inner);
                    var reveal = new SpoilerReveal(innerBlock, inline: true);
                    target.Add(new InlineUIContainer(reveal) { BaselineAlignment = BaselineAlignment.Center });
                    // InlineUIContainer occupies 1 object-replacement character in TextLayout.
                    offset += 1;
                    continue;
                }

                if (tagName == "url") {
                    var targetAddress = argument.Length > 0 ? argument : BbCodeParser.StripTags(inner);
                    if (BbCodeParser.TryWebAddress(targetAddress, out var uri) && uri is not null) {
                        var linkStyle = style with { LinkUri = uri };
                        if (string.IsNullOrWhiteSpace(inner))
                            AppendRun(uri.AbsoluteUri, target, ref offset, linkStyle, uri);
                        else
                            BuildInlines(inner, target, ref offset, linkStyle, autoLink: false);
                    } else {
                        BuildInlines(inner, target, ref offset, style, autoLink: false);
                    }
                    continue;
                }

                var nextStyle = tagName switch {
                    "b" => style with { Bold = true },
                    "i" => style with { Italic = true },
                    "u" => style with { Underline = true },
                    "strike" => style with { Strike = true },
                    _ => style
                };
                BuildInlines(inner, target, ref offset, nextStyle, autoLink);
            }

            if (position < text.Length)
                AppendPlainText(text[position..], target, ref offset, style, autoLink);
        }

        private void AppendPlainText(string text, InlineCollection target, ref int offset, InlineStyle style, bool autoLink) {
            if (!autoLink || style.LinkUri is not null) {
                AppendRun(text, target, ref offset, style, style.LinkUri);
                return;
            }

            var position = 0;
            foreach (Match match in BbCodeParser.BareUrl().Matches(text)) {
                var address = match.Value.TrimEnd('.', ',', ';', '!', '?');
                if (!BbCodeParser.TryWebAddress(address, out var uri) || uri is null)
                    continue;
                if (match.Index > position)
                    AppendRun(text[position..match.Index], target, ref offset, style, linkUri: null);
                AppendRun(BbCodeParser.NormalizeAddress(address), target, ref offset, style with { LinkUri = uri }, uri);
                position = match.Index + address.Length;
            }

            if (position < text.Length)
                AppendRun(text[position..], target, ref offset, style, linkUri: null);
        }

        private void AppendRun(string text, InlineCollection target, ref int offset, InlineStyle style, Uri? linkUri) {
            if (text.Length == 0)
                return;

            var run = new Run(text);
            if (style.Bold)
                run.FontWeight = FontWeight.SemiBold;
            if (style.Italic)
                run.FontStyle = FontStyle.Italic;
            if (style.IsCode)
                run.FontFamily = CodeFont;

            var decorations = new TextDecorationCollection();
            if (style.Underline || linkUri is not null)
                decorations.AddRange(global::Avalonia.Media.TextDecorations.Underline);
            if (style.Strike)
                decorations.AddRange(global::Avalonia.Media.TextDecorations.Strikethrough);
            if (decorations.Count > 0)
                run.TextDecorations = decorations;

            if (linkUri is not null) {
                run[!TextElement.ForegroundProperty] = this.GetResourceObservable("AccentTextBrush").ToBinding();
                _links.Add(new LinkRange(offset, offset + text.Length, linkUri));
            }

            target.Add(run);
            offset += text.Length;
        }

        protected override void OnPointerMoved(PointerEventArgs e) {
            base.OnPointerMoved(e);
            var uri = HitTestLink(e.GetPosition(this));
            if (!Equals(uri, _hoveredUri)) {
                _hoveredUri = uri;
                Cursor = uri is not null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
                ToolTip.SetTip(this, uri?.AbsoluteUri);
            }
        }

        protected override void OnPointerExited(PointerEventArgs e) {
            base.OnPointerExited(e);
            if (_hoveredUri is not null) {
                _hoveredUri = null;
                Cursor = Cursor.Default;
                ToolTip.SetTip(this, null);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e) {
            base.OnPointerPressed(e);
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                _pressPoint = e.GetPosition(this);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left || _pressPoint is not { } start)
                return;

            _pressPoint = null;
            var end = e.GetPosition(this);
            if (Math.Abs(end.X - start.X) > 4 || Math.Abs(end.Y - start.Y) > 4)
                return;

            if (!string.IsNullOrEmpty(SelectedText))
                return;

            if (HitTestLink(end) is { } uri) {
                _ = ExternalLauncher.TryOpenAsync(this, uri);
                e.Handled = true;
            }
        }

        private Uri? HitTestLink(Point pointer) {
            if (_links.Count == 0)
                return null;

            var adjusted = new Point(pointer.X - Padding.Left, pointer.Y - Padding.Top);
            var hit = TextLayout.HitTestPoint(adjusted);
            if (!hit.IsInside)
                return null;

            var index = hit.TextPosition;
            foreach (var link in _links) {
                if (index >= link.Start && index < link.End)
                    return link.Uri;
            }

            return null;
        }
    }

    private sealed class SpoilerReveal : Border {
        private const double HiddenBlurRadius = 10;
        private static readonly TimeSpan TransitionDuration = TimeSpan.FromMilliseconds(220);

        private readonly BlurEffect _blur;

        internal SpoilerReveal(Control content, bool inline) {
            CornerRadius = new CornerRadius(inline ? 4 : 6);
            HorizontalAlignment = HorizontalAlignment.Left;
            Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(this, "悬停查看剧透内容");
            Background = Brushes.Transparent;
            Padding = inline ? new Thickness(2, 0) : new Thickness(0);
            ClipToBounds = false;

            _blur = new BlurEffect {
                Radius = HiddenBlurRadius,
                Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = BlurEffect.RadiusProperty,
                        Duration = TransitionDuration,
                        Easing = new CubicEaseOut()
                    }
                }
            };
            content.Effect = _blur;
            Child = content;
        }

        protected override void OnPointerEntered(PointerEventArgs e) {
            base.OnPointerEntered(e);
            _blur.Radius = 0;
        }

        protected override void OnPointerExited(PointerEventArgs e) {
            base.OnPointerExited(e);
            _blur.Radius = HiddenBlurRadius;
        }
    }

    private readonly record struct InlineStyle(bool Bold = false, bool Italic = false, bool Underline = false,
        bool Strike = false, bool IsCode = false, Uri? LinkUri = null);

    private readonly record struct LinkRange(int Start, int End, Uri Uri);
}
