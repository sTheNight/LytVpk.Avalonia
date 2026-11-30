using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Diagnostics;

namespace LytVpk.Avalonia.Services;

internal static class ExternalLauncher {
    internal static async Task OpenAsync(TopLevel? topLevel, string target) {
        if (topLevel?.Launcher is { } launcher) {
            if (Directory.Exists(target) && await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(target)))
                return;
            if (File.Exists(target) && await launcher.LaunchFileInfoAsync(new FileInfo(target)))
                return;
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && await launcher.LaunchUriAsync(uri))
                return;
        }

        Process.Start(CreateFallbackStartInfo(target));
    }

    internal static async Task TryOpenAsync(Visual? visual, Uri uri) {
        try {
            await OpenAsync(TopLevel.GetTopLevel(visual), uri.AbsoluteUri);
        } catch (Exception) { }
    }

    private static ProcessStartInfo CreateFallbackStartInfo(string target) {
        if (OperatingSystem.IsLinux()) {
            var info = new ProcessStartInfo { FileName = "xdg-open", UseShellExecute = false };
            info.ArgumentList.Add(target);
            return info;
        }

        if (OperatingSystem.IsMacOS()) {
            var info = new ProcessStartInfo { FileName = "open", UseShellExecute = false };
            info.ArgumentList.Add(target);
            return info;
        }

        return new ProcessStartInfo { FileName = target, UseShellExecute = true };
    }
}
