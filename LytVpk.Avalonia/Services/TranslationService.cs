using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LytVpk.Avalonia.Controls;

namespace LytVpk.Avalonia.Services;

internal sealed record TranslationConfig(
    string Provider,
    string? CustomBaseUrl = null,
    string? CustomModelId = null,
    string? CustomApiKey = null) {
    internal static TranslationConfig FromSettings(AppSettings settings) => new(
        TranslationService.NormalizeProvider(settings.TranslateProvider),
        settings.TranslateCustomBaseUrl,
        settings.TranslateCustomModelId,
        settings.TranslateCustomApiKey);
}

internal sealed record TranslatedSegment(string Original, string Translated) {
    internal bool HasTranslation =>
        !string.IsNullOrWhiteSpace(Translated) &&
        !string.Equals(NormalizeWhitespace(Original), NormalizeWhitespace(Translated), StringComparison.Ordinal);

    private static string NormalizeWhitespace(string value) =>
        Regex.Replace(value.Trim(), @"\s+", " ");
}

internal sealed record ModTranslationResult(
    string Provider,
    string? Title,
    IReadOnlyList<TranslatedSegment> Segments) {
    internal IReadOnlyDictionary<string, string> ToLookup() {
        var map = new Dictionary<string, string>(Segments.Count, StringComparer.Ordinal);
        foreach (var segment in Segments) {
            if (!string.IsNullOrEmpty(segment.Original) && !string.IsNullOrWhiteSpace(segment.Translated))
                map[segment.Original] = segment.Translated;
        }
        return map;
    }
}

internal sealed partial class TranslationService {
    internal const string ProviderMicrosoft = "microsoft";
    internal const string ProviderYandex = "yandex";
    internal const string ProviderCustom = "custom";

    internal const int MicrosoftTextLimit = 800;
    private const int MicrosoftMaxSplitDepth = 2;
    private const int MicrosoftMaxRequests = 32;
    private static readonly TimeSpan MicrosoftParagraphTimeout = TimeSpan.FromMinutes(1);
    private const string YandexUserAgent = "ru.yandex.translate/3.20.2024";
    private const string MicrosoftTarget = "zh-Hans";
    private const string YandexTarget = "zh";

    private static readonly byte[] MicrosoftPrivateKey = [
        0xa2, 0x29, 0x3a, 0x3d, 0xd0, 0xdd, 0x32, 0x73,
        0x97, 0x7a, 0x64, 0xdb, 0xc2, 0xf3, 0x27, 0xf5,
        0xd7, 0xbf, 0x87, 0xd9, 0x45, 0x9d, 0xf0, 0x5a,
        0x09, 0x66, 0xc6, 0x30, 0xc6, 0x6a, 0xaa, 0x84,
        0x9a, 0x41, 0xaa, 0x94, 0x3a, 0xa8, 0xd5, 0x1a,
        0x6e, 0x4d, 0xaa, 0xc9, 0xa3, 0x70, 0x12, 0x35,
        0xc7, 0xeb, 0x12, 0xf6, 0xe8, 0x23, 0x07, 0x9e,
        0x47, 0x10, 0x95, 0x91, 0x88, 0x55, 0xd8, 0x17
    ];

    private static string _microsoftBaseUrl = "https://api.cognitive.microsofttranslator.com";
    private static string _yandexBaseUrl = "https://translate.yandex.net/api/v1/tr.json";
    private static readonly Lock ConfigLock = new();
    private static string _proxyMode = NetworkConfig.ProxySystem;
    private static string? _proxyUrl;
    private static DateTimeOffset _microsoftRetryAt = DateTimeOffset.MinValue;
    private static HttpClient? _sharedClient;

    private readonly HttpClient? _overrideClient;
    private readonly Func<DateTimeOffset> _clock;

    internal static TranslationService Shared { get; } = new(null, () => DateTimeOffset.UtcNow);

