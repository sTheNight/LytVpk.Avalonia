using System.Buffers;
using System.Text;

namespace LytVpk.Avalonia.Services;

internal sealed record VpkEntry(string Name, uint Checksum, ushort ArchiveIndex, uint Offset, uint Length, byte[] Preload)
{
    public long Size => (long)Length + Preload.Length;
}

internal sealed class VpkArchive
{
    private const uint Signature = 0x55AA1234;
    private const ushort EmbeddedIndex = 0x7FFF;
    private const int MaxTreeSize = 64 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string _path;
    private readonly long _dataStart;
    private readonly long _dataSize;

    private VpkArchive(string path, long dataStart, long dataSize, List<VpkEntry> entries)
    {
        _path = path;
        _dataStart = dataStart;
        _dataSize = dataSize;
        Entries = entries;
    }

    public IReadOnlyList<VpkEntry> Entries { get; }

    public static VpkArchive Open(string path)
    {
        using var stream = File.OpenRead(path);
        using var header = new BinaryReader(stream);
        if (header.ReadUInt32() != Signature)
            throw new InvalidDataException("VPK 文件签名无效。");
        var version = header.ReadUInt32();
        var treeSize = header.ReadUInt32();
        if (version is not (1 or 2))
            throw new InvalidDataException($"不支持 VPK 版本 {version}。");

        long? inlineSize = null;
        if (version == 2)
        {
            inlineSize = header.ReadUInt32();
            var trailingSize = (long)header.ReadUInt32() + header.ReadUInt32() + header.ReadUInt32();
            if (stream.Position + treeSize + inlineSize + trailingSize > stream.Length)
                throw new InvalidDataException("VPK 数据区不完整。");
        }

        var dataStart = stream.Position + treeSize;
        if (treeSize is 0 or > MaxTreeSize || dataStart > stream.Length)
            throw new InvalidDataException("VPK 目录树大小无效。");

        using var tree = new BinaryReader(new MemoryStream(header.ReadBytes((int)treeSize)));
        List<VpkEntry> entries = [];
        string extension;
        while ((extension = ReadName(tree)).Length > 0)
        {
            string folder;
            while ((folder = ReadName(tree)).Length > 0)
            {
                string name;
                while ((name = ReadName(tree)).Length > 0)
                {
                    var checksum = tree.ReadUInt32();
                    var preloadSize = tree.ReadUInt16();
                    var index = tree.ReadUInt16();
                    var offset = tree.ReadUInt32();
                    var length = tree.ReadUInt32();
                    if (tree.ReadUInt16() != ushort.MaxValue)
                        throw new InvalidDataException("VPK 条目结束标记无效。");

                    var fileName = extension == " " ? name : $"{name}.{extension}";
                    var entryName = folder == " " ? fileName : $"{folder}/{fileName}";
                    var preload = tree.ReadBytes(preloadSize);
                    if (preload.Length != preloadSize ||
                        index == EmbeddedIndex && length > 0 && (long)offset + length > (inlineSize ?? stream.Length - dataStart))
                        throw new InvalidDataException($"VPK 条目不完整：{entryName}");
                    entries.Add(new(entryName.Replace('\\', '/'), checksum, index, offset, length, preload));
                }
            }
        }

        return new(path, dataStart, inlineSize ?? stream.Length - dataStart, entries);
    }

    public byte[] ReadSmall(VpkEntry entry, int limit)
    {
        if (entry.Size > limit)
            throw new InvalidDataException($"VPK 条目超过 {Files.FormatSize(limit)}：{entry.Name}");
        using var buffer = new MemoryStream((int)entry.Size);
        CopyTo(entry, buffer, CancellationToken.None);
        return buffer.ToArray();
    }

    public void CopyTo(VpkEntry entry, Stream output, CancellationToken token)
    {
        var crc = UpdateCrc(uint.MaxValue, entry.Preload);
        output.Write(entry.Preload);
        if (entry.Length > 0)
        {
            var dataPath = _path;
            long offset = entry.Offset;
            if (entry.ArchiveIndex == EmbeddedIndex)
            {
                if (offset + entry.Length > _dataSize)
                    throw new InvalidDataException($"VPK 条目超出数据区：{entry.Name}");
                offset += _dataStart;
            }
            else
            {
                dataPath = SegmentPath(entry.ArchiveIndex);
            }

            using var source = File.OpenRead(dataPath);
            if (offset + entry.Length > source.Length)
                throw new InvalidDataException($"VPK 分卷或条目不完整：{entry.Name}");
            source.Position = offset;
            crc = Transfer(source, output, entry.Length, crc, token);
        }

        if (~crc != entry.Checksum)
            throw new InvalidDataException($"VPK 条目 CRC 校验失败：{entry.Name}");
    }

    internal string SegmentPath(ushort index)
    {
        var stem = Path.GetFileNameWithoutExtension(_path);
        if (!stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("分卷 VPK 必须从 _dir.vpk 打开。");
        return Path.Combine(Path.GetDirectoryName(_path)!, $"{stem[..^3]}{index:000}.vpk");
    }

    private static string ReadName(BinaryReader reader)
    {
        var bytes = new ArrayBufferWriter<byte>();
        byte value;
        while ((value = reader.ReadByte()) != 0)
        {
            if (bytes.WrittenCount >= 4096)
                throw new InvalidDataException("VPK 条目路径过长。");
            bytes.GetSpan(1)[0] = value;
            bytes.Advance(1);
        }

        try
        {
            return StrictUtf8.GetString(bytes.WrittenSpan);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes.WrittenSpan);
        }
    }

    private static uint Transfer(Stream source, Stream output, long remaining, uint crc, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remaining, buffer.Length);
                var chunk = buffer.AsSpan(0, count);
                source.ReadExactly(chunk);
                output.Write(chunk);
                crc = UpdateCrc(crc, chunk);
                remaining -= count;
            }
            return crc;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
            crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) != 0 ? 0xEDB88320u : 0u);
        return value;
    }).ToArray();
}
