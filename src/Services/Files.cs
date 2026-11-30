using System.Globalization;
using System.Text;

namespace LytVpk.Avalonia.Services;

internal static class Files {
    internal static StringComparer PathComparer { get; } =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static EnumerationOptions TopLevel { get; } = new() {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    internal static EnumerationOptions Recursive { get; } = new() {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        RecurseSubdirectories = true
    };

    internal static void CheckDirectory(string path) {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"不支持链接目录：{path}");
    }

    internal static void AtomicWrite(string destination, Action<string> write, bool overwrite = false) {
        var folder = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(folder);
        CheckDirectory(folder);
        var temporary = Path.Combine(folder, $".lytvpk-{Guid.NewGuid():N}.tmp");
        try {
            write(temporary);
            File.Move(temporary, destination, overwrite);
        } finally {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    internal static string FormatSize(long bytes) => bytes switch {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{bytes / 1024d:0.##} KB",
        _ => $"{bytes} B"
    };

    internal static bool CanMoveToTrash =>
        OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    internal static void MoveToTrash(string path) {
        if (OperatingSystem.IsWindows()) {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
                Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
            return;
        }

        if (OperatingSystem.IsLinux()) {
            MoveToLinuxTrash(path);
            return;
        }

        if (OperatingSystem.IsMacOS()) {
            var trash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
            Directory.CreateDirectory(trash);
            var destination = UniquePath(trash, Path.GetFileName(path));
            File.Move(path, destination);
            return;
        }

        throw new PlatformNotSupportedException("当前系统不支持移到回收站。");
    }

    private static void MoveToLinuxTrash(string path) {
        var fullPath = Path.GetFullPath(path);
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataHome))
            dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

        var trashRoot = Path.Combine(dataHome, "Trash");
        var filesDir = Path.Combine(trashRoot, "files");
        var infoDir = Path.Combine(trashRoot, "info");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(infoDir);

        var fileName = Path.GetFileName(fullPath);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var encodedPath = string.Join('/', fullPath.Split('/').Select(Uri.EscapeDataString));
        var deletedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var metadata = $"[Trash Info]\nPath={encodedPath}\nDeletionDate={deletedAt}\n";

        for (var index = 0; ; index++) {
            var candidate = index switch {
                0 => fileName,
                <= 1000 => $"{stem}.{index}{extension}",
                _ => $"{stem}.{Guid.NewGuid():N}{extension}"
            };
            var fileTarget = Path.Combine(filesDir, candidate);
            var infoTarget = Path.Combine(infoDir, $"{candidate}.trashinfo");
            if (File.Exists(fileTarget) || Directory.Exists(fileTarget) || File.Exists(infoTarget))
                continue;

            try {
                using var stream = new FileStream(infoTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(new UTF8Encoding(false).GetBytes(metadata));
            } catch (IOException) when (index < 1000) {
                continue;
            }

            try {
                File.Move(fullPath, fileTarget);
                return;
            } catch {
                if (File.Exists(infoTarget))
                    File.Delete(infoTarget);
                throw;
            }
        }
    }

    private static string UniquePath(string folder, string fileName) {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 0; ; index++) {
            var candidate = index switch {
                0 => fileName,
                <= 1000 => $"{stem}.{index}{extension}",
                _ => $"{stem}.{Guid.NewGuid():N}{extension}"
            };
            var path = Path.Combine(folder, candidate);
            if (!File.Exists(path) && !Directory.Exists(path))
                return path;
        }
    }
}