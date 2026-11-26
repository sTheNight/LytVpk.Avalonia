using System.Buffers.Binary;
using System.Text;

namespace LytVpk.Avalonia.Services;

internal static class ModelGeometry
{
    private sealed record ModelStat(string Mod, string Path, int? Vertices, long? Triangles, bool Estimated, string Issues);
    private const int MaxModelData = 64 * 1024 * 1024;

    public static string Report(IReadOnlyList<ModItem> mods, CancellationToken token)
    {
        var reports = new List<ModelStat>();
        var failures = new List<string>();
        foreach (var mod in mods.Where(item => item.Location != ModLocation.Disabled && !item.Hidden))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var archive = VpkArchive.Open(mod.Path);
                var files = archive.Entries.GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
                foreach (var path in files.Keys.Where(path => path.StartsWith("models/", StringComparison.OrdinalIgnoreCase) &&
                                                             path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)))
                {
                    token.ThrowIfCancellationRequested();
                    var stem = path[..^4];
                    var issues = new List<string>();
                    var vertices = TryRead(stem + ".vvd", ReadVertices);
                    var counts = TryRead(stem + ".dx90.vtx", data => CountTriangles(data, token));
                    reports.Add(new(mod.Title, path, vertices, counts?.Triangles, counts?.Estimated ?? false,
                        string.Join(" · ", issues)));

                    T? TryRead<T>(string name, Func<byte[], T> read) where T : struct
                    {
                        if (!files.TryGetValue(name, out var entry))
                        {
                            issues.Add($"缺少 {Path.GetFileName(name)}");
                            return null;
                        }
                        try { return read(archive.ReadSmall(entry, MaxModelData)); }
                        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                        {
                            issues.Add($"{Path.GetFileName(name)}：{exception.Message}");
                            return null;
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                failures.Add($"{mod.Name} · {exception.Message}");
            }
        }

        var output = new StringBuilder($"找到 {reports.Count} 个模型，按 LOD0 三角形数降序显示。\n");
        foreach (var model in reports.OrderByDescending(model => model.Triangles).ThenByDescending(model => model.Vertices).Take(1000))
        {
            output.AppendLine().AppendLine($"{model.Mod} · {model.Path}");
            var triangles = model.Triangles is { } count ? $"{(model.Estimated ? "约 " : "")}{count:N0}" : "未知";
            output.AppendLine($"  顶点 {model.Vertices?.ToString("N0") ?? "未知"} · 三角形 {triangles}");
            if (model.Issues.Length > 0)
                output.AppendLine($"  {model.Issues}");
        }
        if (reports.Count > 1000)
            output.AppendLine("以上显示前 1000 个模型。");
        if (failures.Count > 0)
            output.AppendLine().AppendLine("无法读取的 VPK").AppendJoin('\n', failures);

        return output.ToString();
    }

    private static int ReadVertices(byte[] data)
    {
        if (data.Length < 64 || !data.AsSpan(0, 4).SequenceEqual("IDSV"u8) ||
            Field(data, 4) != 4 || Field(data, 12) is < 1 or > 8)
            throw new InvalidDataException("无效的 VVD v4 文件头。");
        var count = Field(data, 16);
        return count >= 0 ? count : throw new InvalidDataException("LOD0 顶点数无效。");
    }

    private static (long Triangles, bool Estimated) CountTriangles(byte[] data, CancellationToken token)
    {
        if (data.Length < 36 || Field(data, 0) != 7)
            throw new InvalidDataException("无效的 VTX v7 文件头。");

        var bodies = Field(data, 28);
        if (bodies is < 0 or > 4096)
            bodies = data[28] > 0 ? data[28] : throw new InvalidDataException("VTX 部件数无效。");
        long triangles = 0;
        var estimated = false;
        var remaining = 4_000_000;
        foreach (var body in Table(data, 0, 32, bodies, 8))
        {
            token.ThrowIfCancellationRequested();
            foreach (var model in Table(data, body, 4, Field(data, body), 8))
            {
                if (Field(data, model) <= 0)
                    continue;
                var lod = Table(data, model, 4, 1, 12).First();
                foreach (var mesh in Table(data, lod, 4, Field(data, lod), 9))
                foreach (var group in Table(data, mesh, 4, Field(data, mesh), 25))
                {
                    if (--remaining == 0)
                        throw new InvalidDataException("VTX 数据层级过大。");
                    var indices = Field(data, group + 8);
                    if (indices < 0)
                        throw new InvalidDataException("VTX 索引数无效。");
                    var strips = Field(data, group + 16);
                    if (strips == 0)
                    {
                        triangles += indices / 3;
                        continue;
                    }
                    foreach (var strip in Table(data, group, 20, strips, 27))
                    {
                        if (--remaining == 0)
                            throw new InvalidDataException("VTX 数据层级过大。");
                        var stripIndices = Field(data, strip);
                        if (stripIndices < 0 || stripIndices > indices)
                            throw new InvalidDataException("VTX 三角形带索引数无效。");
                        var isStrip = (data[strip + 18] & 2) != 0;
                        estimated |= isStrip;
                        triangles += isStrip ? Math.Max(0, stripIndices - 2) : stripIndices / 3;
                    }
                }
            }
        }
        return (triangles, estimated);
    }

    private static IEnumerable<int> Table(byte[] data, int parent, int relativeField, int count, int stride)
    {
        if (count == 0)
            yield break;
        var start = (long)parent + Field(data, parent + relativeField);
        if (count is < 0 or > 65536 || start < 0 || start + (long)count * stride > data.Length)
            throw new InvalidDataException("VTX 数据表超出文件范围。");
        for (var i = 0; i < count; i++)
            yield return (int)start + i * stride;
    }

    private static int Field(byte[] data, int offset)
    {
        if (offset < 0 || offset > data.Length - 4)
            throw new InvalidDataException("模型字段超出文件范围。");
        return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
    }
}
