using System.Globalization;

namespace LytVpk.Avalonia.Services;

internal sealed record ModUpdateEntry(
    ModItem Mod,
    WorkshopItem Remote,
    DateTimeOffset? LocalTime,
    DateTimeOffset RemoteTime,
    bool IsUnavailable) {
    public string Title => string.IsNullOrWhiteSpace(Mod.Title) ? Remote.Label : Mod.Title;
    public string FileName => Mod.Name;
    public string LocalTimeText => LocalTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "未知";
    public string RemoteTimeText => IsUnavailable ? "工坊已失效" : RemoteTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string RemoteSizeText => IsUnavailable ? "—" : Remote.DownloadSize;
    public bool CanDownload => !IsUnavailable && WorkshopService.TryHttps(Remote.FileUrl, out _);
}

internal sealed record ModUpdateReport(
    int CheckedCount,
    IReadOnlyList<ModUpdateEntry> Updates,
    IReadOnlyList<ModUpdateEntry> Unavailable);

internal static class ModUpdateService {
    private static readonly TimeSpan SkewBuffer = TimeSpan.FromMinutes(1);

    internal static Func<string, IReadOnlyList<string>, CancellationToken, Task<Dictionary<string, WorkshopItem>>> FetchHandler { get; set; } =
        WorkshopService.FetchItemsAsync;

    public static async Task<ModUpdateReport> CheckUpdatesAsync(
        string apiLine,
        IReadOnlyList<ModItem> mods,
        CancellationToken token) {
        var candidates = mods
            .Where(mod => mod.Location != ModLocation.Workshop && WorkshopService.TryParseId(mod.WorkshopId) is not null)
            .ToArray();

        if (candidates.Length == 0)
            return new(0, [], []);

        var ids = candidates
            .Select(mod => WorkshopService.TryParseId(mod.WorkshopId)!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var remoteMap = await FetchHandler(apiLine, ids, token).ConfigureAwait(false);
        var updates = new List<ModUpdateEntry>();
        var unavailable = new List<ModUpdateEntry>();

        foreach (var mod in candidates) {
            var id = WorkshopService.TryParseId(mod.WorkshopId)!;
            var hasMeta = File.Exists(Path.ChangeExtension(mod.Path, ".meta"));
            if (!remoteMap.TryGetValue(id, out var remote) || remote.Result != 1) {
                if (hasMeta) {
                    var placeholder = remote ?? new WorkshopItem { Id = id, Title = mod.Title };
                    unavailable.Add(new(mod, placeholder, mod.InstalledUpdatedAt, DateTimeOffset.MinValue, IsUnavailable: true));
                }
                continue;
            }

            if (remote.UpdatedAt is not { } remoteTime)
                continue;

            var localTime = mod.InstalledUpdatedAt
                ?? (mod.Modified != DateTime.MinValue
                    ? new DateTimeOffset(mod.Modified.ToUniversalTime(), TimeSpan.Zero)
                    : (DateTimeOffset?)null);

            if (localTime is null || remoteTime <= localTime.Value + SkewBuffer)
                continue;

            updates.Add(new(mod, remote, localTime, remoteTime, IsUnavailable: false));
        }

        return new(
            candidates.Length,
            updates.OrderByDescending(entry => entry.RemoteTime).ToArray(),
            unavailable.OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }
}
