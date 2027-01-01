using System.Net;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Services;

internal abstract record DescriptionBlock;
internal sealed record ParagraphBlock(string Content) : DescriptionBlock;
internal sealed record HeadingBlock(int Level, string Content) : DescriptionBlock;
internal sealed record QuoteBlock(string? Author, string Content) : DescriptionBlock;
internal sealed record CodeBlock(string Code) : DescriptionBlock;
internal sealed record ListBlock(bool Ordered, List<string> Items) : DescriptionBlock;
internal sealed record SpoilerBlock(string Content) : DescriptionBlock;
internal sealed record ImageGroupBlock(List<(Uri ImageUri, Uri? LinkUri)> Images) : DescriptionBlock;
internal sealed record DividerBlock : DescriptionBlock;

internal static partial class BbCodeParser {
    internal const int MaxDepth = 16;

    internal static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    internal static List<DescriptionBlock> ParseBlocks(string text) {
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

    internal static int FindMatchingClose(string text, string tagName, int startIndex) {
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

    internal static string NormalizeAddress(string value) =>
        value.Trim().Replace(@"\:", ":", StringComparison.Ordinal);

    internal static bool TryWebAddress(string value, out Uri? uri) =>
        Uri.TryCreate(NormalizeAddress(value), UriKind.Absolute, out uri) &&
        uri.Scheme is "https" or "http" &&
        uri.UserInfo.Length == 0;

    internal static IReadOnlyList<string> ExtractTranslatableTexts(string? raw) {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var decoded = NormalizeLineEndings(WebUtility.HtmlDecode(raw) ?? "");
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectTranslatableTexts(decoded, depth: 0, results, seen);
        return results;
    }

    internal static string NormalizeTranslationKey(string markup) => StripTags(markup).Trim();

    internal static string CollapseWhitespace(string value) => WhitespaceRun().Replace(value.Trim(), " ");

    internal static string StripTags(string markup) => AnyTag().Replace(markup, "").Trim();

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

    private static bool IsLineStart(string text, int index) {
        for (var i = index - 1; i >= 0; i--) {
            if (text[i] == '\n')
                return true;
            if (!char.IsWhiteSpace(text[i]))
                return false;
        }
        return true;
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

    [GeneratedRegex(
        @"(?<linkedImg>\[url=(?<linkTarget>[^\]\r\n]+)\]\s*\[img\](?<linkedImgUrl>.*?)\[/img\]\s*\[/url\])|" +
        @"(?<img>\[img\](?<imgUrl>.*?)\[/img\])|" +
        @"(?<hr>\[hr\](?:\[/hr\])?)|" +
        @"\[(?<name>h[1-3]|quote|code|list|olist|spoiler)(?:=(?<argument>[^\]\r\n]+))?\]",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex BlockOpenTag();

    [GeneratedRegex(@"\[(?<name>b|i|u|strike|code|noparse|url|spoiler)(?:=(?<argument>[^\]\r\n]+))?\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex InlineTag();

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
    internal static partial Regex BareUrl();
}
