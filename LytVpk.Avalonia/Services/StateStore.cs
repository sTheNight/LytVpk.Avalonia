using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LytVpk.Avalonia.Services;

[JsonConverter(typeof(AppThemeJsonConverter))]
internal enum AppTheme {
    System,
    Light,
    Dark
}

internal sealed class AppThemeJsonConverter : JsonConverter<AppTheme> {
    public override AppTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.String) {
            return reader.GetString()?.Trim().ToLowerInvariant() switch {
                "light" => AppTheme.Light,
                "dark" => AppTheme.Dark,
                _ => AppTheme.System
            };
        }

        if (reader.TokenType == JsonTokenType.StartObject) {
            string? kind = null;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject) {
                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;
                var name = reader.GetString();
                reader.Read();
                if (string.Equals(name, "kind", StringComparison.OrdinalIgnoreCase) &&
                    reader.TokenType == JsonTokenType.String)
                    kind = reader.GetString();
                else
                    reader.Skip();
            }

            return kind?.Trim().ToLowerInvariant() switch {
                "light" => AppTheme.Light,
                "dark" => AppTheme.Dark,
                _ => AppTheme.System
            };
        }

        reader.Skip();
        return AppTheme.System;
    }

    public override void Write(Utf8JsonWriter writer, AppTheme value, JsonSerializerOptions options) {
        var text = value switch {
            AppTheme.Light => "light",
            AppTheme.Dark => "dark",
            _ => "system"
        };
        writer.WriteStringValue(text);
    }
}

internal sealed record DirectoryEntry(string Path, string? LastUsed = null);
internal sealed record SavedServer(string Name, string Address, int Weight = 0);
internal sealed record RecentlyConnected(string Name, string Address, long LastConnectedAt);
internal sealed record ServerStorage(List<SavedServer>? Servers, List<RecentlyConnected>? RecentServers);
internal sealed record WatchStorage(List<WorkshopItem>? Items);

internal sealed record AppSettings {
    public string? DefaultDirectory { get; init; }
    public string? LastActiveDirectory { get; init; }
    public List<DirectoryEntry>? SavedDirectories { get; init; } = [];
    public AppTheme Theme { get; init; } = AppTheme.System;
    public bool? UseSystemAccentColor { get; init; }
    public string ApiLine { get; init; } = "primary";
    public string? CustomApiUrl { get; init; }
    public string ProxyMode { get; init; } = "system";
    public string? ProxyUrl { get; init; }
    public bool? IpOptimizeEnabled { get; init; }
    public string? SnapshotDirectory { get; init; }
    public bool? WorkshopMetaEnabled { get; init; }
    public bool? PreferPermanentDelete { get; init; }
    public int? MaxConcurrentDownloads { get; init; }
    public string? TranslateProvider { get; init; }
    public string? TranslateCustomBaseUrl { get; init; }
    public string? TranslateCustomModelId { get; init; }
    public string? TranslateCustomApiKey { get; init; }
}

internal sealed class StateStore {
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        TypeInfoResolver = AppJsonContext.Default
    };

    private readonly string _folder;
    private readonly Lock _historyLock = new();
    internal string? ReadWarning { get; private set; }
    internal AppSettings Settings { get; private set; }
    internal ServerStorage ServerData { get; private set; }
    internal IReadOnlyList<WorkshopItem> WatchLater { get; private set; }
    internal IReadOnlyList<DownloadRecord> DownloadHistory { get; private set; }
    internal ProblemScanSession? ProblemScan { get; private set; }

    public StateStore(string? baseDirectory = null) {
        var roaming = baseDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _folder = Path.Combine(roaming, "LytVPK.Avalonia");
        var legacy = Path.Combine(roaming, "LytVPK");

        Settings = Load("config.json", AppJsonContext.Default.AppSettings, legacy) ?? new();
        ServerData = Load("servers.json", AppJsonContext.Default.ServerStorage, legacy) ?? new([], []);
        WatchLater = Load("workshop_watch_later.json", AppJsonContext.Default.WatchStorage, legacy)?.Items ?? [];
        DownloadHistory = Load("downloads.json", AppJsonContext.Default.ListDownloadRecord) ?? [];
        ProblemScan = Load("problem_scan.json", AppJsonContext.Default.ProblemScanSession);
    }

    private T? Load<T>(string name, JsonTypeInfo<T> typeInfo, string? legacy = null) {
        var path = Path.Combine(_folder, name);
        try {
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), typeInfo);
            if (legacy is not null && File.Exists(Path.Combine(legacy, name)))
                return JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(legacy, name)), typeInfo);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
            ReadWarning = $"无法读取 {name}。{exception.Message}";
        }

        return default;
    }

    public void SaveSettings(AppSettings settings) {
        Save("config.json", settings, AppJsonContext.Default.AppSettings);
        Settings = settings;
    }

    public void SaveServers(ServerStorage servers) {
        Save("servers.json", servers, AppJsonContext.Default.ServerStorage);
        ServerData = servers;
    }

    public void SaveWatchLater(List<WorkshopItem> items) {
        Save("workshop_watch_later.json", new WatchStorage(items), AppJsonContext.Default.WatchStorage);
        WatchLater = items;
    }

    public void AddDownload(DownloadRecord item) {
        lock (_historyLock) {
            var items = DownloadHistory.Prepend(item).Take(200).ToList();
            DownloadHistory = items;
            Save("downloads.json", items, AppJsonContext.Default.ListDownloadRecord);
        }
    }

    public void ClearDownloadHistory() {
        lock (_historyLock) {
            DownloadHistory = [];
            Save("downloads.json", [], AppJsonContext.Default.DownloadRecordArray);
        }
    }

    public void SaveProblemScan(ProblemScanSession? session) {
        ProblemScan = session;
        var path = Path.Combine(_folder, "problem_scan.json");
        if (session is null || !session.Active) {
            if (File.Exists(path))
                File.Delete(path);
            return;
        }
        Save("problem_scan.json", session, AppJsonContext.Default.ProblemScanSession);
    }

    public string SnapshotDirectory => Settings.SnapshotDirectory ?? Path.Combine(_folder, "snapshots");

    private void Save<T>(string name, T value, JsonTypeInfo<T> typeInfo) {
        Files.AtomicWrite(Path.Combine(_folder, name), path => {
            using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, value, typeInfo);
        }, overwrite: true);
    }
}