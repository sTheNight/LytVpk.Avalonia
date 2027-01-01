using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Services;

internal sealed record CdnIpOption {
    [JsonPropertyName("ip")] public string Ip { get; init; } = "";
    [JsonPropertyName("category")] public string Category { get; init; } = "未分类";
    [JsonPropertyName("recommend")] public string? Recommend { get; init; }

    internal bool IsManualOnly =>
        !string.IsNullOrWhiteSpace(Recommend) &&
        Recommend.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains("手动", StringComparer.Ordinal);
}

internal sealed record IpProbeResult(CdnIpOption Option, bool Ok, long ElapsedMs, string? Error = null);

internal static partial class NetworkConfig {
    internal const string ApiPrimary = "primary";
    internal const string ApiBackup = "backup";
    internal const string ApiCustom = "custom";

    internal const string PrimaryWorkshopBaseUrl = "https://l4d2-workshop-api.laoyutang.cn/v1";
    internal const string BackupWorkshopBaseUrl = "https://lytvpk-backup.laoyutang.cn";

    internal const string ProxySystem = "system";
    internal const string ProxyDirect = "direct";
    internal const string ProxyManual = "manual";

    internal const string SteamCdnDomain = "cdn.steamusercontent.com";

    private static readonly string[] BuiltinSteamCdnIps = [
        "23.59.72.59",
        "23.59.72.42",
        "23.206.175.162",
        "23.206.175.170",
        "23.55.51.221",
        "23.67.75.74"
    ];

    private static readonly HashSet<string> SteamCdnHosts = new(StringComparer.OrdinalIgnoreCase) {
        "cdn.steamusercontent.com",
        "images.steamusercontent.com",
        "steamuserimages-a.akamaihd.net",
        "steamcdn-a.akamaihd.net"
    };

    [GeneratedRegex("^/ugc/[0-9]{1,20}/[0-9a-fA-F]{40}/?$")]
    private static partial Regex UgcThumbnailPathRegex();

    internal static string NormalizeProxyMode(string? mode) => mode?.Trim().ToLowerInvariant() switch {
        ProxyDirect => ProxyDirect,
        ProxyManual => ProxyManual,
        _ => ProxySystem
    };

    internal static bool IsManualProxy(string? mode) => NormalizeProxyMode(mode) == ProxyManual;

    internal static bool IsSteamCdnHost(string? host) =>
        !string.IsNullOrWhiteSpace(host) && SteamCdnHosts.Contains(host.TrimEnd('.'));

    internal static string NormalizeApiLine(string? line) => line?.Trim().ToLowerInvariant() switch {
        ApiBackup => ApiBackup,
        ApiCustom => ApiCustom,
        _ => ApiPrimary
    };

