using Lucide.Avalonia;
using Microsoft.Win32;
using SharpCompress.Archives;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Services;

internal enum ModLocation { Addons, Workshop, Disabled }

internal sealed record ModItem(
    string Path, ModLocation Location, string Title, string Category, string[] Tags,
    long Size, DateTime Modified, string? Author, string? Description, string? WorkshopId,
    string? Warning, int FileCount, DateTimeOffset? InstalledUpdatedAt = null) {
    public string Name => System.IO.Path.GetFileName(Path);
    public string SizeText => Files.FormatSize(Size);
    public string ModifiedText => Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public bool IsDisabled => Location == ModLocation.Disabled;
    public bool IsEnabled => !IsDisabled;
    public bool HasWarning => Warning is not null;
    public string StatusLabel => IsDisabled ? "已禁用" : "已启用";
    public string Source => Location switch {
        ModLocation.Workshop => "创意工坊",
        ModLocation.Disabled => "禁用目录",
        _ => "本地"
    };
    public string TagsText => string.Join(" · ", Tags);
    public string FileCountText => $"{FileCount} 个资源";
    public LucideIconKind CategoryIcon => Category switch {
        "地图" => LucideIconKind.Map,
        "人物" => LucideIconKind.User,
        "武器" => LucideIconKind.Crosshair,
        "音频" => LucideIconKind.Volume2,
        "脚本" => LucideIconKind.FileCode,
        "界面" => LucideIconKind.LayoutTemplate,
        _ => LucideIconKind.Package
    };
}

internal sealed record BatchResult(int Count, IReadOnlyList<string> Errors) {
    public string Summary(string action) => Errors.Count == 0
        ? $"{action} {Count} 个 Mod。"
        : $"{action} {Count} 个 Mod，{Errors.Count} 项失败。\n{string.Join('\n', Errors)}";
}

internal sealed record ModMetadataEdit(
    string? Title,
    string? Author,
    string? Description,
    string? WorkshopId,
    DateTimeOffset? TimeUpdated = null,
    string? PreviewUrl = null,
    string? CoverUrl = null);

