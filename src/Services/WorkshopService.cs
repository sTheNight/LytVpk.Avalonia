using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LytVpk.Avalonia.Services;

internal sealed record WorkshopItem
{
    [JsonPropertyName("publishedfileid")] public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    [JsonPropertyName("description")] public string? DetailDescription { get; init; }
    [JsonPropertyName("file_description")] public string? FileDescription { get; init; }
    [JsonPropertyName("preview_url")] public string? PreviewUrl { get; init; }
    [JsonPropertyName("file_url")] public string? FileUrl { get; init; }
    [JsonPropertyName("file_type")] public int FileType { get; init; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] public long? Views { get; init; }
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] public long? Subscriptions { get; init; }
    public int Result { get; init; }
    [JsonPropertyName("child_items")] public WorkshopItem[]? ChildItems { get; init; }
    [JsonPropertyName("required_items")] public WorkshopItem[]? RequiredItems { get; init; }
    public WorkshopChild[]? Children { get; init; }
    [JsonIgnore] public string? Description => !string.IsNullOrWhiteSpace(DetailDescription) ? DetailDescription
        : !string.IsNullOrWhiteSpace(FileDescription) ? FileDescription : null;
    [JsonIgnore] public string Caption => $"{(FileType == 2 ? "合集" : "工坊物品")}  ·  {Id}";
    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Title) ? Id : Title;
}

internal sealed record WorkshopChild([property: JsonPropertyName("publishedfileid")] string Id);
internal sealed record DownloadRecord(string Id, string Title, string Status, string? Path, DateTimeOffset Time)
{
    public string DateText => Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
internal sealed record WorkshopSearch(WorkshopItem[] Items, int Total);
internal sealed record TransferProgress(long Bytes, long? Total, string Title)
{
    public double Percent => Total is > 0 ? Math.Clamp(100d * Bytes / Total.Value, 0, 100) : 0;
    public string SizeText => Files.FormatSize(Bytes) +
        (Total is > 0 ? $" / {Files.FormatSize(Total.Value)}" : "");
    public string Text => $"{Title} · {SizeText}";
}

internal static class WorkshopService
{
    private sealed record Envelope(WorkshopResponse? Response);
    private sealed record WorkshopResponse([property: JsonPropertyName("publishedfiledetails")] WorkshopItem[]? Items, int Total);
    private const int GameId = 550;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(22) };

    private static string BaseUrl(string line) => line == "backup"
        ? "https://lytvpk-backup.laoyutang.cn" : "https://l4d2-workshop-api.laoyutang.cn/v1";

    public static string BrowserUrl(string id) => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";
    public static string BrowserHome => $"https://steamcommunity.com/app/{GameId}/workshop/";

