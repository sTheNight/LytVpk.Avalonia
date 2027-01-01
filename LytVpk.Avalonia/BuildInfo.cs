using System.Reflection;

namespace LytVpk.Avalonia;

internal static class BuildInfo {
    private static readonly AssemblyMetadataAttribute[] Metadata =
        typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray();

    public static string AppVersion { get; } = Get("AppVersion") ?? "1.0.0";
    public static string GitCommit { get; } = Get("GitCommit") ?? "";
    public static string DisplayVersion { get; } = string.IsNullOrEmpty(GitCommit)
        ? AppVersion
        : $"{AppVersion} ({GitCommit})";

    private static string? Get(string key) =>
        Metadata.FirstOrDefault(attr => string.Equals(attr.Key, key, StringComparison.Ordinal))?.Value;
}