    internal TranslationService(HttpClient? httpClient = null, Func<DateTimeOffset>? clock = null) {
        _overrideClient = httpClient;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    internal static void ConfigureNetwork(AppSettings settings) {
        var mode = NetworkConfig.NormalizeProxyMode(settings.ProxyMode);
        var url = string.IsNullOrWhiteSpace(settings.ProxyUrl) ? null : settings.ProxyUrl.Trim();
        lock (ConfigLock) {
            if (_proxyMode == mode && string.Equals(_proxyUrl, url, StringComparison.Ordinal))
                return;
            _proxyMode = mode;
            _proxyUrl = url;
            _sharedClient?.Dispose();
            _sharedClient = null;
        }
    }

    internal static void ResetRateLimitForTests() {
        lock (ConfigLock)
            _microsoftRetryAt = DateTimeOffset.MinValue;
    }

    internal static void SetEndpointsForTests(string microsoftBaseUrl, string yandexBaseUrl) {
        lock (ConfigLock) {
            _microsoftBaseUrl = microsoftBaseUrl.TrimEnd('/');
            _yandexBaseUrl = yandexBaseUrl.TrimEnd('/');
        }
    }

    private HttpClient GetClient() {
        if (_overrideClient is not null)
            return _overrideClient;

        lock (ConfigLock) {
            if (_sharedClient is null)
                _sharedClient = NetworkConfig.CreateHttpClient(_proxyMode, _proxyUrl, preferredCdnIp: null,
                    timeout: TimeSpan.FromSeconds(15));
            return _sharedClient;
        }
    }

    internal static string NormalizeProvider(string? provider) =>
        provider?.Trim().ToLowerInvariant() switch {
            ProviderYandex => ProviderYandex,
            ProviderCustom => ProviderCustom,
            _ => ProviderMicrosoft
        };

    internal static string ProviderLabel(string? provider) => NormalizeProvider(provider) switch {
        ProviderYandex => "Yandex 翻译",
        ProviderCustom => "自定义 AI",
        _ => "微软翻译"
    };

    internal async Task<ModTranslationResult> TranslateModAsync(
        string? title,
        string? description,
        TranslationConfig config,
        CancellationToken token = default) {
        var provider = NormalizeProvider(config.Provider);
        string? translatedTitle = null;
        var cleanTitle = title?.Trim();
        if (!string.IsNullOrEmpty(cleanTitle) && ShouldTranslateTitle(cleanTitle)) {
            var result = await TranslateTextAsync(cleanTitle, config, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(result) &&
                !string.Equals(result.Trim(), cleanTitle, StringComparison.OrdinalIgnoreCase))
                translatedTitle = result.Trim();
        }

        var paragraphs = RichDescription.ExtractTranslatableTexts(description);
        var segments = new List<TranslatedSegment>(paragraphs.Count);
        if (paragraphs.Count > 0) {
            if (provider == ProviderMicrosoft) {
                await TranslateSegmentsWithMicrosoftAsync(paragraphs, segments, token).ConfigureAwait(false);
            } else {
                foreach (var paragraph in paragraphs) {
                    token.ThrowIfCancellationRequested();
                    if (!HasTranslatableLetters(paragraph)) {
                        segments.Add(new TranslatedSegment(paragraph, paragraph));
                        continue;
                    }
                    var translated = await TranslateTextAsync(paragraph, config, token).ConfigureAwait(false);
                    segments.Add(new TranslatedSegment(paragraph, translated.Trim()));
                }
            }
        }

        return new ModTranslationResult(provider, translatedTitle, segments);
    }

    internal async Task<string> TranslateTextAsync(
        string text,
        TranslationConfig config,
        CancellationToken token = default) {
        text = text.Trim();
        if (string.IsNullOrEmpty(text))
            throw new InvalidOperationException("内容为空。");

        return NormalizeProvider(config.Provider) switch {
            ProviderYandex => await TranslateWithYandexAsync(text, token).ConfigureAwait(false),
            ProviderCustom => await TranslateWithCustomAsync(text, config, token).ConfigureAwait(false),
            _ => await TranslateWithMicrosoftAsync(text, token).ConfigureAwait(false)
        };
    }

    private async Task TranslateSegmentsWithMicrosoftAsync(
        IReadOnlyList<string> paragraphs,
        List<TranslatedSegment> output,
        CancellationToken token) {
        var index = 0;
        while (index < paragraphs.Count) {
            token.ThrowIfCancellationRequested();
            var current = paragraphs[index];
            if (!HasTranslatableLetters(current)) {
                output.Add(new TranslatedSegment(current, current));
                index++;
                continue;
            }

            var currentUnits = Utf16Length(current);
            if (currentUnits > MicrosoftTextLimit) {
                var single = await TranslateWithMicrosoftAsync(current, token).ConfigureAwait(false);
                output.Add(new TranslatedSegment(current, single.Trim()));
                index++;
                continue;
            }

            // Batch consecutive short paragraphs within the 800 UTF-16 code unit limit.
            var batch = new List<(int Index, string Text)>();
            var batchUnits = 0;
            var cursor = index;
            while (cursor < paragraphs.Count && batch.Count < 16) {
                var text = paragraphs[cursor];
                if (!HasTranslatableLetters(text))
                    break;
                var units = Utf16Length(text);
                if (batch.Count > 0 && batchUnits + units > MicrosoftTextLimit)
                    break;
                if (units > MicrosoftTextLimit)
                    break;
                batch.Add((cursor, text));
                batchUnits += units;
                cursor++;
            }

            if (batch.Count == 1) {
                var single = await TranslateWithMicrosoftAsync(batch[0].Text, token).ConfigureAwait(false);
                output.Add(new TranslatedSegment(batch[0].Text, single.Trim()));
            } else {
                var translated = await TranslateBatchWithMicrosoftAsync(batch.Select(x => x.Text).ToArray(), token)
                    .ConfigureAwait(false);
                for (var i = 0; i < batch.Count; i++) {
                    var value = string.IsNullOrWhiteSpace(translated[i]) ? batch[i].Text : translated[i].Trim();
                    output.Add(new TranslatedSegment(batch[i].Text, value));
                }
            }
            index = cursor;
        }
    }

    internal async Task<string[]> TranslateBatchWithMicrosoftAsync(
        IReadOnlyList<string> texts,
        CancellationToken token = default) {
        if (texts.Count == 0)
            throw new ArgumentException("翻译列表为空。", nameof(texts));
        var units = 0;
        for (var i = 0; i < texts.Count; i++) {
            if (string.IsNullOrWhiteSpace(texts[i]))
                throw new ArgumentException($"第 {i + 1} 条内容为空。", nameof(texts));
            units += Utf16Length(texts[i]);
            if (units > MicrosoftTextLimit)
                throw new ArgumentException($"单次批量翻译超过 {MicrosoftTextLimit} 个 UTF-16 码元。", nameof(texts));
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(MicrosoftParagraphTimeout);
        var state = new MicrosoftJobState();
        return await RequestMicrosoftWithRetryAsync(texts, state, cts.Token).ConfigureAwait(false);
    }

    private async Task<string> TranslateWithMicrosoftAsync(string text, CancellationToken token) {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(MicrosoftParagraphTimeout);
        var parts = Utf16Length(text) > MicrosoftTextLimit
            ? SplitMicrosoftText(text, MicrosoftTextLimit)
            : [new TextPart(text, false)];
        var state = new MicrosoftJobState();
        return await TranslateMicrosoftPartsAsync(parts, 0, state, cts.Token).ConfigureAwait(false);
    }

    private async Task<string> TranslateMicrosoftPartsAsync(
        IReadOnlyList<TextPart> parts,
        int depth,
        MicrosoftJobState state,
        CancellationToken token) {
        var builder = new StringBuilder();
        var block = 0;
        foreach (var part in parts) {
            if (part.Literal) {
                builder.Append(part.Text);
                continue;
            }
            block++;
            string translated;
            try {
                var batch = await RequestMicrosoftWithRetryAsync([part.Text], state, token).ConfigureAwait(false);
                translated = string.IsNullOrEmpty(batch[0])
                    ? throw new InvalidOperationException("微软翻译未返回结果。")
                    : batch[0];
            } catch (MicrosoftHttpException ex) when (ex.IsTooLong && depth < MicrosoftMaxSplitDepth && Utf16Length(part.Text) > 1) {
                var smaller = SplitMicrosoftText(part.Text, (Utf16Length(part.Text) + 1) / 2);
                if (!smaller.Any(p => !p.Literal))
                    throw new InvalidOperationException($"微软翻译第 {block} 块失败：{ex.Message}", ex);
                translated = await TranslateMicrosoftPartsAsync(smaller, depth + 1, state, token).ConfigureAwait(false);
            }
            builder.Append(translated);
        }
        return builder.ToString();
    }

    private async Task<string[]> RequestMicrosoftWithRetryAsync(
        IReadOnlyList<string> texts,
        MicrosoftJobState state,
        CancellationToken token) {
        while (true) {
            token.ThrowIfCancellationRequested();
            if (state.Attempts >= MicrosoftMaxRequests)
                throw new InvalidOperationException($"已达到翻译请求次数上限 {MicrosoftMaxRequests}。");

            var now = _clock();
            lock (ConfigLock) {
                if (now < _microsoftRetryAt)
                    throw new InvalidOperationException("微软翻译已限流，请稍后重试。");
            }

            state.Attempts++;
            try {
                return await SendMicrosoftRequestAsync(texts, token).ConfigureAwait(false);
            } catch (MicrosoftHttpException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) {
                PauseMicrosoft(ex.RetryAfter);
                throw;
            } catch (MicrosoftHttpException ex) when (!state.Retried && state.Attempts < MicrosoftMaxRequests &&
                                                      GetRetryDelay(ex) is { } delay) {
                await Task.Delay(delay, token).ConfigureAwait(false);
                state.Retried = true;
            }
        }
    }

    private async Task<string[]> SendMicrosoftRequestAsync(IReadOnlyList<string> texts, CancellationToken token) {
        string baseUrl;
        lock (ConfigLock)
            baseUrl = _microsoftBaseUrl;

        var endpoint = $"{baseUrl.TrimEnd('/')}/translate?api-version=3.0&to={Uri.EscapeDataString(MicrosoftTarget)}";
        var uri = new Uri(endpoint);
        var signaturePath = uri.Host + uri.PathAndQuery;
        var payload = JsonSerializer.Serialize(texts.Select(t => new { text = t }));

        using var request = new HttpRequestMessage(HttpMethod.Post, uri) {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/127.0.0.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("X-MT-Signature", BuildMicrosoftSignature(signaturePath, _clock()));

        using var response = await GetClient().SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) {
            var code = 0;
            try {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err) &&
                    err.TryGetProperty("code", out var codeEl) &&
                    codeEl.TryGetInt32(out var parsed))
                    code = parsed;
            } catch (JsonException) { }

            var retryAfter = response.Headers.TryGetValues("Retry-After", out var values)
                ? values.FirstOrDefault()
                : null;
            throw new MicrosoftHttpException(response.StatusCode, code, retryAfter);
        }

        using var resultDoc = JsonDocument.Parse(body);
        if (resultDoc.RootElement.ValueKind != JsonValueKind.Array || resultDoc.RootElement.GetArrayLength() == 0)
            throw new InvalidOperationException("微软翻译未返回结果。");
        if (resultDoc.RootElement.GetArrayLength() != texts.Count)
            throw new InvalidOperationException($"微软翻译返回条数不符（期望 {texts.Count}，收到 {resultDoc.RootElement.GetArrayLength()}）。");

        var results = new string[texts.Count];
        var i = 0;
        foreach (var item in resultDoc.RootElement.EnumerateArray()) {
            if (item.TryGetProperty("translations", out var translations) &&
                translations.ValueKind == JsonValueKind.Array &&
                translations.GetArrayLength() > 0 &&
                translations[0].TryGetProperty("text", out var textEl)) {
                results[i] = textEl.GetString() ?? "";
            } else {
                results[i] = "";
            }
            i++;
        }
        return results;
    }

