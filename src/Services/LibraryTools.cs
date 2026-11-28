using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace LytVpk.Avalonia.Services;

internal sealed record ModConflictEntry(string ResourcePath, IReadOnlyList<ModItem> Mods);
internal sealed record ModConflictReport(int CheckedCount, IReadOnlyList<ModConflictEntry> Conflicts);

internal static partial class LibraryTools {
    public static ModConflictReport FindConflicts(IReadOnlyList<ModItem> mods, CancellationToken token) {
        var entries = new Dictionary<string, List<ModItem>>(StringComparer.OrdinalIgnoreCase);
        var enabled = mods.Where(item => item.Location != ModLocation.Disabled && !item.Hidden && item.Warning is null).ToArray();
        foreach (var mod in enabled) {
            token.ThrowIfCancellationRequested();
            var paths = VpkArchive.Open(mod.Path).Entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths) {
                if (path.Equals("addoninfo.txt", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("addonimage.jpg", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!entries.TryGetValue(path, out var sources))
                    entries[path] = sources = [];
                sources.Add(mod);
            }
        }
        var conflicts = entries
            .Where(item => item.Value.Count > 1)
            .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(item => new ModConflictEntry(item.Key, item.Value))
            .ToArray();
        return new ModConflictReport(enabled.Length, conflicts);
    }

    public static string Conflicts(IReadOnlyList<ModItem> mods, CancellationToken token) {
        var report = FindConflicts(mods, token);
        if (report.Conflicts.Count == 0)
            return $"已检查 {report.CheckedCount} 个启用的 Mod，未发现同路径资源。";

        var details = new StringBuilder($"已检查 {report.CheckedCount} 个 Mod，发现 {report.Conflicts.Count} 处同路径资源。\n");
        foreach (var conflict in report.Conflicts.Take(1000))
            details.AppendLine().AppendLine(conflict.ResourcePath)
                .AppendLine($"  {string.Join(" · ", conflict.Mods.Select(mod => mod.Name))}");
        if (report.Conflicts.Count > 1000)
            details.AppendLine("以上显示前 1000 个结果。");
        return details.ToString();
    }

    public static string CheckMods(string root, IReadOnlyList<ModItem> mods, CancellationToken token) {
        var report = new StringBuilder();
        var checkedCount = 0;
        foreach (var mod in mods) {
            token.ThrowIfCancellationRequested();
            checkedCount++;
            try {
                var archive = VpkArchive.Open(mod.Path);
                foreach (var entry in archive.Entries)
                    archive.CopyTo(entry, Stream.Null, token);
            } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException) {
                report.AppendLine($"{Path.GetRelativePath(root, mod.Path)}\n  {exception.Message}\n");
            }
        }
        return report.Length == 0
            ? $"已校验 {checkedCount} 个 Mod 的文件结构与 CRC，未发现损坏。"
            : $"已校验 {checkedCount} 个 Mod。\n\n{report}";
    }

    public static string Snapshot(string root, string folder, CancellationToken token) {
        Files.CheckDirectory(root);
        if (IsWithin(root, folder))
            throw new IOException("快照目录必须位于 addons 目录之外。");
        var output = Path.Combine(folder, $"LytVPK-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..34] + ".zip");
        Files.AtomicWrite(output, temporary => {
            using var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var source in Directory.EnumerateFiles(root, "*", Files.Recursive)) {
                token.ThrowIfCancellationRequested();
                var path = Path.GetRelativePath(root, source).Replace('\\', '/');
                if (path.StartsWith(".lytvpk-", StringComparison.Ordinal))
                    continue;
                AddFile(zip, source, $"addons/{path}", token);
            }
            zip.CreateEntry("addons/");
            var order = Path.Combine(Path.GetDirectoryName(root)!, "addonlist.txt");
            if (File.Exists(order))
                AddFile(zip, order, "addonlist.txt", token);
        });
        return output;
    }

