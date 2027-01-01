using Avalonia.Media.Imaging;
using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LytVpk.Avalonia.Services;

internal sealed record WorkshopItem {
    [JsonPropertyName("publishedfileid")] public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    [JsonPropertyName("description")] public string? DetailDescription { get; init; }
    [JsonPropertyName("file_description")] public string? FileDescription { get; init; }
    [JsonPropertyName("preview_url")] public string? PreviewUrl { get; init; }
    [JsonPropertyName("cover_url")] public string? CoverUrl { get; init; }
    [JsonPropertyName("file_url")] public string? FileUrl { get; init; }
    [JsonPropertyName("filename")] public string? FileName { get; init; }
    [JsonPropertyName("file_size"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? FileSize { get; init; }
    [JsonPropertyName("time_updated"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? TimeUpdated { get; init; }
    [JsonPropertyName("file_type")] public int FileType { get; init; }
    [JsonPropertyName("creator")] public string? Creator { get; init; }
    public string? Author { get; init; }
    [JsonIgnore] public string? AuthorLabel => string.IsNullOrWhiteSpace(Author) ? Creator : Author;
    [JsonIgnore] public string? BestCoverUrl => WorkshopService.TryHttps(CoverUrl, out _) ? CoverUrl : PreviewUrl;
    [JsonIgnore] public DateTimeOffset? UpdatedAt => TimeUpdated is > 0 ? DateTimeOffset.FromUnixTimeSeconds(TimeUpdated.Value) : null;
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] public long? Views { get; init; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] public long? Subscriptions { get; init; }
    [JsonIgnore] public bool HasSubscriptions => Subscriptions.HasValue;
    [JsonIgnore] public bool HasViews => Views.HasValue;
    [JsonIgnore] public bool HasCounts => HasSubscriptions || HasViews;
    public WorkshopTag[]? Tags { get; init; }
    public int Result { get; init; }
    [JsonPropertyName("child_items")] public WorkshopItem[]? ChildItems { get; init; }
    [JsonPropertyName("required_items")] public WorkshopItem[]? RequiredItems { get; init; }
    public WorkshopChild[]? Children { get; init; }
    [JsonIgnore]
    public string? Description => !string.IsNullOrWhiteSpace(DetailDescription) ? DetailDescription
        : !string.IsNullOrWhiteSpace(FileDescription) ? FileDescription : null;
    [JsonIgnore] public string ItemType => FileType == 2 ? "合集" : "物品";
    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Title) ? Id : Title.Trim();
    [JsonIgnore] public string DownloadFileName => string.IsNullOrWhiteSpace(FileName) ? $"{Id}.vpk" : Path.GetFileName(FileName);
    [JsonIgnore] public string DownloadSize => FileSize is >= 0 ? Files.FormatSize(FileSize.Value) : "大小未知";
}

internal sealed record WorkshopTag(string Tag);
internal sealed record WorkshopChild([property: JsonPropertyName("publishedfileid")] string Id);
internal sealed record DownloadRecord(string Id, string Title, string Status, string? Path, DateTimeOffset Time) {
    public string? PreviewUrl { get; init; }
    [JsonIgnore] public bool IsCompleted => Status == "已完成";
    [JsonIgnore] public bool IsFailed => Status == "失败";
    public string DateText => Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
internal sealed record WorkshopDownloadGroup(WorkshopItem Source, WorkshopItem[] Files) {
    public string Label => $"{Source.Label}  ·  #{Source.Id}";
}
internal sealed record WorkshopSearch(WorkshopItem[] Items, int Total);
internal sealed record TransferProgress(long Bytes, long? Total, string Title) {
    public double Percent => Total is > 0 ? Math.Clamp(100d * Bytes / Total.Value, 0, 100) : 0;
    public string SizeText => Files.FormatSize(Bytes) +
        (Total is > 0 ? $" / {Files.FormatSize(Total.Value)}" : "");
    public string Text => $"{Title} · {SizeText}";
}

internal static class WorkshopService {
    internal sealed record Envelope(WorkshopResponse? Response);
    internal sealed record WorkshopResponse([property: JsonPropertyName("publishedfiledetails")] WorkshopItem[]? Items, int Total);
    private const int GameId = 550;
    private const ulong SteamId64Base = 76561197960265728UL;
    private static HttpClient _client = NetworkConfig.CreateHttpClient(NetworkConfig.ProxySystem, null);
    private static System.Net.IPAddress? _preferredCdnIp;
    private static string? _preferredCdnIpCategory;
    private static string? _customApiUrl;
    private static bool _manualProxyActive;
    private static long _networkGeneration;
    private static HttpClient Client => Volatile.Read(ref _client);
    private static readonly ConcurrentDictionary<string, string> CreatorNames = new(StringComparer.Ordinal);
    internal sealed record MiniProfileResponse([property: JsonPropertyName("persona_name")] string? PersonaName);

    public static void ConfigureNetwork(AppSettings settings) {
        var generation = Interlocked.Increment(ref _networkGeneration);
        var proxyActive = NetworkConfig.IsManualProxy(settings.ProxyMode) &&
                          NetworkConfig.TryParseProxyUrl(settings.ProxyUrl, out _, out _);
        var optimizeEnabled = settings.IpOptimizeEnabled != false;

        Volatile.Write(ref _customApiUrl, settings.CustomApiUrl);
        Volatile.Write(ref _manualProxyActive, proxyActive);

        System.Net.IPAddress? effectiveIp = null;
        if (proxyActive) {
            // Upstream behavior: when proxy is active, pause IP optimization completely and route all traffic via proxy.
            Volatile.Write(ref _preferredCdnIp, null);
            Volatile.Write(ref _preferredCdnIpCategory, null);
        } else if (optimizeEnabled) {
            effectiveIp = Volatile.Read(ref _preferredCdnIp);
        }

        var next = NetworkConfig.CreateHttpClient(settings.ProxyMode, settings.ProxyUrl, effectiveIp);
        if (generation == Volatile.Read(ref _networkGeneration)) {
            var previous = Interlocked.Exchange(ref _client, next);
            NetworkConfig.RetireHttpClient(previous);
        } else {
            next.Dispose();
        }
    }

    public static (string? Ip, string? Category) PreferredCdnIp =>
        (Volatile.Read(ref _preferredCdnIp)?.ToString(), Volatile.Read(ref _preferredCdnIpCategory));

    public static async Task<IReadOnlyList<IpProbeResult>> ProbeCdnIpsAsync(AppSettings settings, CancellationToken token) {
        if (NetworkConfig.IsManualProxy(settings.ProxyMode))
            throw new InvalidOperationException("手动代理模式下已暂停 IP 优选。");

        var generation = Volatile.Read(ref _networkGeneration);
        var candidates = await NetworkConfig.FetchIpPoolAsync(settings.ApiLine, settings.CustomApiUrl,
            settings.ProxyMode, settings.ProxyUrl, token).ConfigureAwait(false);
        var results = await NetworkConfig.ProbeIpsAsync(candidates, token).ConfigureAwait(false);
        var best = results.Where(r => r.Ok).OrderBy(r => r.ElapsedMs).FirstOrDefault();

        if (best is not null &&
            generation == Volatile.Read(ref _networkGeneration) &&
            !NetworkConfig.IsManualProxy(settings.ProxyMode) &&
            settings.IpOptimizeEnabled != false &&
            System.Net.IPAddress.TryParse(best.Option.Ip, out var ip)) {
            Volatile.Write(ref _preferredCdnIp, ip);
            Volatile.Write(ref _preferredCdnIpCategory, best.Option.Category);
            var next = NetworkConfig.CreateHttpClient(settings.ProxyMode, settings.ProxyUrl, ip);
            var previous = Interlocked.Exchange(ref _client, next);
            NetworkConfig.RetireHttpClient(previous);
        }

        return results;
    }

    private static string BaseUrl(string line) =>
        NetworkConfig.ResolveWorkshopBaseUrl(line, Volatile.Read(ref _customApiUrl), Volatile.Read(ref _manualProxyActive));

    public static string BrowserUrl(string id) => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";
    public static string ProfileUrl(string steamId64) => $"https://steamcommunity.com/profiles/{steamId64}";
    public static string BrowserHome => $"https://steamcommunity.com/app/{GameId}/workshop/";

    public static string? TryParseId(string? input) {
        var value = input?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (CanonicalId(value) is { } numeric)
            return numeric;
        var url = value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0)
            return null;

        var path = uri.AbsolutePath.TrimEnd('/');
        if (uri.Scheme == "lytvpk" && IsHost(uri, "workshop"))
            return CanonicalId(path.Trim('/'));
        if (uri.Scheme is not ("https" or "http"))
            return null;

        if ((IsHost(uri, "steamcommunity.com") || IsHost(uri, "steampowered.com") || IsHost(uri, "l4d2ws.com")) &&
            (path.Equals("/sharedfiles/filedetails", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("/workshop/filedetails", StringComparison.OrdinalIgnoreCase))) {
            var ids = uri.Query.TrimStart('?').Split('&').Where(part => part.StartsWith("id=", StringComparison.OrdinalIgnoreCase)).ToArray();
            return ids is [var id] ? CanonicalId(Uri.UnescapeDataString(id[3..])) : null;
        }

        if (IsHost(uri, "steamworkshop.download") && path.StartsWith("/view/", StringComparison.OrdinalIgnoreCase))
            return CanonicalId(path[6..]);
        return null;
    }

    private static bool IsHost(Uri uri, string host) =>
        uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) ||
        uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase);

    private static string? CanonicalId(string value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture) : null;

    public static async Task<WorkshopSearch> SearchAsync(string line, int page, string search, string sort, string fileType,
        string? tag, CancellationToken token) {
        var url = $"{BaseUrl(line)}/list?page={page}&q={Uri.EscapeDataString(search)}&sort={sort}&filetype={fileType}";
        if (!string.IsNullOrEmpty(tag))
            url += "&tags=" + Uri.EscapeDataString(tag);

        var result = await Client.GetFromJsonAsync(url, AppJsonContext.Default.Envelope, token).ConfigureAwait(false);
        return new(result?.Response?.Items ?? [], result?.Response?.Total ?? 0);
    }

    public static async Task<WorkshopItem> DetailAsync(string line, string id, CancellationToken token) {
        var result = await Client.GetFromJsonAsync($"{BaseUrl(line)}/detail?id={id}&with_previews=1", AppJsonContext.Default.Envelope, token)
            .ConfigureAwait(false);
        return result?.Response?.Items?.FirstOrDefault(item => item.Id == id)
            ?? throw new InvalidDataException("找不到这个工坊物品。");
    }

    public static string? TryGetCachedCreatorName(string? steamId64) =>
        !string.IsNullOrWhiteSpace(steamId64) && CreatorNames.TryGetValue(steamId64, out var cached) ? cached : null;

    public static async Task<string?> GetCreatorNameAsync(string? steamId64, CancellationToken token) {
        if (string.IsNullOrWhiteSpace(steamId64) ||
            !ulong.TryParse(steamId64, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
            id <= SteamId64Base)
            return null;

        if (CreatorNames.TryGetValue(steamId64, out var cached))
            return cached;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        request.CancelAfter(TimeSpan.FromSeconds(6));
        try {
            var accountId = id - SteamId64Base;
            var profile = await Client.GetFromJsonAsync(
                $"https://steamcommunity.com/miniprofile/{accountId}/json", AppJsonContext.Default.MiniProfileResponse, request.Token).ConfigureAwait(false);
            var name = profile?.PersonaName?.Trim();
            if (string.IsNullOrEmpty(name))
                return null;
            CreatorNames[steamId64] = name;
            return name;
        } catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or
                                             JsonException or IOException) {
            return null;
        }
    }

    public static async Task<WorkshopItem[]> GetDownloadsAsync(string line, WorkshopItem item, CancellationToken token) {
        var groups = await ResolveDownloadsAsync(line, [item], token).ConfigureAwait(false);
        return groups[0].Files.Length > 0 ? groups[0].Files
            : throw new InvalidDataException("服务没有返回可下载的 VPK，可在 Steam 工坊订阅此物品。");
    }

    public static async Task<WorkshopDownloadGroup[]> ResolveDownloadsAsync(string line, IReadOnlyList<WorkshopItem> sources,
        CancellationToken token) {
        var known = new Dictionary<string, WorkshopItem>(StringComparer.Ordinal);
        foreach (var source in sources) {
            foreach (var item in (source.ChildItems ?? []).Concat(source.RequiredItems ?? []).Prepend(source)) {
                if (TryParseId(item.Id) is { } canonical && canonical == item.Id && (!known.TryGetValue(item.Id, out var other) ||
                    string.IsNullOrWhiteSpace(other.PreviewUrl)))
                    known[item.Id] = item;
            }
        }
        var allItems = new Dictionary<string, WorkshopItem>(StringComparer.Ordinal);
        var pending = known.Keys.Concat(sources.SelectMany(RelatedIds))
            .Where(id => TryParseId(id) is { } canonical && canonical == id).Distinct(StringComparer.Ordinal).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (pending.Length > 0) {
            if (seen.Count + pending.Length > 1000)
                throw new InvalidDataException("解析范围包含超过 1000 个工坊物品，请分批解析。");

            List<string> children = [];
            foreach (var batch in pending.Chunk(100)) {
                foreach (var id in batch)
                    seen.Add(id);
                using var response = await Client.PostAsJsonAsync($"{BaseUrl(line)}/parse", batch, AppJsonContext.Default.StringArray, token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var details = await response.Content.ReadFromJsonAsync(AppJsonContext.Default.WorkshopItemArray, token).ConfigureAwait(false) ?? [];
                foreach (var detail in details) {
                    if (!batch.Contains(detail.Id, StringComparer.Ordinal))
                        continue;
                    known.TryGetValue(detail.Id, out var fallback);
                    allItems[detail.Id] = detail with {
                        Title = string.IsNullOrWhiteSpace(detail.Title) ? fallback?.Title ?? "" : detail.Title,
                        PreviewUrl = TryHttps(detail.PreviewUrl, out _) ? detail.PreviewUrl : fallback?.PreviewUrl,
                        FileName = string.IsNullOrWhiteSpace(detail.FileName) ? fallback?.FileName : detail.FileName,
                        FileSize = detail.FileSize ?? fallback?.FileSize,
                        DetailDescription = detail.Description ?? fallback?.Description
                    };
                    children.AddRange(RelatedIds(detail));
                }
            }

            pending = children.Where(id => !seen.Contains(id) && TryParseId(id) is { } canonical && canonical == id)
                .Distinct(StringComparer.Ordinal).ToArray();
        }

        return sources.Select(source => {
            var items = new List<WorkshopItem>();
            var queued = new Queue<string>(RelatedIds(source).Prepend(source.Id));
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (queued.TryDequeue(out var id)) {
                if (!visited.Add(id) || !allItems.TryGetValue(id, out var detail))
                    continue;
                if (detail.Result == 1 && TryHttps(detail.FileUrl, out _))
                    items.Add(detail);
                foreach (var child in RelatedIds(detail))
                    queued.Enqueue(child);
            }
            return new WorkshopDownloadGroup(allItems.GetValueOrDefault(source.Id, source), items.ToArray());
        }).ToArray();
    }

    private static IEnumerable<string> RelatedIds(WorkshopItem item) =>
        (item.Children ?? []).Select(child => child.Id)
            .Concat((item.ChildItems ?? []).Select(child => child.Id))
            .Concat((item.RequiredItems ?? []).Select(child => child.Id));

    public static async Task<Dictionary<string, WorkshopItem>> FetchItemsAsync(string line, IReadOnlyList<string> ids,
        CancellationToken token) {
        var result = new Dictionary<string, WorkshopItem>(StringComparer.Ordinal);
        var validIds = ids.Select(TryParseId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        foreach (var batch in validIds.Chunk(100)) {
            using var response = await Client.PostAsJsonAsync($"{BaseUrl(line)}/parse", batch, AppJsonContext.Default.StringArray, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var details = await response.Content.ReadFromJsonAsync(AppJsonContext.Default.WorkshopItemArray, token).ConfigureAwait(false) ?? [];
            foreach (var detail in details) {
                if (!string.IsNullOrWhiteSpace(detail.Id))
                    result[detail.Id] = detail;
            }
        }
        return result;
    }

    public static async Task<string?> DownloadCoverAsync(string vpkPath, string? coverUrl, CancellationToken token) {
        const int maxLength = 8 * 1024 * 1024;
        if (!TryHttps(coverUrl, out var uri))
            return null;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        request.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, request.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"封面链接返回的不是图片（{mediaType}）。");
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength > maxLength)
            throw new InvalidDataException("封面图片超过 8 MB 上限。");

        await using var input = await response.Content.ReadAsStreamAsync(request.Token).ConfigureAwait(false);
        await using var buffer = contentLength is > 0 and <= maxLength ? new MemoryStream((int)contentLength.Value) : new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16384);
        try {
            int count;
            while ((count = await input.ReadAsync(chunk, request.Token).ConfigureAwait(false)) > 0) {
                if (buffer.Length + count > maxLength)
                    throw new InvalidDataException("封面图片超过 8 MB 上限。");
                buffer.Write(chunk, 0, count);
            }
        } finally {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        var bytes = buffer.ToArray();
        if (bytes.Length == 0)
            throw new InvalidDataException("封面图片内容为空。");

        var ext = ResolveImageExtension(mediaType, uri, bytes);
        return ModLibrary.SaveThumbnailBytes(vpkPath, bytes, ext);
    }

    private static string ResolveImageExtension(string? mediaType, Uri uri, byte[] bytes) {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return ".png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 6 && bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F')
            return ".gif";
        if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
            bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
            return ".webp";

        return mediaType?.ToLowerInvariant() switch {
            "image/png" => ".png",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/jpeg" or "image/jpg" => ".jpg",
            _ => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch {
                ".png" => ".png",
                ".gif" => ".gif",
                ".webp" => ".webp",
                _ => ".jpg"
            }
        };
    }

    public static string GetPartialPath(string root, WorkshopItem item, string? overwriteTargetPath = null) {
        var targetDir = !string.IsNullOrWhiteSpace(overwriteTargetPath)
            ? (Path.GetDirectoryName(overwriteTargetPath) ?? root)
            : root;
        var suffix = !string.IsNullOrWhiteSpace(overwriteTargetPath) ? "-upd" : "";
        return Path.Combine(targetDir, $".lytvpk-dl-{item.Id}{suffix}.part");
    }

    public static void DeletePartialDownload(string root, WorkshopItem item, string? overwriteTargetPath = null) {
        var partPath = GetPartialPath(root, item, overwriteTargetPath);
        TryDeleteFile(partPath);
        TryDeleteFile(partPath + ".etag");
    }

    private static void TryDeleteFile(string path) {
        try {
            if (File.Exists(path))
                File.Delete(path);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    public static Task<string> DownloadAsync(string root, WorkshopItem item, bool writeMetadata,
        IProgress<TransferProgress> progress, CancellationToken token, string? overwriteTargetPath = null) =>
        DownloadAsync(Client, root, item, writeMetadata, progress, token, overwriteTargetPath);

    internal static async Task<string> DownloadAsync(HttpClient client, string root, WorkshopItem item, bool writeMetadata,
        IProgress<TransferProgress> progress, CancellationToken token, string? overwriteTargetPath = null) {
        if (TryParseId(item.Id) != item.Id || !TryHttps(item.FileUrl, out var url))
            throw new InvalidDataException("无效的工坊下载地址。");

        var isOverwrite = !string.IsNullOrWhiteSpace(overwriteTargetPath);
        var target = isOverwrite ? overwriteTargetPath! : Path.Combine(root, $"{item.Id}.vpk");
        var targetDir = Path.GetDirectoryName(target) ?? root;
        Files.CheckDirectory(targetDir);
        var metaTarget = Path.ChangeExtension(target, ".meta");
        if (!isOverwrite && File.Exists(target))
            throw new IOException($"已存在同名文件：{item.Id}.vpk");
        if (!isOverwrite && writeMetadata && File.Exists(metaTarget))
            throw new IOException($"已存在同名工坊信息：{item.Id}.meta");

        var partPath = GetPartialPath(root, item, overwriteTargetPath);
        var etagPath = partPath + ".etag";

        for (var attempt = 0; attempt < 2; attempt++) {
            var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
            var ifRange = existing > 0 && File.Exists(etagPath) ? ReadValidator(etagPath) : null;

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0) {
                request.Headers.Range = new RangeHeaderValue(existing, null);
                if (!string.IsNullOrWhiteSpace(ifRange))
                    request.Headers.TryAddWithoutValidation("If-Range", ifRange);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0) {
                var fullLength = response.Content.Headers.ContentRange?.Length;
                if (fullLength.HasValue && fullLength.Value == existing) {
                    return FinalizeDownload(partPath, etagPath, target, item, writeMetadata, isOverwrite, token);
                }
                TryDeleteFile(partPath);
                TryDeleteFile(etagPath);
                if (attempt == 0)
                    continue;
            }

            response.EnsureSuccessStatusCode();

            var isResume = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (isResume && response.Content.Headers.ContentRange?.From is { } from && from != existing) {
                TryDeleteFile(partPath);
                TryDeleteFile(etagPath);
                if (attempt == 0)
                    continue;
                throw new IOException("服务端返回的续传偏移量与本地不一致。");
            }

            var totalLength = isResume
                ? (response.Content.Headers.ContentRange?.Length ??
                   (response.Content.Headers.ContentLength.HasValue ? response.Content.Headers.ContentLength.Value + existing : null))
                : response.Content.Headers.ContentLength;

            var validator = response.Headers.ETag is { IsWeak: false } etag
                ? etag.Tag
                : response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(validator)) {
                try { File.WriteAllText(etagPath, validator); } catch (IOException) { }
            } else {
                TryDeleteFile(etagPath);
            }

            var received = isResume ? existing : 0L;
            progress.Report(new(received, totalLength, item.Label));

            var mode = isResume ? FileMode.Append : FileMode.Create;
            await using (var output = new FileStream(partPath, mode, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false)) {
                var buffer = ArrayPool<byte>.Shared.Rent(81920);
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                try {
                    var last = 0L;
                    while (true) {
                        readCts.CancelAfter(TimeSpan.FromSeconds(45));
                        int read;
                        try {
                            read = await input.ReadAsync(buffer.AsMemory(0, 81920), readCts.Token).ConfigureAwait(false);
                        } catch (OperationCanceledException) when (!token.IsCancellationRequested) {
                            throw new TimeoutException("下载读取超时，请重试。");
                        }
                        if (read <= 0)
                            break;
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        received += read;
                        if (Environment.TickCount64 - last < 200)
                            continue;
                        progress.Report(new(received, totalLength, item.Label));
                        last = Environment.TickCount64;
                    }
                } finally {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            if (totalLength.HasValue && received != totalLength.Value)
                throw new EndOfStreamException("工坊下载未完成。");

            return FinalizeDownload(partPath, etagPath, target, item, writeMetadata, isOverwrite, token);
        }

        throw new IOException("工坊下载失败，请重试。");
    }

    private static string FinalizeDownload(string partPath, string etagPath, string target, WorkshopItem item,
        bool writeMetadata, bool isOverwrite, CancellationToken token) {
        try {
            VpkArchive.Open(partPath);
        } catch (InvalidDataException) {
            TryDeleteFile(partPath);
            TryDeleteFile(etagPath);
            throw;
        }
        token.ThrowIfCancellationRequested();
        File.Move(partPath, target, overwrite: isOverwrite);
        TryDeleteFile(etagPath);
        if (writeMetadata)
            ModLibrary.WriteWorkshopDownloadMeta(target, item, overwrite: isOverwrite);
        return target;
    }

    private static string? ReadValidator(string etagPath) {
        try {
            var value = File.ReadAllText(etagPath).Trim();
            return value.Length > 0 ? value : null;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    public static async Task<Bitmap?> LoadPreviewAsync(string? url, int width, CancellationToken token) {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        request.CancelAfter(TimeSpan.FromSeconds(15));
        try {
            await using var input = await PreviewAsync(url, width, request.Token).ConfigureAwait(false);
            if (input is null || request.IsCancellationRequested)
                return null;
            return width > 0 ? Bitmap.DecodeToWidth(input, width) : new Bitmap(input);
        } catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or
                                             IOException or InvalidOperationException or ArgumentException) {
            return null;
        }
    }

    private static async Task<MemoryStream?> PreviewAsync(string? value, int width, CancellationToken token) {
        const int maxLength = 5 * 1024 * 1024;
        if (!TryHttps(value, out var original))
            return null;

        var target = NetworkConfig.ApplySteamThumbnailParams(original, width);
        using var response = await Client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var contentLength = response.Content.Headers.ContentLength;
        if (!response.IsSuccessStatusCode || contentLength > maxLength ||
            response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
            return null;
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var capacity = contentLength is > 0 and <= maxLength ? (int)contentLength.Value : 0;
        var buffer = capacity > 0 ? new MemoryStream(capacity) : new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16384);
        try {
            int count;
            while ((count = await input.ReadAsync(chunk, token).ConfigureAwait(false)) > 0) {
                if (buffer.Length + count > maxLength) {
                    await buffer.DisposeAsync();
                    return null;
                }
                buffer.Write(chunk, 0, count);
            }
            if (buffer.Length == 0) {
                await buffer.DisposeAsync();
                return null;
            }
            buffer.Position = 0;
            return buffer;
        } catch {
            await buffer.DisposeAsync();
            throw;
        } finally {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    internal static bool TryHttps(string? value, out Uri uri) {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme == "https" && parsed.UserInfo.Length == 0) {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }
}