internal static partial class ModLibrary {
    private static readonly string[] ImageSidecarExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp"];
    private static readonly string[] SidecarExtensions = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".meta"];
    private static readonly string[] ImportExtensions = [".vpk", ".zip", ".rar", ".7z"];
    private const int MaxThumbnailSize = 8 * 1024 * 1024;
    private static readonly Lock MetadataLock = new();
    public static bool CanImport(string path) => ImportExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static bool CanImportDrop(string path) => CanImport(path) || Directory.Exists(path);

    public static (string[] Files, List<string> Errors) ExpandImportPaths(string root, IReadOnlyList<string> paths, CancellationToken token) {
        var collected = new List<string>();
        var errors = new List<string>();
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

        foreach (var raw in paths) {
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(raw)) {
                var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
                if (Files.PathComparer.Equals(fullDir, normalizedRoot)) {
                    errors.Add($"{Path.GetFileName(fullDir)} · 不能将当前 addons 目录本身拖入导入。");
                    continue;
                }

                var found = 0;
                try {
                    foreach (var file in Directory.EnumerateFiles(fullDir, "*", Files.Recursive)) {
                        token.ThrowIfCancellationRequested();
                        if (!CanImport(file))
                            continue;
                        collected.Add(file);
                        found++;
                    }
                } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                    errors.Add($"{Path.GetFileName(fullDir)} · {exception.Message}");
                    continue;
                }

                if (found == 0)
                    errors.Add($"{Path.GetFileName(fullDir)} · 文件夹中没有可导入的 VPK 或压缩包。");
            } else if (File.Exists(raw) && CanImport(raw)) {
                collected.Add(raw);
            }
        }

        return (collected.Distinct(Files.PathComparer).ToArray(), errors);
    }

    public static string? NormalizeFolder(string? candidate) {
        if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate))
            return null;
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        var gameAddons = Path.Combine(fullPath, "left4dead2", "addons");
        if (Directory.Exists(gameAddons))
            return gameAddons;
        var addons = Path.Combine(fullPath, "addons");
        return Directory.Exists(addons) ? addons : fullPath;
    }

    public static string? DetectSteamFolder() {
        var roots = new List<string>();
        if (OperatingSystem.IsWindows() &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string steam)
            roots.Add(steam);
        if (OperatingSystem.IsWindows())
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        else if (OperatingSystem.IsMacOS())
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Steam"));
        else {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(Path.Combine(home, ".local", "share", "Steam"));
            roots.Add(Path.Combine(home, ".steam", "steam"));
            roots.Add(Path.Combine(home, ".steam", "debian-installation"));
            roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
            roots.Add(Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"));
        }

        foreach (var root in roots.Distinct(Files.PathComparer).ToArray()) {
            var libraries = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(libraries))
                roots.AddRange(ValvePair().Matches(File.ReadAllText(libraries)).Cast<Match>()
                    .Where(match => match.Groups[1].Value == "path")
                    .Select(match => match.Groups[2].Value.Replace(@"\\", @"\")));
        }

        return roots.Distinct(Files.PathComparer)
            .Select(root => Path.Combine(root, "steamapps", "common", "Left 4 Dead 2", "left4dead2", "addons"))
            .FirstOrDefault(Directory.Exists);
    }

    public static ModItem[] Scan(string root, bool useWorkshopMetadata, CancellationToken token) {
        Files.CheckDirectory(root);
        var locations = new[]
        {
            (ModLocation.Addons, root, Files.TopLevel),
            (ModLocation.Workshop, Path.Combine(root, "workshop"), Files.Recursive),
            (ModLocation.Disabled, Path.Combine(root, "disabled"), Files.Recursive)
        };

        var candidates = locations.Where(location => Directory.Exists(location.Item2)).SelectMany(location => {
            Files.CheckDirectory(location.Item2);
            return Directory.EnumerateFiles(location.Item2, "*", location.Item3)
                .Where(path => Path.GetExtension(path).Equals(".vpk", StringComparison.OrdinalIgnoreCase))
                .Select(path => (Path: path, Location: location.Item1));
        }).ToArray();

        var indexes = candidates.Select(candidate => candidate.Path).ToHashSet(Files.PathComparer);
        candidates = candidates.Where(candidate => !IsSplitSegment(candidate.Path, indexes)).ToArray();
        var result = new ModItem[candidates.Length];
        Parallel.For(0, candidates.Length, new ParallelOptions {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8)
        }, index => {
            var candidate = candidates[index];
            result[index] = Inspect(candidate.Path, candidate.Location, useWorkshopMetadata);
        });
        return result;
    }

    public static ModItem Inspect(string path, ModLocation location, bool useWorkshopMetadata) {
        var info = new FileInfo(path);
        var tag = FilenameTag().Match(info.Name);
        var explicitTags = tag.Success
            ? tag.Groups[1].Value.Split(['+', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [];
        var category = "其他";
        string? title = null;
        string? author = null;
        string? description = null;
        string? workshopId = null;
        string? warning = null;
        DateTimeOffset? installedUpdatedAt = null;
        var count = 0;
        long size = 0;
        var modified = DateTime.MinValue;

        try {
            size = info.Length;
            modified = info.LastWriteTime;
            var archive = VpkArchive.Open(path);
            count = archive.Entries.Count;
            category = GetCategory(archive.Entries);
            var addonInfo = archive.Entries.FirstOrDefault(entry => entry.Name.Equals("addoninfo.txt", StringComparison.OrdinalIgnoreCase));
            if (addonInfo is not null) {
                var text = Decode(archive.ReadSmall(addonInfo, 1024 * 1024));
                foreach (Match pair in ValvePair().Matches(text)) {
                    var value = pair.Groups[2].Value.Replace("\\\"", "\"").Trim();
                    switch (pair.Groups[1].Value.Trim('"').ToLowerInvariant()) {
                        case "addontitle": title = value; break;
                        case "addonauthor": author = value; break;
                        case "addondescription": description = value; break;
                        case "addonurl":
                        case "addonurl0":
                            workshopId ??= WorkshopService.TryParseId(value);
                            break;
                    }
                }
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) {
            warning = exception.Message;
        }

        var metadataPath = Path.ChangeExtension(path, ".meta");
        if (File.Exists(metadataPath)) {
            try {
                using var metadata = JsonDocument.Parse(File.ReadAllBytes(metadataPath));
                var root = metadata.RootElement;
                JsonElement manualElement = default;
                var hasManual = root.ValueKind == JsonValueKind.Object &&
                                root.TryGetProperty("lytvpk_manual", out manualElement) &&
                                manualElement.ValueKind == JsonValueKind.Object;
                bool IsManual(string key) =>
                    hasManual && manualElement.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.True;

                if (useWorkshopMetadata || IsManual("title"))
                    title = ReadProperty(root, "title") ?? title;
                if (useWorkshopMetadata || IsManual("author"))
                    author = ReadProperty(root, "author") ?? author;
                if (useWorkshopMetadata || IsManual("description"))
                    description = ReadProperty(root, "description") ?? description;

                if (hasManual && manualElement.TryGetProperty("unbound", out var unboundFlag) &&
                    unboundFlag.ValueKind == JsonValueKind.True) {
                    workshopId = null;
                } else if (useWorkshopMetadata || hasManual) {
                    workshopId = ReadProperty(root, "workshop_id") ?? workshopId;
                }

                installedUpdatedAt = ReadTimestamp(root, "installed_time_updated")
                    ?? ReadTimestamp(root, "time_updated")
                    ?? ReadTimestamp(root, "downloaded_at");
            } catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) { }
        }

        var cleanName = tag.Success ? tag.Groups[2].Value : info.Name;
        var stem = Path.GetFileNameWithoutExtension(cleanName);
        if (!IsUnbound(metadataPath))
            workshopId ??= WorkshopService.TryParseId(stem);
        return new(path, location, string.IsNullOrWhiteSpace(title) ? stem : title,
            explicitTags.FirstOrDefault() ?? category, explicitTags.Skip(1).ToArray(),
            size, modified, author, description, workshopId, warning, count, installedUpdatedAt);
    }

    private static bool IsUnbound(string metadataPath) {
        if (!File.Exists(metadataPath))
            return false;
        try {
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(metadataPath));
            return metadata.RootElement.ValueKind == JsonValueKind.Object &&
                   metadata.RootElement.TryGetProperty("lytvpk_manual", out var manual) &&
                   manual.ValueKind == JsonValueKind.Object &&
                   manual.TryGetProperty("unbound", out var flag) &&
                   flag.ValueKind == JsonValueKind.True;
        } catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
            return false;
        }
    }

    public static string? FindSidecarThumbnail(string vpkPath) {
        foreach (var extension in ImageSidecarExtensions) {
            var candidate = Path.ChangeExtension(vpkPath, extension);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public static string SaveThumbnailFile(string vpkPath, string sourceImagePath) {
        var extension = Path.GetExtension(sourceImagePath).ToLowerInvariant();
        if (!ImageSidecarExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("仅支持 JPG、PNG、GIF 或 WebP 图片。");
        var info = new FileInfo(sourceImagePath);
        if (!info.Exists)
            throw new FileNotFoundException("找不到所选图片文件。", sourceImagePath);
        if (info.Length is 0 or > MaxThumbnailSize)
            throw new InvalidDataException("封面图片大小必须在 1 字节到 8 MB 之间。");
        return SaveThumbnailBytes(vpkPath, File.ReadAllBytes(sourceImagePath), extension);
    }

    public static string SaveThumbnailBytes(string vpkPath, byte[] bytes, string extension) {
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        if (ext == ".jpeg")
            ext = ".jpg";
        if (!ImageSidecarExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("仅支持 JPG、PNG、GIF 或 WebP 图片。");
        if (bytes.Length is 0 or > MaxThumbnailSize)
            throw new InvalidDataException("封面图片大小必须在 1 字节到 8 MB 之间。");

        var target = Path.ChangeExtension(vpkPath, ext);
        Files.AtomicWrite(target, temp => File.WriteAllBytes(temp, bytes), overwrite: true);
        foreach (var otherExt in ImageSidecarExtensions) {
            var other = Path.ChangeExtension(vpkPath, otherExt);
            if (!Files.PathComparer.Equals(other, target) && File.Exists(other))
                File.Delete(other);
        }
        return target;
    }

    public static void RemoveThumbnail(string vpkPath) {
        foreach (var ext in ImageSidecarExtensions) {
            var path = Path.ChangeExtension(vpkPath, ext);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    public static void SaveMetadata(ModItem item, ModMetadataEdit edit) {
        if (item.Location == ModLocation.Workshop)
            throw new InvalidOperationException("请先将工坊 Mod 转移到本地再编辑信息。");

        var rawId = edit.WorkshopId?.Trim();
        string? canonicalId = null;
        if (!string.IsNullOrEmpty(rawId)) {
            canonicalId = WorkshopService.TryParseId(rawId)
                ?? throw new InvalidDataException("工坊 ID 无效，请输入数字 ID 或 Steam 工坊链接。");
        }

        lock (MetadataLock) {
            var metaPath = Path.ChangeExtension(item.Path, ".meta");
            var obj = ReadMetaObject(metaPath);

            var title = edit.Title?.Trim();
            var author = edit.Author?.Trim();
            var description = edit.Description?.Trim();

            var manual = obj["lytvpk_manual"] as JsonObject ?? new JsonObject();
            SetOrRemove(obj, "title", title);
            SetOrRemove(obj, "author", author);
            SetOrRemove(obj, "description", description);
            manual["title"] = !string.IsNullOrEmpty(title);
            manual["author"] = !string.IsNullOrEmpty(author);
            manual["description"] = !string.IsNullOrEmpty(description);

            if (canonicalId is not null) {
                obj["workshop_id"] = canonicalId;
                manual["unbound"] = false;
            } else {
                obj.Remove("workshop_id");
                manual["unbound"] = true;
            }
            obj["lytvpk_manual"] = manual;

            if (edit.PreviewUrl is not null)
                obj["preview_url"] = edit.PreviewUrl;
            if (edit.CoverUrl is not null)
                obj["cover_url"] = edit.CoverUrl;
            if (edit.TimeUpdated is { } updated) {
                var stamp = updated.ToUniversalTime().ToString("O");
                obj["time_updated"] = stamp;
                obj["installed_time_updated"] = stamp;
            }

            WriteMetaObject(metaPath, obj);
        }
    }

    internal static void WriteWorkshopDownloadMeta(string vpkPath, WorkshopItem item, bool overwrite) {
        lock (MetadataLock) {
            var metaPath = Path.ChangeExtension(vpkPath, ".meta");
            var obj = overwrite && File.Exists(metaPath) ? ReadMetaObject(metaPath) : new JsonObject();
            var manual = obj["lytvpk_manual"] as JsonObject;
            bool IsManual(string key) => manual is not null && manual.TryGetPropertyValue(key, out var node) &&
                node is JsonValue val && val.TryGetValue<bool>(out var flag) && flag;

            obj["workshop_id"] = item.Id;
            if (!IsManual("title"))
                SetOrRemove(obj, "title", item.Title);
            if (!IsManual("author"))
                SetOrRemove(obj, "author", item.Author);
            if (!IsManual("description"))
                SetOrRemove(obj, "description", item.Description);

            SetOrRemove(obj, "preview_url", item.PreviewUrl);
            SetOrRemove(obj, "cover_url", item.CoverUrl);
            SetOrRemove(obj, "file_url", item.FileUrl);
            obj["downloaded_at"] = DateTimeOffset.UtcNow.ToString("O");
            if (item.UpdatedAt is { } updated) {
                var stamp = updated.ToUniversalTime().ToString("O");
                obj["time_updated"] = stamp;
                obj["installed_time_updated"] = stamp;
            }
            obj.Remove("unavailable");
            if (manual is not null) {
                manual["unbound"] = false;
                obj["lytvpk_manual"] = manual;
            }

            WriteMetaObject(metaPath, obj);
        }
    }

    private static JsonObject ReadMetaObject(string metaPath) {
        if (!File.Exists(metaPath))
            return new JsonObject();
        try {
            var parsed = JsonNode.Parse(File.ReadAllBytes(metaPath));
            return parsed as JsonObject ?? new JsonObject();
        } catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
            return new JsonObject();
        }
    }

    private static void WriteMetaObject(string metaPath, JsonObject obj) {
        Files.AtomicWrite(metaPath, temp => {
            var json = obj.ToJsonString(StateStore.Json);
            File.WriteAllText(temp, json, new UTF8Encoding(false));
        }, overwrite: true);
    }

    private static void SetOrRemove(JsonObject obj, string key, string? value) {
        if (string.IsNullOrWhiteSpace(value))
            obj.Remove(key);
        else
            obj[key] = value;
    }

    public static byte[]? ReadPreview(ModItem item) {
        foreach (var extension in ImageSidecarExtensions) {
            var image = new FileInfo(Path.ChangeExtension(item.Path, extension));
            if (image.Exists && image.Length <= MaxThumbnailSize)
                return File.ReadAllBytes(image.FullName);
        }

        if (item.Warning is not null)
            return null;
        var archive = VpkArchive.Open(item.Path);
        var entry = archive.Entries.FirstOrDefault(entry => entry.Name.Equals("addonimage.jpg", StringComparison.OrdinalIgnoreCase));
        return entry is not null && entry.Size <= 8 * 1024 * 1024 ? archive.ReadSmall(entry, 8 * 1024 * 1024) : null;
    }

    private static string GetCategory(IReadOnlyList<VpkEntry> entries) {
        bool Has(string prefix) => entries.Any(entry => entry.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (entries.Any(entry => entry.Name.StartsWith("maps/", StringComparison.OrdinalIgnoreCase) &&
                                entry.Name.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase)))
            return "地图";
        if (Has("models/survivors/") || Has("models/infected/") || Has("materials/models/survivors/") || Has("materials/models/infected/"))
            return "人物";
        if (Has("models/weapons/") || Has("models/v_models/") || Has("models/w_models/") ||
            Has("materials/models/weapons/") || Has("scripts/weapon_"))
            return "武器";
        if (Has("sound/"))
            return "音频";
        if (Has("scripts/"))
            return "脚本";
        if (Has("materials/vgui/") || Has("resource/"))
            return "界面";
        return "其他";
    }

    public static string ChangeState(string root, ModItem item, ModLocation destination) {
        Files.CheckDirectory(root);
        if (destination == ModLocation.Workshop)
            throw new InvalidOperationException("不能将 Mod 移入 Steam 工坊目录。");
        if (destination == ModLocation.Disabled && item.Location == ModLocation.Workshop)
            throw new InvalidOperationException("请先将工坊 Mod 转移到本地。");
        if (item.Location == destination)
            return item.Path;

        var targetFolder = destination == ModLocation.Disabled ? Path.Combine(root, "disabled") : root;
        Directory.CreateDirectory(targetFolder);
        Files.CheckDirectory(targetFolder);
        return MoveBundle(item.Path, Path.Combine(targetFolder, item.Name));
    }

    public static string Rename(ModItem item, string fileName) {
        if (item.Location == ModLocation.Workshop)
            throw new InvalidOperationException("请先将工坊 Mod 转移到本地。");

        fileName = fileName.Trim();
        if (fileName.Length == 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            fileName is "." or ".." || Path.GetFileName(fileName) != fileName)
            throw new InvalidDataException("请输入有效的文件名。");
        if (!fileName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
            fileName += ".vpk";
        if (Path.GetFileNameWithoutExtension(item.Name).EndsWith("_dir", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileNameWithoutExtension(fileName).EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("分卷目录文件必须保留 _dir.vpk 后缀。");
        return MoveBundle(item.Path, Path.Combine(Path.GetDirectoryName(item.Path)!, fileName));
    }

    public static string Tag(ModItem item, string tags) {
        var cleaned = tags.Split(['+', ',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(tag => InvalidTag().Replace(tag, "_")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var match = FilenameTag().Match(item.Name);
        var name = match.Success ? match.Groups[2].Value : item.Name;
        var prefix = cleaned.Length > 0 ? $"[{string.Join('+', cleaned)}]" : "";
        return Rename(item, prefix + name);
    }

    public static IReadOnlyList<string> Bundle(string path) {
        var folder = Path.GetDirectoryName(path)!;
        Files.CheckDirectory(folder);
        var files = new List<string> { path };
        files.AddRange(SidecarExtensions.Select(ext => Path.ChangeExtension(path, ext)).Where(File.Exists));
        var stem = Path.GetFileNameWithoutExtension(path);
        if (!stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            return files;
        var prefix = stem[..^3];
        files.AddRange(Directory.EnumerateFiles(folder, "*", Files.TopLevel).Where(file =>
            SplitSegment().Match(Path.GetFileName(file)) is { Success: true } match &&
            Files.PathComparer.Equals(match.Groups[1].Value + "_", prefix)));
        return files;
    }

    private static string MoveBundle(string source, string target) {
        if (string.Equals(source, target, StringComparison.Ordinal))
            return source;

        var simpleRename = Files.PathComparer.Equals(source, target);
        var targetFolder = Path.GetDirectoryName(target)!;
        var sourceStem = Path.GetFileNameWithoutExtension(source);
        var targetStem = Path.GetFileNameWithoutExtension(target);
        var operations = Bundle(source).Select(file => {
            var segment = SplitSegment().Match(Path.GetFileName(file));
            var name = file == source ? Path.GetFileName(target)
                : segment.Success && sourceStem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase)
                    ? $"{targetStem[..^3]}{segment.Groups[2].Value}.vpk"
                    : targetStem + Path.GetExtension(file);
            return (Source: file, Target: Path.Combine(targetFolder, name));
        }).ToArray();

        if (!simpleRename && operations.Any(item => File.Exists(item.Target) || Directory.Exists(item.Target)))
            throw new IOException($"目标位置已有同名文件：{Path.GetFileName(target)}");

        var moved = new List<(string Source, string Target)>();
        try {
            foreach (var operation in operations) {
                File.Move(operation.Source, operation.Target);
                moved.Add(operation);
            }
        } catch (Exception operationError) when (operationError is IOException or UnauthorizedAccessException) {
            foreach (var operation in moved.AsEnumerable().Reverse()) {
                try { File.Move(operation.Target, operation.Source); } catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException) {
                    throw new IOException($"移动失败且有文件无法还原：{operation.Target}", new AggregateException(operationError, rollbackError));
                }
            }
            throw;
        }

        return target;
    }

    public static BatchResult Import(string root, IReadOnlyList<string> paths, CancellationToken token) {
        Files.CheckDirectory(root);
        var (expanded, errors) = ExpandImportPaths(root, paths, token);
        var installed = 0;
        var vpks = expanded.Where(IsVpk).Distinct(Files.PathComparer).ToArray();
        installed += ImportFiles(vpks, root, errors, token);
        foreach (var source in expanded.Where(path => !IsVpk(path))) {
            token.ThrowIfCancellationRequested();
            var staging = Path.Combine(root, $".lytvpk-import-{Guid.NewGuid():N}");
            try {
                using var archive = ArchiveFactory.OpenArchive(source);
                var files = new List<string>();
                Directory.CreateDirectory(staging);
                void StageEntry(string? key, bool isDirectory, Func<Stream> open) {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(key?.Replace('\\', '/'));
                    if (isDirectory || !IsVpk(name))
                        return;
                    try {
                        ValidateName(name!);
                        var path = Path.Combine(staging, name!);
                        Files.AtomicWrite(path, temporary => {
                            using var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write);
                            using var input = open();
                            Copy(input, output, token);
                        });
                        files.Add(path);
                    } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) {
                        errors.Add($"{name} · {exception.Message}");
                    }
                }
                if (archive.IsSolid || archive.Type == SharpCompress.Common.ArchiveType.SevenZip) {
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                        StageEntry(reader.Entry.Key, reader.Entry.IsDirectory, reader.OpenEntryStream);
                } else {
                    foreach (var entry in archive.Entries)
                        StageEntry(entry.Key, entry.IsDirectory, entry.OpenEntryStream);
                }
                if (files.Count == 0)
                    errors.Add($"{Path.GetFileName(source)} · 压缩包中没有 VPK 文件。");
                else
                    installed += ImportFiles(files, root, errors, token);
            } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException
                                                 or SharpCompress.Common.SharpCompressException) {
                errors.Add($"{Path.GetFileName(source)} · {exception.Message}");
            } finally {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
        }
        return new(installed, errors);
    }

    private static int ImportFiles(IReadOnlyList<string> paths, string root, List<string> errors, CancellationToken token) {
        var candidates = paths.ToHashSet(Files.PathComparer);
        var installed = 0;
        foreach (var source in paths.Where(path => !IsSplitSegment(path, candidates))) {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(source);
            try {
                ValidateName(name);
                var archive = VpkArchive.Open(source);
                var segments = archive.Entries.Where(entry => entry.ArchiveIndex != 0x7fff && entry.Length > 0)
                    .Select(entry => entry.ArchiveIndex).Distinct()
                    .Select(index => archive.SegmentPath(index)).ToArray();
                if (segments.Any(segment => !candidates.Contains(segment)))
                    throw new InvalidDataException("请同时导入分卷 VPK 的全部数据文件。");
                var bundle = segments.Append(source).Select(path => (Source: path, Target: Path.Combine(root, Path.GetFileName(path)))).ToArray();
                if (bundle.Any(item => File.Exists(item.Target) || Directory.Exists(item.Target)))
                    throw new IOException($"目标位置已有同名文件：{name}");

                var sidecars = SidecarExtensions
                    .Select(ext => Path.ChangeExtension(source, ext))
                    .Where(File.Exists)
                    .Select(path => (Source: path, Target: Path.Combine(root, Path.GetFileName(path))))
                    .Where(item => !File.Exists(item.Target) && !Directory.Exists(item.Target))
                    .ToArray();

                var copied = new List<string>();
                try {
                    foreach (var item in bundle) {
                        token.ThrowIfCancellationRequested();
                        Install(root, Path.GetFileName(item.Target), output => {
                            using var input = File.OpenRead(item.Source);
                            Copy(input, output, token);
                        }, validateVpk: item.Source == source);
                        copied.Add(item.Target);
                    }
                    foreach (var sidecar in sidecars) {
                        token.ThrowIfCancellationRequested();
                        Files.AtomicWrite(sidecar.Target, temporary => {
                            using var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write);
                            using var input = File.OpenRead(sidecar.Source);
                            Copy(input, output, token);
                        });
                        copied.Add(sidecar.Target);
                    }
                } catch {
                    foreach (var path in copied)
                        File.Delete(path);
                    throw;
                }
                installed++;
            } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) {
                errors.Add($"{name} · {exception.Message}");
            }
        }
        return installed;
    }

    internal static void Install(string root, string name, Action<Stream> write, bool validateVpk = true) {
        ValidateName(name);
        var target = Path.Combine(root, name);
        if (File.Exists(target))
            throw new IOException($"已存在同名文件：{name}");
        Files.AtomicWrite(target, temporary => {
            using (var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
                write(output);
            if (validateVpk)
                VpkArchive.Open(temporary);
        });
    }

    private static bool IsVpk(string? path) => string.Equals(Path.GetExtension(path), ".vpk", StringComparison.OrdinalIgnoreCase);

    private static void ValidateName(string name) {
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !IsVpk(name))
            throw new InvalidDataException("VPK 文件名无效。");
    }

    public static void ExportZip(IReadOnlyList<ModItem> items, string target, CancellationToken token) {
        var unique = items.SelectMany(item => Bundle(item.Path)).Distinct(Files.PathComparer).ToArray();
        var repeated = unique.GroupBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (repeated is not null)
            throw new IOException($"请分别导出同名文件：{repeated.Key}");
        Files.AtomicWrite(target, temporary => {
            using var output = File.Open(temporary, FileMode.CreateNew, FileAccess.Write);
            using var zip = new ZipArchive(output, ZipArchiveMode.Create);
            foreach (var path in unique) {
                using var source = File.OpenRead(path);
                using var entry = zip.CreateEntry(Path.GetFileName(path), CompressionLevel.Fastest).Open();
                Copy(source, entry, token);
            }
        });
    }

    internal static void Copy(Stream input, Stream output, CancellationToken token) =>
        input.CopyToAsync(output, 81920, token).GetAwaiter().GetResult();

    internal static string Decode(byte[] bytes) {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); } catch (DecoderFallbackException) {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }

    private static bool IsSplitSegment(string file, HashSet<string> indexes) {
        var mapping = SplitSegment().Match(Path.GetFileName(file));
        return mapping.Success && indexes.Contains(Path.Combine(Path.GetDirectoryName(file)!, $"{mapping.Groups[1].Value}_dir.vpk"));
    }

    private static string? ReadProperty(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(item.GetString()) ? item.GetString() : null;

    private static DateTimeOffset? ReadTimestamp(JsonElement value, string key) {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var item))
            return null;
        if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var unix) && unix > 0)
            return DateTimeOffset.FromUnixTimeSeconds(unix);
        if (item.ValueKind == JsonValueKind.String) {
            var text = item.GetString()?.Trim();
            if (string.IsNullOrEmpty(text))
                return null;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedUnix) && parsedUnix > 0)
                return DateTimeOffset.FromUnixTimeSeconds(parsedUnix);
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
                return dto;
        }
        return null;
    }

    [GeneratedRegex("^\\[([^\\]]*)\\](.*)$")]
    private static partial Regex FilenameTag();

    [GeneratedRegex("""[<>:"/\\|?*\[\],+\x00-\x1F]""")]
    private static partial Regex InvalidTag();

    [GeneratedRegex(@"^(.+)_(\d{3,5})\.vpk$", RegexOptions.IgnoreCase)]
    private static partial Regex SplitSegment();

    [GeneratedRegex("""(?m)^[ \t]*("[^"\r\n]+"|[\w]+)[ \t]+\x22((?:\\.|[^"\r\n])*)\x22""")]
    private static partial Regex ValvePair();
}