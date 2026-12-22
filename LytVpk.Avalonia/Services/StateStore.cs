using System.Text.Json;
using System.Text.Json.Serialization;

namespace LytVpk.Avalonia.Services;

internal sealed record SystemTheme;
internal sealed record LightTheme;
internal sealed record DarkTheme;

[JsonConverter(typeof(AppThemeJsonConverter))]
internal union AppTheme(SystemTheme, LightTheme, DarkTheme);

internal sealed class AppThemeJsonConverter : JsonConverter<AppTheme> {
    public override AppTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.String) {
            return reader.GetString()?.Trim().ToLowerInvariant() switch {
                "light" => new LightTheme(),
                "dark" => new DarkTheme(),
                _ => new SystemTheme()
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
                "light" => new LightTheme(),
                "dark" => new DarkTheme(),
                _ => new SystemTheme()
            };
        }

        reader.Skip();
        return new SystemTheme();
    }

    public override void Write(Utf8JsonWriter writer, AppTheme value, JsonSerializerOptions options) {
        var text = value switch {
            LightTheme => "light",
            DarkTheme => "dark",
            SystemTheme => "system"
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
    public AppTheme Theme { get; init; } = new SystemTheme();
    public bool? UseSystemAccentColor { get; init; }
    public string ApiLine { get; init; } = "primary";
    public string? CustomApiUrl { get; init; }
    public string ProxyMode { get; init; } = "system";
    public string? ProxyUrl { get; init; }
    public bool? IpOptimizeEnabled { get; init; }
    public string? SnapshotDirectory { get; init; }
    public bool? WorkshopMetaEnabled { get; init; }
    public bool? PreferPermanentDelete { get; init; }
}

internal sealed class StateStore {
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _folder;
    internal string? ReadWarning { get; private set; }
    internal AppSettings Settings { get; private set; }
    internal ServerStorage ServerData { get; private set; }
    internal IReadOnlyList<WorkshopItem> WatchLater { get; private set; }
    internal IReadOnlyList<DownloadRecord> DownloadHistory { get; private set; }

    public StateStore(string? baseDirectory = null) {
        var roaming = baseDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _folder = Path.Combine(roaming, "LytVPK.Avalonia");
        var legacy = Path.Combine(roaming, "LytVPK");

        Settings = Load<AppSettings>("config.json", legacy) ?? new();
        ServerData = Load<ServerStorage>("servers.json", legacy) ?? new([], []);
        WatchLater = Load<WatchStorage>("workshop_watch_later.json", legacy)?.Items ?? [];
        DownloadHistory = Load<List<DownloadRecord>>("downloads.json") ?? [];
    }

    private T? Load<T>(string name, string? legacy = null) {
        var path = Path.Combine(_folder, name);
        try {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json);
            if (legacy is not null && File.Exists(Path.Combine(legacy, name)))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(legacy, name)), Json);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
            ReadWarning = $"无法读取 {name}。{exception.Message}";
        }

        return default;
    }

    public void SaveSettings(AppSettings settings) {
        Save("config.json", settings);
        Settings = settings;
    }

    public void SaveServers(ServerStorage servers) {
        Save("servers.json", servers);
        ServerData = servers;
    }

    public void SaveWatchLater(List<WorkshopItem> items) {
        Save("workshop_watch_later.json", new WatchStorage(items));
        WatchLater = items;
    }

    public void AddDownload(DownloadRecord item) {
        var items = DownloadHistory.Prepend(item).Take(200).ToList();
        DownloadHistory = items;
        Save("downloads.json", items);
    }

    public void ClearDownloadHistory() {
        DownloadHistory = [];
        Save("downloads.json", Array.Empty<DownloadRecord>());
    }

    public string SnapshotDirectory => Settings.SnapshotDirectory ?? Path.Combine(_folder, "snapshots");

    private void Save<T>(string name, T value) {
        Files.AtomicWrite(Path.Combine(_folder, name), path => {
            using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, value, Json);
        }, overwrite: true);
    }
}