    public static string RestoreSnapshot(string snapshot, string parent, CancellationToken token) {
        using var zip = ZipFile.OpenRead(snapshot);
        if (zip.GetEntry("addons/") is null)
            throw new InvalidDataException("此 ZIP 缺少 LytVPK 快照的 addons 目录。");
        return ExtractNew(parent, Path.GetFileNameWithoutExtension(snapshot), staging => {
            Directory.CreateDirectory(Path.Combine(staging, "addons"));
            foreach (var entry in zip.Entries) {
                token.ThrowIfCancellationRequested();
                var name = entry.FullName;
                if (name.EndsWith('/'))
                    continue;
                if (name != "addonlist.txt" && !name.StartsWith("addons/", StringComparison.Ordinal))
                    throw new InvalidDataException($"快照中存在不支持的条目：{name}");
                var output = OutputPath(staging, name);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                using var target = File.Open(output, FileMode.CreateNew, FileAccess.Write);
                using var source = entry.Open();
                ModLibrary.Copy(source, target, token);
            }
        });
    }

    public static string GetOrder(string root) {
        var path = AddonOrderPath(root);
        if (!File.Exists(path))
            return "";
        var bytes = File.ReadAllBytes(path);
        return string.Join('\n', OrderEntry().Matches(ModLibrary.Decode(bytes)).Select(match => match.Groups[1].Value));
    }

    public static void SaveOrder(string root, string text) {
        Files.CheckDirectory(root);
        var names = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names.Length == 0 || names.Any(name => !name.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase) ||
            name.IndexOfAny(['"', '/', '\\', ':', '\0']) >= 0))
            throw new InvalidDataException("请按每行一个 VPK 文件名输入加载顺序。");

        var path = AddonOrderPath(root);
        var existing = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var oldText = existing is null ? "" : ModLibrary.Decode(existing);
        var entries = OrderEntry().Matches(oldText).Cast<Match>()
            .GroupBy(match => match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        var output = new StringBuilder("\"AddonList\"\n{\n");
        foreach (var name in names.Concat(entries.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
            output.AppendLine($"\t\"{name}\"\t\t\"{entries.GetValueOrDefault(name, "1")}\"");
        output.AppendLine("}");

        var encoding = ChooseOrderEncoding(existing);
        Files.AtomicWrite(path, temporary => {
            File.WriteAllText(temporary, output.ToString(), encoding);
            if (File.Exists(path) && (existing is null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(existing)))
                throw new IOException("addonlist.txt 已被其他程序修改，请重新读取后保存。");
            if (!File.Exists(path) && existing is not null)
                throw new IOException("addonlist.txt 已被其他程序删除，请重新读取后保存。");
        }, overwrite: existing is not null);
    }

    private static string AddonOrderPath(string root) => Path.Combine(
        Path.GetDirectoryName(root) ?? throw new IOException("请先选择 addons 文件夹。"), "addonlist.txt");

    private static Encoding ChooseOrderEncoding(byte[]? data) {
        var encoding = new UTF8Encoding(false, true);
        if (data is not null) {
            if (data.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
                return new UTF8Encoding(true, true);
            try {
                encoding.GetCharCount(data);
                return encoding;
            } catch (DecoderFallbackException) { }
        }
        if (data is null && !OperatingSystem.IsWindows())
            return encoding;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var codePage = data is null ? System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage : 936;
        return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static void AddFile(ZipArchive zip, string source, string name, CancellationToken token) {
        using var input = File.OpenRead(source);
        using var output = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        ModLibrary.Copy(input, output, token);
    }

    private static string ExtractNew(string parent, string name, Action<string> write) {
        Files.CheckDirectory(parent);
        var target = OutputPath(parent, name);
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException($"目标已存在：{target}");
        var staging = Path.Combine(parent, $".lytvpk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try {
            write(staging);
            Directory.Move(staging, target);
            return target;
        } finally {
            if (Directory.Exists(staging))
                Directory.Delete(staging, recursive: true);
        }
    }

    private static string OutputPath(string root, string relative) {
        var segments = relative.Replace('\\', '/').Split('/');
        foreach (var part in segments) {
            if (part.Length == 0 || part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':') ||
                OperatingSystem.IsWindows() && ReservedName().IsMatch(part))
                throw new InvalidDataException($"文件路径无效：{relative}");
        }
        return Path.Combine([root, .. segments]);
    }

    private static bool IsWithin(string root, string possibleChild) {
        var relative = Path.GetRelativePath(root, possibleChild);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    [GeneratedRegex("""(?m)^[ \t]*"([^"\r\n]+)"[ \t]+"([01])" """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex OrderEntry();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();
}