    private void PauseMicrosoft(string? retryAfter) {
        var now = _clock();
        var until = now + MicrosoftParagraphTimeout;
        var trimmed = retryAfter?.Trim();
        if (!string.IsNullOrEmpty(trimmed)) {
            if (long.TryParse(trimmed, out var seconds) && seconds > 0)
                until = now.AddSeconds(Math.Min(seconds, 3600));
            else if (DateTimeOffset.TryParse(trimmed, out var date) && date > now)
                until = date;
        }
        lock (ConfigLock) {
            if (until > _microsoftRetryAt)
                _microsoftRetryAt = until;
        }
    }

    private static TimeSpan? GetRetryDelay(MicrosoftHttpException ex) {
        if (ex.StatusCode is not (HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
            return null;
        if (string.IsNullOrWhiteSpace(ex.RetryAfter))
            return TimeSpan.FromMilliseconds(300);
        if (int.TryParse(ex.RetryAfter.Trim(), out var seconds) && seconds is > 0 and <= 5)
            return TimeSpan.FromSeconds(seconds);
        return null;
    }

    internal static string BuildMicrosoftSignature(string requestPath, DateTimeOffset utcNow) {
        var guid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var escapedUrl = Uri.EscapeDataString(requestPath);
        var dateTime = utcNow.UtcDateTime.ToString("ddd, dd MMM yyyy HH:mm:ss'GMT'",
            System.Globalization.CultureInfo.InvariantCulture);
        var signatureText = ("MSTranslatorAndroidApp" + escapedUrl + dateTime + guid).ToLowerInvariant();
        var hash = HMACSHA256.HashData(MicrosoftPrivateKey, Encoding.UTF8.GetBytes(signatureText));
        return $"MSTranslatorAndroidApp::{Convert.ToBase64String(hash)}::{dateTime}::{guid}";
    }

    private async Task<string> TranslateWithYandexAsync(string text, CancellationToken token) {
        string baseUrl;
        lock (ConfigLock)
            baseUrl = _yandexBaseUrl;

        var sourceLang = await DetectYandexLanguageAsync(baseUrl, text, token).ConfigureAwait(false);
        if (sourceLang == YandexTarget)
            return text;
        if (string.IsNullOrEmpty(sourceLang))
            sourceLang = "en";

        var ucid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var endpoint = $"{baseUrl.TrimEnd('/')}/translate?ucid={ucid}&srv=android&format=text";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) {
            Content = new FormUrlEncodedContent([
                new KeyValuePair<string, string>("text", text),
                new KeyValuePair<string, string>("lang", $"{sourceLang}-{YandexTarget}")
            ])
        };
        request.Headers.UserAgent.ParseAdd(YandexUserAgent);

        using var response = await GetClient().SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Yandex 翻译失败（HTTP {(int)response.StatusCode}）。");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("code", out var codeEl) && codeEl.TryGetInt32(out var code) &&
            code != 0 && code != 200) {
            var message = doc.RootElement.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : null;
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                ? $"Yandex 翻译失败（{code}）。"
                : $"Yandex 翻译失败：{message}");
        }

