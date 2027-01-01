using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LytVpk.Avalonia.Services;
using System.Net;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Controls;

public sealed partial class RichDescription : UserControl {
    private static readonly FontFamily CodeFont = new("Consolas, Cascadia Mono, Menlo, DejaVu Sans Mono");
    private const int MaxDepth = 16;
    private const SpoilerVisualMode DefaultSpoilerMode = SpoilerVisualMode.Blur;

    private enum SpoilerVisualMode {
        Blur,
        SolidMask
    }

    [GeneratedStyledProperty]
    public partial string? Markup { get; set; }

    [GeneratedStyledProperty]
    public partial bool IsRaw { get; set; }

    [GeneratedStyledProperty]
    public partial IReadOnlyDictionary<string, string>? Translations { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == MarkupProperty || change.Property == IsRawProperty || change.Property == TranslationsProperty)
            Rebuild();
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

        var decoded = NormalizeLineEndings(WebUtility.HtmlDecode(raw) ?? "");
        Content = RenderBlocks(decoded, depth: 0);
    }

    private Control RenderBlocks(string text, int depth) {
        var panel = new StackPanel { Spacing = 10 };
        if (depth >= MaxDepth) {
            panel.Children.Add(CreateInlineBlock(text, fontSize: 14, lineHeight: 22));
            return panel;
        }

        var blocks = ParseBlocks(text);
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
        return new SpoilerReveal(content, DefaultSpoilerMode, inline: false);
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

    private InteractiveTextBlock CreateInlineBlock(string markup, double fontSize, double lineHeight,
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

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static List<DescriptionBlock> ParseBlocks(string text) {
        var blocks = new List<DescriptionBlock>();
        var position = 0;
        var length = text.Length;

        while (position < length) {
            var match = BlockOpenTag().Match(text, position);
            if (!match.Success) {
                AddParagraphs(blocks, text[position..]);
                break;
            }

            if (match.Index > position)
                AddParagraphs(blocks, text[position..match.Index]);

            // Linked image: [url=...][img]...[/img][/url]
            if (match.Groups["linkedImg"].Success) {
                var imgAddress = NormalizeAddress(match.Groups["linkedImgUrl"].Value);
                var linkAddress = NormalizeAddress(match.Groups["linkTarget"].Value);
                if (WorkshopService.TryHttps(imgAddress, out var imgUri)) {
                    TryWebAddress(linkAddress, out var linkUri);
                    AppendImage(blocks, imgUri, linkUri);
                } else {
                    AddParagraphs(blocks, match.Value);
                }
                position = match.Index + match.Length;
                continue;
            }

            // Standalone [img]...[/img]
            if (match.Groups["img"].Success) {
                var imgAddress = NormalizeAddress(match.Groups["imgUrl"].Value);
                if (WorkshopService.TryHttps(imgAddress, out var imgUri))
                    AppendImage(blocks, imgUri, null);
                else
                    AddParagraphs(blocks, match.Value);
                position = match.Index + match.Length;
                continue;
            }

            // Divider [hr] or [hr][/hr]
            if (match.Groups["hr"].Success) {
                blocks.Add(new DividerBlock());
                position = match.Index + match.Length;
                continue;
            }

            var tagName = match.Groups["name"].Value.ToLowerInvariant();
            var argument = match.Groups["argument"].Value.Trim();
            var contentStart = match.Index + match.Length;

            if (tagName is "h1" or "h2" or "h3") {
                var level = tagName[1] - '0';
                var closing = $"[/{tagName}]";
                var closeIndex = text.IndexOf(closing, contentStart, StringComparison.OrdinalIgnoreCase);
                var lineEnd = text.IndexOf('\n', contentStart);
                if (closeIndex >= 0 && (lineEnd < 0 || closeIndex <= lineEnd + 200)) {
                    blocks.Add(new HeadingBlock(level, text[contentStart..closeIndex]));
                    position = closeIndex + closing.Length;
                } else {
                    var end = lineEnd >= 0 ? lineEnd : length;
                    blocks.Add(new HeadingBlock(level, text[contentStart..end]));
                    position = end;
                }
                continue;
            }

            if (tagName == "code") {
                var closeIndex = text.IndexOf("[/code]", contentStart, StringComparison.OrdinalIgnoreCase);
                if (closeIndex < 0) {
                    AddParagraphs(blocks, text[match.Index..]);
                    break;
                }

                var codeText = text[contentStart..closeIndex];
                // Keep short single-line [code] inline inside surrounding paragraph if not on its own line.
                var isStandalone = codeText.Contains('\n') || IsLineStart(text, match.Index);
                if (isStandalone) {
                    blocks.Add(new CodeBlock(codeText));
                } else {
                    AppendToParagraph(blocks, match.Value + codeText + "[/code]");
                }
                position = closeIndex + "[/code]".Length;
                continue;
            }

            if (tagName is "quote" or "list" or "olist" or "spoiler") {
                var closeIndex = FindMatchingClose(text, tagName, contentStart);
                if (closeIndex < 0) {
                    AddParagraphs(blocks, text[match.Index..]);
                    break;
                }

                var inner = text[contentStart..closeIndex];
                if (tagName == "quote") {
                    blocks.Add(new QuoteBlock(string.IsNullOrEmpty(argument) ? null : argument, inner));
                } else if (tagName == "spoiler") {
                    var isStandalone = inner.Contains('\n') || IsLineStart(text, match.Index);
                    if (isStandalone)
                        blocks.Add(new SpoilerBlock(inner));
                    else
                        AppendToParagraph(blocks, match.Value + inner + "[/spoiler]");
                } else {
                    var items = SplitListItems(inner);
                    if (items.Count > 0)
                        blocks.Add(new ListBlock(tagName == "olist", items));
                    else if (!string.IsNullOrWhiteSpace(inner))
                        blocks.Add(new ParagraphBlock(inner));
                }

                position = closeIndex + tagName.Length + 3;
                continue;
            }

            AddParagraphs(blocks, match.Value);
            position = contentStart;
        }

        return blocks;
    }

    private static bool IsLineStart(string text, int index) {
        for (var i = index - 1; i >= 0; i--) {
            if (text[i] == '\n')
                return true;
            if (!char.IsWhiteSpace(text[i]))
                return false;
        }
        return true;
    }

    private static int FindMatchingClose(string text, string tagName, int startIndex) {
        var depth = 1;
        var openPrefix = $"[{tagName}";
        var closeTag = $"[/{tagName}]";
        var i = startIndex;

        while (i < text.Length) {
            var nextBracket = text.IndexOf('[', i);
            if (nextBracket < 0)
                return -1;

            if (text.AsSpan(nextBracket).StartsWith(closeTag, StringComparison.OrdinalIgnoreCase)) {
                depth--;
                if (depth == 0)
                    return nextBracket;
                i = nextBracket + closeTag.Length;
                continue;
            }

            if (text.AsSpan(nextBracket).StartsWith(openPrefix, StringComparison.OrdinalIgnoreCase)) {
                var after = nextBracket + openPrefix.Length;
                if (after < text.Length && text[after] is ']' or '=') {
                    var closeBracket = text.IndexOf(']', after);
                    if (closeBracket >= 0) {
                        depth++;
                        i = closeBracket + 1;
                        continue;
                    }
                }
            }

            i = nextBracket + 1;
        }

        return -1;
    }

    private static List<string> SplitListItems(string inner) {
        var items = new List<string>();
        var matches = ListItemTag().Matches(inner);
        if (matches.Count == 0)
            return items;

        for (var i = 0; i < matches.Count; i++) {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : inner.Length;
            var item = inner[start..end].Trim();
            if (item.Length > 0)
                items.Add(item);
        }

        return items;
    }

    private static void AppendImage(List<DescriptionBlock> blocks, Uri imageUri, Uri? linkUri) {
        if (blocks.Count > 0 && blocks[^1] is ImageGroupBlock existing)
            existing.Images.Add((imageUri, linkUri));
        else
            blocks.Add(new ImageGroupBlock([(imageUri, linkUri)]));
    }

    private static void AppendToParagraph(List<DescriptionBlock> blocks, string chunk) {
        if (blocks.Count > 0 && blocks[^1] is ParagraphBlock existing)
            blocks[^1] = new ParagraphBlock(existing.Content + chunk);
        else
            blocks.Add(new ParagraphBlock(chunk));
    }

    private static void AddParagraphs(List<DescriptionBlock> blocks, string segment) {
        if (string.IsNullOrWhiteSpace(segment))
            return;

        // Split by blank lines (two or more newlines) so paragraphs breathe cleanly.
        var parts = BlankLineSplit().Split(segment);
        foreach (var part in parts) {
            var trimmed = part.Trim('\n');
            if (!string.IsNullOrWhiteSpace(trimmed))
                blocks.Add(new ParagraphBlock(trimmed));
        }
    }

    private static string NormalizeAddress(string value) =>
        value.Trim().Replace(@"\:", ":", StringComparison.Ordinal);

    private static bool TryWebAddress(string value, out Uri? uri) =>
        Uri.TryCreate(NormalizeAddress(value), UriKind.Absolute, out uri) &&
        uri.Scheme is "https" or "http" &&
        uri.UserInfo.Length == 0;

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
            foreach (Match match in InlineTag().Matches(text)) {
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

                var closePos = FindMatchingClose(text, tagName, contentStart);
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
                    var reveal = new SpoilerReveal(innerBlock, DefaultSpoilerMode, inline: true);
                    target.Add(new InlineUIContainer(reveal) { BaselineAlignment = BaselineAlignment.Center });
                    // InlineUIContainer occupies 1 object-replacement character in TextLayout.
                    offset += 1;
                    continue;
                }

                if (tagName == "url") {
                    var targetAddress = argument.Length > 0 ? argument : StripTags(inner);
                    if (TryWebAddress(targetAddress, out var uri) && uri is not null) {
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
            foreach (Match match in BareUrl().Matches(text)) {
                var address = match.Value.TrimEnd('.', ',', ';', '!', '?');
                if (!TryWebAddress(address, out var uri) || uri is null)
                    continue;
                if (match.Index > position)
                    AppendRun(text[position..match.Index], target, ref offset, style, linkUri: null);
                AppendRun(NormalizeAddress(address), target, ref offset, style with { LinkUri = uri }, uri);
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

        private readonly SpoilerVisualMode _mode;
        private readonly Control _inner;
        private readonly BlurEffect? _blur;

        internal SpoilerReveal(Control content, SpoilerVisualMode mode, bool inline) {
            _mode = mode;
            _inner = content;

            CornerRadius = new CornerRadius(inline ? 4 : 6);
            HorizontalAlignment = HorizontalAlignment.Left;
            Cursor = new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(this, "悬停查看剧透内容");

            if (mode == SpoilerVisualMode.Blur) {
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
                _inner.Effect = _blur;
            } else {
                Padding = inline ? new Thickness(6, 1) : new Thickness(12, 8);
                ClipToBounds = true;
                Background = new SolidColorBrush(Color.Parse("#141414"));
                _inner.Opacity = 0;
                _inner.Transitions = new Transitions
                {
                    new DoubleTransition
                    {
                        Property = OpacityProperty,
                        Duration = TransitionDuration,
                        Easing = new CubicEaseOut()
                    }
                };
                TextElement.SetForeground(this, Brushes.White);
            }

            Child = _inner;
        }

        protected override void OnPointerEntered(PointerEventArgs e) {
            base.OnPointerEntered(e);
            SetRevealed(true);
        }

        protected override void OnPointerExited(PointerEventArgs e) {
            base.OnPointerExited(e);
            SetRevealed(false);
        }

        private void SetRevealed(bool revealed) {
            if (_mode == SpoilerVisualMode.Blur && _blur is not null)
                _blur.Radius = revealed ? 0 : HiddenBlurRadius;
            else
                _inner.Opacity = revealed ? 1 : 0;
        }
    }

    private Control AppendTranslation(Control original, string markup) {
        if (Translations is not { Count: > 0 } map)
            return original;

        var key = NormalizeTranslationKey(markup);
        if (string.IsNullOrEmpty(key) || !map.TryGetValue(key, out var translated))
            return original;

        var cleanTranslated = translated.Trim();
        if (string.IsNullOrEmpty(cleanTranslated) ||
            string.Equals(CollapseWhitespace(key), CollapseWhitespace(cleanTranslated), StringComparison.Ordinal))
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

    internal static IReadOnlyList<string> ExtractTranslatableTexts(string? raw) {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var decoded = NormalizeLineEndings(WebUtility.HtmlDecode(raw) ?? "");
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectTranslatableTexts(decoded, depth: 0, results, seen);
        return results;
    }

    private static void CollectTranslatableTexts(string text, int depth, List<string> results, HashSet<string> seen) {
        if (depth >= MaxDepth)
            return;

        foreach (var block in ParseBlocks(text)) {
            switch (block) {
                case HeadingBlock heading:
                    AddTranslatable(heading.Content, results, seen);
                    break;
                case ParagraphBlock paragraph:
                    AddTranslatable(paragraph.Content.Trim('\n'), results, seen);
                    break;
                case ListBlock list:
                    foreach (var item in list.Items)
                        CollectTranslatableTexts(item.Trim(), depth + 1, results, seen);
                    break;
                case QuoteBlock quote:
                    CollectTranslatableTexts(quote.Content.Trim(), depth + 1, results, seen);
                    break;
                case SpoilerBlock spoiler:
                    CollectTranslatableTexts(spoiler.Content.Trim(), depth + 1, results, seen);
                    break;
            }
        }
    }

    private static void AddTranslatable(string markup, List<string> results, HashSet<string> seen) {
        var key = NormalizeTranslationKey(markup);
        if (string.IsNullOrEmpty(key) || !TranslationService.HasTranslatableLetters(key))
            return;
        if (seen.Add(key))
            results.Add(key);
    }

    internal static string NormalizeTranslationKey(string markup) => StripTags(markup).Trim();

    private static string CollapseWhitespace(string value) => WhitespaceRun().Replace(value.Trim(), " ");

    private static string StripTags(string markup) => AnyTag().Replace(markup, "").Trim();

    private readonly record struct InlineStyle(bool Bold = false, bool Italic = false, bool Underline = false,
        bool Strike = false, bool IsCode = false, Uri? LinkUri = null);

    private readonly record struct LinkRange(int Start, int End, Uri Uri);

    private abstract record DescriptionBlock;
    private sealed record ParagraphBlock(string Content) : DescriptionBlock;
    private sealed record HeadingBlock(int Level, string Content) : DescriptionBlock;
    private sealed record QuoteBlock(string? Author, string Content) : DescriptionBlock;
    private sealed record CodeBlock(string Code) : DescriptionBlock;
    private sealed record ListBlock(bool Ordered, List<string> Items) : DescriptionBlock;
    private sealed record SpoilerBlock(string Content) : DescriptionBlock;
    private sealed record ImageGroupBlock(List<(Uri ImageUri, Uri? LinkUri)> Images) : DescriptionBlock;
    private sealed record DividerBlock : DescriptionBlock;

    [GeneratedRegex(
        @"(?<linkedImg>\[url=(?<linkTarget>[^\]\r\n]+)\]\s*\[img\](?<linkedImgUrl>.*?)\[/img\]\s*\[/url\])|" +
        @"(?<img>\[img\](?<imgUrl>.*?)\[/img\])|" +
        @"(?<hr>\[hr\](?:\[/hr\])?)|" +
        @"\[(?<name>h[1-3]|quote|code|list|olist|spoiler)(?:=(?<argument>[^\]\r\n]+))?\]",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex BlockOpenTag();

    [GeneratedRegex(@"\[(?<name>b|i|u|strike|code|noparse|url|spoiler)(?:=(?<argument>[^\]\r\n]+))?\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineTag();

    [GeneratedRegex(@"\[\*\]", RegexOptions.CultureInvariant)]
    private static partial Regex ListItemTag();

    [GeneratedRegex(@"\n{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex BlankLineSplit();

    [GeneratedRegex(@"\[/?[a-z0-9*]+(?:=[^\]\r\n]+)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRun();

    [GeneratedRegex("""https?\\?://[^\s<>\[\]()（）"'，。；！？]+""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareUrl();
}