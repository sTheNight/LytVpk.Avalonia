using LytVpk.Avalonia.Services;
using LytVpk.Avalonia.ViewModels;
using Xunit;

namespace LytVpk.Avalonia.Tests;

public class NetworkAndCategoriesTests {
    [Theory]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890/")]
    [InlineData("127.0.0.1:7890", "http://127.0.0.1:7890/")]
    [InlineData("socks5h://127.0.0.1:1080", "socks5://127.0.0.1:1080/")]
    [InlineData("socks5://user:pass@127.0.0.1:1080", "socks5://user:pass@127.0.0.1:1080/")]
    public void TryParseProxyUrlAcceptsValidAddresses(string raw, string expected) {
        Assert.True(NetworkConfig.TryParseProxyUrl(raw, out var uri, out var error));
        Assert.Null(error);
        Assert.Equal(expected, uri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://127.0.0.1:21")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://127.0.0.1:99999")]
    public void TryParseProxyUrlRejectsInvalidAddresses(string raw) {
        Assert.False(NetworkConfig.TryParseProxyUrl(raw, out var uri, out var error));
        Assert.Null(uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("https://api.example.com/v1/", "https://api.example.com/v1")]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080")]
    public void TryParseApiBaseUrlNormalizesValidUrls(string raw, string expected) {
        Assert.True(NetworkConfig.TryParseApiBaseUrl(raw, out var normalized, out var error));
        Assert.Null(error);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ftp://api.example.com")]
    [InlineData("https://api.example.com/v1?foo=bar")]
    [InlineData("https://user:pass@api.example.com/v1")]
    public void TryParseApiBaseUrlRejectsInvalidUrls(string raw) {
        Assert.False(NetworkConfig.TryParseApiBaseUrl(raw, out var normalized, out var error));
        Assert.Null(normalized);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ResolveWorkshopBaseUrlRespectsPriorityAndProxy() {
        Assert.Equal(NetworkConfig.PrimaryWorkshopBaseUrl,
            NetworkConfig.ResolveWorkshopBaseUrl(NetworkConfig.ApiPrimary, null, manualProxyActive: false));
        Assert.Equal(NetworkConfig.BackupWorkshopBaseUrl,
            NetworkConfig.ResolveWorkshopBaseUrl(NetworkConfig.ApiBackup, null, manualProxyActive: false));
        Assert.Equal(NetworkConfig.PrimaryWorkshopBaseUrl,
            NetworkConfig.ResolveWorkshopBaseUrl(NetworkConfig.ApiBackup, null, manualProxyActive: true));
        Assert.Equal("https://api.example.com/v1",
            NetworkConfig.ResolveWorkshopBaseUrl(NetworkConfig.ApiCustom, "https://api.example.com/v1/", manualProxyActive: true));
    }

    [Fact]
    public void ApplySteamThumbnailParamsOnlyModifiesCanonicalUgcUrls() {
        var ugc = new Uri("https://images.steamusercontent.com/ugc/1234567890/0123456789abcdef0123456789abcdef01234567/");
        var resized = NetworkConfig.ApplySteamThumbnailParams(ugc, 320);
        Assert.Equal("?imw=320&imh=320&ima=fit&impolicy=Letterbox", resized.Query);

        var other = new Uri("https://example.com/ugc/1234567890/0123456789abcdef0123456789abcdef01234567/");
        Assert.Equal(other, NetworkConfig.ApplySteamThumbnailParams(other, 320));

        var withQuery = new Uri("https://images.steamusercontent.com/ugc/1234567890/0123456789abcdef0123456789abcdef01234567/?imw=100");
        Assert.Equal(withQuery, NetworkConfig.ApplySteamThumbnailParams(withQuery, 320));
    }

    [Fact]
    public void WorkshopCategoriesTranslatesDeduplicatesAndOrdersTags() {
        var tags = new[] {
            new WorkshopTag("Other"),
            new WorkshopTag("Sounds"),
            new WorkshopTag("Campaigns"),
            new WorkshopTag("Special Infected"),
            new WorkshopTag("Miscellaneous"),
            new WorkshopTag("Shotgun")
        };

        var result = WorkshopCategories.FromTags(tags);
        Assert.Equal(["战役", "特殊感染者", "散弹枪", "音效", "其他"], result);
    }

    [Fact]
    public void WorkshopCategoriesFallsBackToRawNamesForUnknownTags() {
        var result = WorkshopCategories.FromTags([new WorkshopTag("CustomTag")]);
        Assert.Equal(["CustomTag"], result);
        Assert.Empty(WorkshopCategories.FromTags(null));
        Assert.Empty(WorkshopCategories.FromTags([]));
    }
}
