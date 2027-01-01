using SharpCompress.Archives;
using SharpCompress.Common;
using System.Buffers;
using System.IO.Compression;
using System.Text;

namespace LytVpk.Avalonia.Services;

internal sealed record VpkEntry(string Name, uint Checksum, ushort ArchiveIndex, uint Offset, uint Length, byte[] Preload) {
    public long Size => (long)Length + Preload.Length;
}

internal sealed class VpkArchive {
    private const uint Signature = 0x55AA1234;
    private const ushort EmbeddedIndex = 0x7FFF;
    private const int MaxTreeSize = 64 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string _path;
    private readonly long _dataStart;
    private readonly long _dataSize;

    private VpkArchive(string path, long dataStart, long dataSize, List<VpkEntry> entries) {
        _path = path;
        _dataStart = dataStart;
        _dataSize = dataSize;
        Entries = entries;
    }

    public IReadOnlyList<VpkEntry> Entries { get; }

    public static VpkArchive Open(string path) {
        using var stream = File.OpenRead(path);
        if (stream.Length < 12)
            throw new InvalidDataException("VPK 文件头不完整。");
        using var header = new BinaryReader(stream);
        if (header.ReadUInt32() != Signature) {
            stream.Dispose();
            if (DetectRenamedArchiveFormat(path) is { } format)
                throw new InvalidDataException($"实为 {format} 压缩包，请解压后导入 VPK。");
            throw new InvalidDataException("VPK 文件签名无效。");
        }
        var version = header.ReadUInt32();
        var treeSize = header.ReadUInt32();
        if (version is not (1 or 2))
            throw new InvalidDataException($"不支持 VPK 版本 {version}。");

        long? inlineSize = null;
        if (version == 2) {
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
        while ((extension = ReadName(tree)).Length > 0) {
            string folder;
            while ((folder = ReadName(tree)).Length > 0) {
                string name;
                while ((name = ReadName(tree)).Length > 0) {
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

    public byte[] ReadSmall(VpkEntry entry, int limit) {
        if (entry.Size > limit)
            throw new InvalidDataException($"VPK 条目超过 {Files.FormatSize(limit)}：{entry.Name}");
        using var buffer = new MemoryStream((int)entry.Size);
        CopyTo(entry, buffer, CancellationToken.None);
        return buffer.ToArray();
    }

    public void CopyTo(VpkEntry entry, Stream output, CancellationToken token) {
        CopyToCore(entry, output, null, token);
    }

    public void VerifyAll(CancellationToken token) {
        var streams = new Dictionary<string, FileStream>(Files.PathComparer);
        try {
            foreach (var entry in Entries) {
                token.ThrowIfCancellationRequested();
                CopyToCore(entry, Stream.Null, streams, token);
            }
        } finally {
            foreach (var stream in streams.Values)
                stream.Dispose();
        }
    }

    private void CopyToCore(VpkEntry entry, Stream output, Dictionary<string, FileStream>? streamCache, CancellationToken token) {
        var crc = UpdateCrc(uint.MaxValue, entry.Preload);
        output.Write(entry.Preload);
        if (entry.Length > 0) {
            var dataPath = _path;
            long offset = entry.Offset;
            if (entry.ArchiveIndex == EmbeddedIndex) {
                if (offset + entry.Length > _dataSize)
                    throw new InvalidDataException($"VPK 条目超出数据区：{entry.Name}");
                offset += _dataStart;
            } else {
                dataPath = SegmentPath(entry.ArchiveIndex);
            }

            FileStream source;
            var ownsStream = false;
            if (streamCache is not null) {
                if (!streamCache.TryGetValue(dataPath, out source!)) {
                    source = File.OpenRead(dataPath);
                    streamCache[dataPath] = source;
                }
            } else {
                source = File.OpenRead(dataPath);
                ownsStream = true;
            }

            try {
                if (offset + entry.Length > source.Length)
                    throw new InvalidDataException($"VPK 分卷或条目不完整：{entry.Name}");
                source.Position = offset;
                crc = Transfer(source, output, entry.Length, crc, token);
            } finally {
                if (ownsStream)
                    source.Dispose();
            }
        }

        if (~crc != entry.Checksum)
            throw new InvalidDataException($"VPK 条目 CRC 校验失败：{entry.Name}");
    }

    internal string SegmentPath(ushort index) {
        var stem = Path.GetFileNameWithoutExtension(_path);
        if (!stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("分卷 VPK 必须从 _dir.vpk 打开。");
        return Path.Combine(Path.GetDirectoryName(_path)!, $"{stem[..^3]}{index:000}.vpk");
    }

    private static string ReadName(BinaryReader reader) {
        var bytes = new ArrayBufferWriter<byte>();
        byte value;
        while ((value = reader.ReadByte()) != 0) {
            if (bytes.WrittenCount >= 4096)
                throw new InvalidDataException("VPK 条目路径过长。");
            bytes.GetSpan(1)[0] = value;
            bytes.Advance(1);
        }

        try {
            return StrictUtf8.GetString(bytes.WrittenSpan);
        } catch (DecoderFallbackException) {
            return Encoding.Latin1.GetString(bytes.WrittenSpan);
        }
    }

    private static uint Transfer(Stream source, Stream output, long remaining, uint crc, CancellationToken token) {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try {
            while (remaining > 0) {
                token.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remaining, buffer.Length);
                var chunk = buffer.AsSpan(0, count);
                source.ReadExactly(chunk);
                output.Write(chunk);
                crc = UpdateCrc(crc, chunk);
                remaining -= count;
            }
            return crc;
        } finally {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes) {
        foreach (var value in bytes)
            crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }

    internal static string? DetectRenamedArchiveFormat(string path) {
        Span<byte> magic = stackalloc byte[8];
        int read;
        try {
            using var stream = File.OpenRead(path);
            read = stream.Read(magic);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }

        if (read < 4)
            return null;

        // ZIP: local file header (PK\x03\x04) or empty archive EOCD (PK\x05\x06)
        if (magic[0] == 0x50 && magic[1] == 0x4B &&
            ((magic[2] == 0x03 && magic[3] == 0x04) || (magic[2] == 0x05 && magic[3] == 0x06))) {
            try {
                using var zip = ZipFile.OpenRead(path);
                _ = zip.Entries.Count;
                return "ZIP";
            } catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException) {
                return null;
            }
        }

        // 7z: 37 7A BC AF 27 1C
        if (read >= 6 && magic[0] == 0x37 && magic[1] == 0x7A && magic[2] == 0xBC &&
            magic[3] == 0xAF && magic[4] == 0x27 && magic[5] == 0x1C) {
            return TryValidateSharpCompress(path, ArchiveType.SevenZip) ? "7z" : null;
        }

        // RAR4 (52 61 72 21 1A 07 00) / RAR5 (52 61 72 21 1A 07 01 00)
        if (read >= 7 && magic[0] == 0x52 && magic[1] == 0x61 && magic[2] == 0x72 &&
            magic[3] == 0x21 && magic[4] == 0x1A && magic[5] == 0x07 &&
            (magic[6] == 0x00 || (read >= 8 && magic[6] == 0x01 && magic[7] == 0x00))) {
            return TryValidateSharpCompress(path, ArchiveType.Rar) ? "RAR" : null;
        }

        return null;
    }

    private static bool TryValidateSharpCompress(string path, ArchiveType expectedType) {
        try {
            using var archive = ArchiveFactory.OpenArchive(path);
            if (archive.Type != expectedType)
                return false;
            foreach (var entry in archive.Entries) {
                _ = entry.Key;
            }
            return true;
        } catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or SharpCompressException) {
            return false;
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index => {
        var value = (uint)index;
        for (var bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) != 0 ? 0xEDB88320u : 0u);
        return value;
    }).ToArray();
}