    internal static bool TryParseApiBaseUrl(string? raw, out string? normalized, out string? error) {
        normalized = null;
        error = null;
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) {
            error = "请输入 API 基础地址，例如 https://api.example.com/v1。";
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment)) {
            error = "API 地址格式无效，请使用不含查询参数或账号信息的 http(s):// 地址。";
            return false;
        }

        normalized = uri.AbsoluteUri.TrimEnd('/');
        return true;
    }

    internal static string ResolveWorkshopBaseUrl(string? line, string? customUrl, bool manualProxyActive) {
        var normalizedLine = NormalizeApiLine(line);
        if (normalizedLine == ApiCustom && TryParseApiBaseUrl(customUrl, out var custom, out _))
            return custom!;
        if (manualProxyActive)
            return PrimaryWorkshopBaseUrl;
        return normalizedLine == ApiBackup ? BackupWorkshopBaseUrl : PrimaryWorkshopBaseUrl;
    }

    internal static string IpPoolUrl(string? line, string? customUrl = null) {
        var normalizedLine = NormalizeApiLine(line);
        if (normalizedLine == ApiCustom && TryParseApiBaseUrl(customUrl, out var custom, out _))
            return $"{custom}/ips?domain={SteamCdnDomain}&format=entries";
        return normalizedLine == ApiBackup
            ? $"https://lytvpk-backup.laoyutang.cn/ips?domain={SteamCdnDomain}&format=entries"
            : $"https://lytvpk-get-ips.laoyutang.cn/?domain={SteamCdnDomain}&format=entries";
    }

    internal static IReadOnlyList<CdnIpOption> BuiltinIpOptions() =>
        BuiltinSteamCdnIps.Select(ip => new CdnIpOption { Ip = ip, Category = "内置" }).ToArray();

    internal static bool TryParseProxyUrl(string? raw, out Uri? uri, out string? error) {
        uri = null;
        error = null;
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) {
            error = "请输入代理地址，例如 http://127.0.0.1:7890。";
            return false;
        }

        if (value.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase))
            value = "socks5://" + value[10..];

        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            string.IsNullOrWhiteSpace(parsed.Host) ||
            string.IsNullOrEmpty(parsed.GetComponents(UriComponents.Port, UriFormat.Unescaped)) ||
            parsed.Port is <= 0 or > 65535) {
            error = "代理地址格式无效，请包含协议、主机和端口。";
            return false;
        }

        var scheme = parsed.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "socks4" or "socks4a" or "socks5")) {
            error = $"不支持的代理协议：{parsed.Scheme}。";
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>
    /// Creates an HttpClient handler aligned with upstream LytVPK behavior:
    /// - When manual proxy is enabled, no IP pinning or custom DNS is installed; the original hostname goes to the proxy.
    /// - Otherwise, if preferredCdnIp is set, Steam CDN hosts dial that IP directly while preserving TLS SNI and Host header.
    /// </summary>
    internal static SocketsHttpHandler CreateHandler(string? proxyMode, string? proxyUrl, IPAddress? preferredCdnIp = null) {
        var handler = new SocketsHttpHandler {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        switch (NormalizeProxyMode(proxyMode)) {
            case ProxyManual when TryParseProxyUrl(proxyUrl, out var uri, out _):
                var proxy = new WebProxy(uri!);
                if (!string.IsNullOrEmpty(uri!.UserInfo)) {
                    var parts = uri.UserInfo.Split(':', 2);
                    var user = Uri.UnescapeDataString(parts[0]);
                    var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
                    proxy.Credentials = new NetworkCredential(user, pass);
                }
                handler.UseProxy = true;
                handler.Proxy = proxy;
                return handler;
            case ProxyDirect:
                handler.UseProxy = false;
                break;
            default:
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
                break;
        }

        if (preferredCdnIp is not null) {
            var pinned = preferredCdnIp;
            handler.ConnectCallback = async (context, token) => {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try {
                    if (IsSteamCdnHost(context.DnsEndPoint.Host))
                        await socket.ConnectAsync(new IPEndPoint(pinned, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                    else
                        await socket.ConnectAsync(context.DnsEndPoint, token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                } catch {
                    socket.Dispose();
                    throw;
                }
            };
        }

        return handler;
    }

    internal static HttpClient CreateHttpClient(string? proxyMode, string? proxyUrl, IPAddress? preferredCdnIp = null,
        TimeSpan? timeout = null) =>
        new(CreateHandler(proxyMode, proxyUrl, preferredCdnIp)) {
            Timeout = timeout ?? TimeSpan.FromSeconds(22)
        };

    internal static void RetireHttpClient(HttpClient? client, TimeSpan? gracePeriod = null) {
        if (client is null)
            return;
        var delay = gracePeriod ?? TimeSpan.FromSeconds(60);
        _ = Task.Delay(delay).ContinueWith(
            static (_, state) => ((HttpClient)state!).Dispose(),
            client,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Applies Steam's native CDN thumbnail sizing parameters to canonical query-free UGC URLs.
    /// Does not rewrite to any third-party image mirror.
    /// </summary>
    internal static Uri ApplySteamThumbnailParams(Uri original, int width) {
        if (width <= 0 ||
            original.Scheme != "https" ||
            !string.IsNullOrEmpty(original.UserInfo) ||
            !string.IsNullOrEmpty(original.Query) ||
            !string.IsNullOrEmpty(original.Fragment) ||
            !IsSteamCdnHost(original.Host) ||
            !UgcThumbnailPathRegex().IsMatch(original.AbsolutePath))
            return original;

        var size = Math.Clamp(width, 64, 1024);
        var path = original.AbsolutePath.TrimEnd('/') + "/";
        var builder = new UriBuilder(original) {
            Path = path,
            Query = $"imw={size}&imh={size}&ima=fit&impolicy=Letterbox"
        };
        return builder.Uri;
    }

    internal static async Task<IReadOnlyList<CdnIpOption>> FetchIpPoolAsync(string? apiLine, string? customApiUrl, string? proxyMode,
        string? proxyUrl, CancellationToken token) {
        using var client = CreateHttpClient(proxyMode, proxyUrl, preferredCdnIp: null, timeout: TimeSpan.FromSeconds(6));
        try {
            var options = await client.GetFromJsonAsync(IpPoolUrl(apiLine, customApiUrl), AppJsonContext.Default.CdnIpOptionArray, token)
                .ConfigureAwait(false);
            if (options is { Length: > 0 }) {
                var valid = options
                    .Where(o => IPAddress.TryParse(o.Ip?.Trim(), out var ip) && ip.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    .Select(o => o with { Ip = o.Ip.Trim(), Category = string.IsNullOrWhiteSpace(o.Category) ? "未分类" : o.Category.Trim() })
                    .DistinctBy(o => o.Ip, StringComparer.Ordinal)
                    .ToArray();
                if (valid.Length > 0)
                    return valid;
            }
        } catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or System.Text.Json.JsonException) {
            // Fall back to built-in Steam CDN IPs just like upstream.
        }
        return BuiltinIpOptions();
    }

    internal static async Task<IReadOnlyList<IpProbeResult>> ProbeIpsAsync(IReadOnlyList<CdnIpOption> candidates, CancellationToken token) {
        var autoCandidates = candidates.Where(c => !c.IsManualOnly).ToArray();
        if (autoCandidates.Length == 0)
            return [];

        using var slots = new SemaphoreSlim(6);
        var tasks = autoCandidates.Select(async option => {
            await slots.WaitAsync(token).ConfigureAwait(false);
            try {
                return await ProbeSingleIpAsync(option, token).ConfigureAwait(false);
            } finally {
                slots.Release();
            }
        }).ToArray();

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<IpProbeResult> ProbeSingleIpAsync(CdnIpOption option, CancellationToken token) {
        if (!IPAddress.TryParse(option.Ip, out var ip))
            return new(option, false, 0, "IP 无效");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();
        using var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try {
            await socket.ConnectAsync(new IPEndPoint(ip, 443), timeout.Token).ConfigureAwait(false);
            sw.Stop();
            return new(option, true, Math.Max(1, sw.ElapsedMilliseconds));
        } catch (Exception ex) when (ex is OperationCanceledException or SocketException) {
            sw.Stop();
            return new(option, false, sw.ElapsedMilliseconds, ex.Message);
        }
    }
}
