using System.Net;
using System.Text;
using LytVpk.Avalonia.Controls;
using LytVpk.Avalonia.Services;
using Xunit;

namespace LytVpk.Avalonia.Tests;

public sealed class TranslationTests {
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return responder(request);
        }
    }

    [Fact]
    public void SplitDescriptionParagraphsStripsBbCodeAndSplitsListItems() {
        const string input = """
            [h1]Overview[/h1]
            Replaces [b]Machete[/b] with a Butterfly Knife.
            [url=https://example.com]More info[/url]

            [list]
            [*] Custom animation
            [*] Deploy sound
            [/list]
            """;

        var blocks = TranslationService.SplitDescriptionParagraphs(input);

        Assert.Equal([
            "Overview",
            "Replaces Machete with a Butterfly Knife.\nMore info",
            "• Custom animation",
            "• Deploy sound"
        ], blocks);
    }

    [Fact]
    public void ShouldTranslateTitleSkipsChineseOnly() {
        Assert.False(TranslationService.ShouldTranslateTitle("蝴蝶刀替换砍刀"));
        Assert.False(TranslationService.ShouldTranslateTitle("12345 - 模组"));
        Assert.True(TranslationService.ShouldTranslateTitle("Butterfly Knife"));
        Assert.True(TranslationService.ShouldTranslateTitle("AK47 皮肤替换"));
    }

    [Fact]
    public void SplitMicrosoftTextPreservesUrlsAndRespectsLimit() {
        var longText = string.Join(" ", Enumerable.Repeat("Hello world.", 80))
                       + " https://steamcommunity.com/sharedfiles/filedetails/?id=1234567890"
                       + " " + string.Join(" ", Enumerable.Repeat("More details here.", 20));

        var parts = TranslationService.SplitMicrosoftText(longText, 200);

        Assert.True(parts.Count >= 2);
        Assert.Equal(longText, string.Concat(parts.Select(p => p.Text)));
        Assert.Contains(parts, p => p.Text.Contains("https://steamcommunity.com/sharedfiles/filedetails/?id=1234567890"));
        Assert.All(parts.Where(p => !p.Literal), p => Assert.True(p.Text.Length <= 200));
    }

    [Fact]
    public void BuildMicrosoftSignatureMatchesExpectedFormat() {
        var sig = TranslationService.BuildMicrosoftSignature(
            "api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hans",
            new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        var parts = sig.Split("::");
        Assert.Equal(4, parts.Length);
        Assert.Equal("MSTranslatorAndroidApp", parts[0]);
        Assert.False(string.IsNullOrWhiteSpace(parts[1]));
        Assert.EndsWith("GMT", parts[2]);
        Assert.Equal(32, parts[3].Length);
    }

    [Fact]
    public async Task MicrosoftTranslateBatchesParagraphsAndSkipsRateLimitedFollowup() {
        TranslationService.ResetRateLimitForTests();
        var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var call = 0;
        using var handler = new StubHandler(_ => {
            call++;
            if (call == 1) {
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(
                        """[{"translations":[{"text":"蝴蝶刀"}]}]""",
                        Encoding.UTF8, "application/json")
                };
            }
            if (call == 2) {
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(
                        """[{"translations":[{"text":"第一段"}]},{"translations":[{"text":"第二段"}]}]""",
                        Encoding.UTF8, "application/json")
                };
            }
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.TryAddWithoutValidation("Retry-After", "30");
            return limited;
        });
        using var client = new HttpClient(handler);
        var service = new TranslationService(client, () => now);
        var config = new TranslationConfig(TranslationService.ProviderMicrosoft);

        var result = await service.TranslateModAsync("Butterfly Knife", "First paragraph.\n\nSecond paragraph.", config,
            TestContext.Current.CancellationToken);

        Assert.Equal("蝴蝶刀", result.Title);
        Assert.Equal(2, result.Segments.Count);
        Assert.Equal("第一段", result.Segments[0].Translated);
        Assert.Equal("第二段", result.Segments[1].Translated);
        Assert.Equal(2, call);

        // Trigger 429 and confirm subsequent call fails fast without hitting HTTP again.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.TranslateTextAsync("Rate limit test", config, TestContext.Current.CancellationToken));
        Assert.Equal(3, call);
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TranslateTextAsync("Blocked call", config, TestContext.Current.CancellationToken));
        Assert.Contains("限流", blocked.Message);
        Assert.Equal(3, call);

        TranslationService.ResetRateLimitForTests();
    }

    [Fact]
    public async Task YandexTranslateDetectsLanguageAndSkipsChinese() {
        using var handler = new StubHandler(req => {
            if (req.RequestUri!.AbsolutePath.EndsWith("/detect", StringComparison.Ordinal)) {
                var query = req.RequestUri.Query;
                var lang = query.Contains("Hello", StringComparison.Ordinal) ? "en" : "zh";
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent($$"""{"code":200,"lang":"{{lang}}"}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("""{"code":200,"text":["你好世界"]}""", Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);
        var service = new TranslationService(client);
        var config = new TranslationConfig(TranslationService.ProviderYandex);

        var enResult = await service.TranslateTextAsync("Hello world", config, TestContext.Current.CancellationToken);
        Assert.Equal("你好世界", enResult);

        var zhResult = await service.TranslateTextAsync("已经是中文了", config, TestContext.Current.CancellationToken);
        Assert.Equal("已经是中文了", zhResult);
        Assert.Equal(3, handler.Requests.Count); // detect + translate for EN, detect only for ZH
    }

    [Fact]
    public async Task CustomAiTranslateSendsOpenAiCompatibleRequestAndValidatesConfig() {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(
                """{"choices":[{"message":{"content":"定制翻译结果"}}]}""",
                Encoding.UTF8, "application/json")
        });
        using var client = new HttpClient(handler);
        var service = new TranslationService(client);

        var missing = new TranslationConfig(TranslationService.ProviderCustom);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TranslateTextAsync("Hello", missing, TestContext.Current.CancellationToken));

        var valid = new TranslationConfig(TranslationService.ProviderCustom, "https://example.com/v1", "gpt-4o-mini", "sk-test");
        var result = await service.TranslateTextAsync("Hello", valid, TestContext.Current.CancellationToken);

        Assert.Equal("定制翻译结果", result);
        Assert.Single(handler.Requests);
        Assert.Equal("https://example.com/v1/chat/completions", handler.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization?.Scheme);
        Assert.Equal("sk-test", handler.Requests[0].Headers.Authorization?.Parameter);
        Assert.Contains("gpt-4o-mini", handler.Bodies[0]);
    }

    [Fact]
    public void RichDescriptionExtractsTranslatableBlocksWhileSkippingCodeAndImages() {
        const string markup = """
            [h1]Overview[/h1]
            Replaces [b]Machete[/b] with a [url=https://example.com]Butterfly Knife[/url].

            [img]https://example.com/preview.png[/img]
            [hr]
            [code]echo "do not translate"[/code]

            [list]
            [*] Custom animation
            [*] Deploy sound
            [/list]
            [quote=Author]Quoted line[/quote]
            """;

        var blocks = RichDescription.ExtractTranslatableTexts(markup);

        Assert.Equal([
            "Overview",
            "Replaces Machete with a Butterfly Knife.",
            "Custom animation",
            "Deploy sound",
            "Quoted line"
        ], blocks);
    }
}