    public static string? TryParseId(string? input)
    {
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
             path.Equals("/workshop/filedetails", StringComparison.OrdinalIgnoreCase)))
        {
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
        string? tag, CancellationToken token)
    {
        var url = $"{BaseUrl(line)}/list?page={page}&q={Uri.EscapeDataString(search)}&sort={sort}&filetype={fileType}";
        if (!string.IsNullOrEmpty(tag))
            url += "&tags=" + Uri.EscapeDataString(tag);

        var result = await Client.GetFromJsonAsync<Envelope>(url, StateStore.Json, token).ConfigureAwait(false);
        return new(result?.Response?.Items ?? [], result?.Response?.Total ?? 0);
    }

    public static async Task<WorkshopItem> DetailAsync(string line, string id, CancellationToken token)
    {
        var result = await Client.GetFromJsonAsync<Envelope>($"{BaseUrl(line)}/detail?id={id}&with_previews=1", StateStore.Json, token)
            .ConfigureAwait(false);
        return result?.Response?.Items?.FirstOrDefault(item => item.Id == id)
            ?? throw new InvalidDataException("找不到这个工坊物品。");
    }

    public static async Task<WorkshopItem[]> GetDownloadsAsync(string line, WorkshopItem item, CancellationToken token)
    {
        List<string> known = [item.Id];
        known.AddRange((item.ChildItems ?? []).Select(child => child.Id));
        known.AddRange((item.RequiredItems ?? []).Select(child => child.Id));
        var allItems = new Dictionary<string, WorkshopItem>(StringComparer.Ordinal);
        var pending = known.Where(id => TryParseId(id) == id).Distinct(StringComparer.Ordinal).ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (pending.Length > 0)
        {
            List<string> children = [];
            foreach (var batch in pending.Chunk(100))
            {
                foreach (var id in batch)
                    seen.Add(id);
                using var response = await Client.PostAsJsonAsync($"{BaseUrl(line)}/parse", batch, StateStore.Json, token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var details = await response.Content.ReadFromJsonAsync<WorkshopItem[]>(StateStore.Json, token).ConfigureAwait(false) ?? [];
                foreach (var detail in details)
                {
                    if (!seen.Contains(detail.Id) || detail.Result != 1)
                        continue;
                    allItems[detail.Id] = detail;
                    children.AddRange((detail.Children ?? []).Select(child => child.Id));
                }
            }

            pending = children.Where(id => !seen.Contains(id) && TryParseId(id) == id)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (seen.Count + pending.Length > 1000)
                throw new InvalidDataException("合集包含超过 1000 个工坊物品，请分批下载。");
        }

        var downloadable = allItems.Values.Where(detail => TryHttps(detail.FileUrl, out _)).ToArray();
        return downloadable.Length > 0
            ? downloadable : throw new InvalidDataException("服务没有返回可下载的 VPK，可在 Steam 工坊订阅此物品。");
    }

    public static async Task<string> DownloadAsync(string root, WorkshopItem item, bool writeMetadata,
        IProgress<TransferProgress> progress, CancellationToken token)
    {
        if (TryParseId(item.Id) != item.Id || !TryHttps(item.FileUrl, out var url))
            throw new InvalidDataException("无效的工坊下载地址。");

        Files.CheckDirectory(root);
        var target = Path.Combine(root, $"{item.Id}.vpk");
        var metaTarget = Path.ChangeExtension(target, ".meta");
        if (File.Exists(target))
            throw new IOException($"已存在同名文件：{item.Id}.vpk");
        if (writeMetadata && File.Exists(metaTarget))
            throw new IOException($"已存在同名工坊信息：{item.Id}.meta");

        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        progress.Report(new(0, length, item.Label));
        var temporary = Path.Combine(root, $".lytvpk-{Guid.NewGuid():N}.tmp");
        var metaTemporary = temporary + ".meta";
        try
        {
            long received = 0;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                var last = 0L;
                int read;
                while ((read = await input.ReadAsync(buffer, token).AsTask().WaitAsync(TimeSpan.FromSeconds(45), token).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    received += read;
                    if (Environment.TickCount64 - last < 200)
                        continue;
                    progress.Report(new(received, length, item.Label));
                    last = Environment.TickCount64;
                }
            }
            if (length.HasValue && received != length.Value)
                throw new EndOfStreamException("工坊下载未完成。");
            VpkArchive.Open(temporary);
            if (writeMetadata)
            {
                var metadata = new
                {
                    workshop_id = item.Id,
                    title = item.Title,
                    description = item.Description,
                    preview_url = item.PreviewUrl,
                    file_url = item.FileUrl,
                    downloaded_at = DateTimeOffset.UtcNow
                };
                await using var meta = new FileStream(metaTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
                await JsonSerializer.SerializeAsync(meta, metadata, StateStore.Json, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target);
            if (writeMetadata)
            {
                try { File.Move(metaTemporary, metaTarget); }
                catch
                {
                    File.Delete(target);
                    throw;
                }
            }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            if (File.Exists(metaTemporary))
                File.Delete(metaTemporary);
        }
        return target;
    }

    public static async Task<byte[]?> PreviewAsync(string? value, CancellationToken token)
    {
        const int maxLength = 5 * 1024 * 1024;
        if (!TryHttps(value, out var url))
            return null;
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxLength ||
            response.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true)
            return null;
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int count;
        while ((count = await input.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + count > maxLength)
                return null;
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    private static bool TryHttps(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme == "https" && parsed.UserInfo.Length == 0)
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }
}