        if (doc.RootElement.TryGetProperty("text", out var textArr) &&
            textArr.ValueKind == JsonValueKind.Array &&
            textArr.GetArrayLength() > 0) {
            var result = textArr[0].GetString();
            if (!string.IsNullOrWhiteSpace(result))
                return result;
        }
        throw new InvalidOperationException("Yandex 翻译未返回结果。");
    }

    private async Task<string> DetectYandexLanguageAsync(string baseUrl, string text, CancellationToken token) {
        var sample = text.Length > 1000 ? text[..1000] : text;
        var ucid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var endpoint = $"{baseUrl.TrimEnd('/')}/detect?id={ucid}-0-0&srv=android&text={Uri.EscapeDataString(sample)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.UserAgent.ParseAdd(YandexUserAgent);
        try {
            using var response = await GetClient().SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return "";
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("code", out var codeEl) && codeEl.TryGetInt32(out var code) &&
                code != 0 && code != 200)
                return "";
            var lang = doc.RootElement.TryGetProperty("lang", out var langEl) ? langEl.GetString() : null;
            return NormalizeYandexLanguage(lang);
        } catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException) {
            return "";
        }
    }

    private static string NormalizeYandexLanguage(string? lang) {
        var value = lang?.Trim().ToLowerInvariant() ?? "";
        if (value is "" or "auto")
            return "";
        if (value.StartsWith("zh", StringComparison.Ordinal))
            return YandexTarget;
        var sep = value.IndexOfAny(['-', '_']);
        if (sep > 0)
            value = value[..sep];
        return value.Length == 2 ? value : "";
    }

    private async Task<string> TranslateWithCustomAsync(string text, TranslationConfig config, CancellationToken token) {
        var baseUrl = config.CustomBaseUrl?.Trim();
        var modelId = config.CustomModelId?.Trim();
        var apiKey = config.CustomApiKey?.Trim();
        if (string.IsNullOrEmpty(baseUrl))
            throw new InvalidOperationException("请先在设置中填写自定义 AI Base URL。");
        if (string.IsNullOrEmpty(modelId))
            throw new InvalidOperationException("请先在设置中填写自定义 AI 模型 ID。");
        if (string.IsNullOrEmpty(apiKey))
            throw new InvalidOperationException("请先在设置中填写自定义 AI API Key。");

        var endpoint = $"{baseUrl.TrimEnd('/')}/chat/completions";
        var payload = JsonSerializer.Serialize(new {
            model = modelId,
            messages = new[] {
                new {
                    role = "system",
                    content = "你是一位专业的翻译助手。请将以下文本翻译成简体中文，保留角色名、武器型号和技术标签。直接返回翻译结果，不要添加解释或额外内容。"
                },
                new {
                    role = "user",
                    content = "请翻译：" + text
                }
            },
            temperature = 0.3
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var response = await GetClient().SendAsync(request, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) {
            try {
                using var errDoc = JsonDocument.Parse(body);
                if (errDoc.RootElement.TryGetProperty("error", out var err) &&
                    err.TryGetProperty("message", out var msgEl) &&
                    msgEl.GetString() is { Length: > 0 } message)
                    throw new InvalidOperationException($"自定义 AI 翻译失败：{message}");
            } catch (JsonException) { }
            throw new InvalidOperationException($"自定义 AI 翻译失败（HTTP {(int)response.StatusCode}）。");
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0 &&
            choices[0].TryGetProperty("message", out var messageObj) &&
            messageObj.TryGetProperty("content", out var contentEl) &&
            contentEl.GetString() is { Length: > 0 } content)
            return content.Trim();

        throw new InvalidOperationException("自定义 AI 翻译未返回结果。");
    }

    internal static IReadOnlyList<string> SplitDescriptionParagraphs(string? raw) {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var text = StripBbCode(raw).Replace("\r\n", "\n").Replace('\r', '\n');
        var blocks = new List<string>();
        var current = new List<string>();

        void Flush() {
            if (current.Count == 0)
                return;
            var joined = string.Join("\n", current).Trim();
            if (!string.IsNullOrEmpty(joined))
                blocks.Add(joined);
            current.Clear();
        }

        foreach (var rawLine in text.Split('\n')) {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) {
                Flush();
                continue;
            }
            if (ListItemRegex().IsMatch(line)) {
                Flush();
                blocks.Add(line);
                continue;
            }
            current.Add(line);
        }
        Flush();
        return blocks;
    }

    internal static string StripBbCode(string raw) {
        var text = raw;
        text = BbListItemRegex().Replace(text, "\n• ");
        text = BbBreakTagRegex().Replace(text, "\n");
        text = BbTagRegex().Replace(text, "");
        text = MultiBlankLineRegex().Replace(text, "\n\n");
        return WebUtility.HtmlDecode(text).Trim();
    }

    internal static bool ShouldTranslateTitle(string title) => HasTranslatableLetters(title, treatHanAsTarget: true);

    internal static bool HasTranslatableLetters(string text, bool treatHanAsTarget = false) {
        foreach (var rune in text.EnumerateRunes()) {
            if (!Rune.IsLetter(rune))
                continue;
            if (treatHanAsTarget && IsHanRune(rune))
                continue;
            return true;
        }
        return false;
    }

    private static bool IsHanRune(Rune rune) {
        var value = rune.Value;
        return value is (>= 0x4E00 and <= 0x9FFF) or (>= 0x3400 and <= 0x4DBF) or (>= 0x20000 and <= 0x2A6DF);
    }

    internal static int Utf16Length(string text) => text.Length;

    internal sealed record TextPart(string Text, bool Literal);

    internal static IReadOnlyList<TextPart> SplitMicrosoftText(string text, int limit) {
        var spans = ProtectedTextRegex()
            .Matches(text)
            .Select(m => (Start: m.Index, End: m.Index + m.Length))
            .ToArray();

        var parts = new List<TextPart>();
        var spanIndex = 0;
        for (var start = 0; start < text.Length;) {
            var (end, literal) = NextMicrosoftPart(text, start, limit, spans, spanIndex);
            if (spanIndex < spans.Length && spans[spanIndex].Start == start && spans[spanIndex].End == end)
                literal = true;
            parts.Add(new TextPart(text[start..end], literal));
            while (spanIndex < spans.Length && spans[spanIndex].End <= end)
                spanIndex++;
            start = end;
        }
        return parts;
    }

    private static (int End, bool Literal) NextMicrosoftPart(
        string text,
        int start,
        int limit,
        (int Start, int End)[] spans,
        int spanIndex) {
        var last = start;
        var preferred = start;
        var priority = 0;

        for (var i = start; i < text.Length;) {
            var step = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var end = i + step;
            var units = end - start;

            if (units > limit && last > start)
                return (preferred > start ? preferred : last, false);

            while (spanIndex < spans.Length && spans[spanIndex].End <= end)
                spanIndex++;
            if (spanIndex < spans.Length && spans[spanIndex].Start < end) {
                i = end;
                continue;
            }
            if (units > limit)
                return (end, true);

            var ch = text[i];
            var isSpace = step == 1 && char.IsWhiteSpace(ch);
            if (isSpace && last == start) {
                while (end < text.Length && char.IsWhiteSpace(text[end]))
                    end++;
                return (end, true);
            }
            if (!isSpace)
                last = end;

            if (units >= limit / 2) {
                var rank = 0;
                if (ch is '\n' or '\r')
                    rank = 5;
                else if (ch is '.' or '!' or '?' or '。' or '！' or '？')
                    rank = 4;
                else if (ch is ',' or ';' or '，' or '；' or '、')
                    rank = 3;
                else if (isSpace)
                    rank = 2;
                if (rank > 0 && rank >= priority) {
                    preferred = last;
                    priority = rank;
                }
            }

            i = end;
        }
        return (last, false);
    }

    private sealed class MicrosoftJobState {
        public int Attempts { get; set; }
        public bool Retried { get; set; }
    }

    private sealed class MicrosoftHttpException(HttpStatusCode statusCode, int serviceCode, string? retryAfter)
        : Exception(serviceCode == 0
            ? $"微软翻译接口返回 {(int)statusCode}。"
            : $"微软翻译接口返回 {(int)statusCode}（{serviceCode}）。") {
        public HttpStatusCode StatusCode { get; } = statusCode;
        public int ServiceCode { get; } = serviceCode;
        public string? RetryAfter { get; } = retryAfter;
        public bool IsTooLong =>
            StatusCode == HttpStatusCode.RequestEntityTooLarge ||
            (StatusCode == HttpStatusCode.BadRequest && ServiceCode is 400050 or 400077);
    }

    [GeneratedRegex(@"\[/?(?:b|i|u|s|strike|spoiler|noparse|code|quote|list|olist|h[1-6]|url|img|table|tr|th|td)(?:=[^\]]*)?\]", RegexOptions.IgnoreCase)]
    private static partial Regex BbTagRegex();

    [GeneratedRegex(@"\[\*\]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex BbListItemRegex();

    [GeneratedRegex(@"\[/(?:h[1-6]|quote|list|olist|tr|table)\]", RegexOptions.IgnoreCase)]
    private static partial Regex BbBreakTagRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlankLineRegex();

    [GeneratedRegex(@"^(?:•|[-*+]|(?:\d+[.)]))\s+")]
    private static partial Regex ListItemRegex();

    [GeneratedRegex(
        @"(?i)(?:https?://|www\.)(?:[^\s<>""'()\[\]【】]|\([^\s<>""'()]*\)|\[[^\s<>""'\[\]]*\])+|" +
        @"\[[ \t]*(?:[a-z0-9][a-z0-9.+/_:-]{0,31}|Source Engine|Steam Workshop|No HUD|\d+\s+(?:Players|Survivors)|(?:VScript|RNG|HD|4K)[ :,-]+[a-z0-9 +/_:-]{1,32})[ \t]*\]|" +
        @"【[ \t]*(?:[a-z0-9][a-z0-9.+/_:-]{0,31}|Source Engine|Steam Workshop|No HUD|\d+\s+(?:Players|Survivors)|(?:VScript|RNG|HD|4K)[ :,-]+[a-z0-9 +/_:-]{1,32})[ \t]*】|" +
        @"\b(?:Bill|Francis|Louis|Zoey|Coach|Ellis|Nick|Rochelle|Tank|Witch|Hunter|Smoker|Boomer|Charger|Jockey|Spitter|" +
        @"AK[- ]?(?:47|74)|AKM|M16(?:A[1-4])?|M4(?:A1)?|SG[- ]?552|SCAR(?:[- ][HL])?|M60|" +
        @"Uzi|MAC[- ]?10|MP[- ]?5(?:SD)?|Mini[- ]?14|AWP|SPAS(?:[- ]?12)?|M1014|" +
        @"Glock(?:[- ]?\d{2})?|Desert Eagle|P90|UMP[- ]?45|SSG[- ]?08|" +
        @"VScript|L4D2?|Source Engine|SourceMod|Squirrel|Steam Workshop|Steam|RNG|HUD|VPK|VTF|VMT|BSP|MDL)\b")]
    private static partial Regex ProtectedTextRegex();
}
