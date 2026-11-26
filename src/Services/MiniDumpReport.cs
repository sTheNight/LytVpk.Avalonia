using System.Text;

namespace LytVpk.Avalonia.Services;

internal static class MiniDumpReport
{
    private static readonly string[] StreamNames =
    [
        "Unused", "Reserved", "Reserved", "ThreadList", "ModuleList", "MemoryList", "Exception", "SystemInfo",
        "ThreadExList", "Memory64List", "CommentA", "CommentW", "HandleData", "FunctionTable", "UnloadedModuleList",
        "MiscInfo", "MemoryInfoList", "ThreadInfoList", "HandleOperationList", "Token", "JavaScriptData",
        "SystemMemoryInfo", "ProcessVmCounters", "IptTrace", "ThreadNames"
    ];

    public static string Read(string path, CancellationToken token)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream, Encoding.Unicode);
        if (stream.Length < 32 || reader.ReadUInt32() != 0x504d444d)
            throw new InvalidDataException("选择的文件不是 Windows MiniDump。");

        var version = reader.ReadUInt32();
        var count = reader.ReadUInt32();
        var directory = reader.ReadUInt32();
        reader.ReadUInt32();
        var timestamp = reader.ReadUInt32();
        var flags = reader.ReadUInt64();
        if (count > 16384 || (long)directory + count * 12L > stream.Length)
            throw new InvalidDataException("转储目录超出文件范围。");

        var report = new StringBuilder(Path.GetFileName(path));
        report.AppendLine().AppendLine($"大小 {Files.FormatSize(stream.Length)} · 格式 0x{version:X8} · 标志 0x{flags:X}");
        if (timestamp != 0)
            report.AppendLine($"生成时间 {DateTimeOffset.FromUnixTimeSeconds(timestamp).ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}");

        stream.Position = directory;
        var streams = new (uint Type, uint Size, uint Address)[count];
        for (var index = 0; index < streams.Length; index++)
            streams[index] = (reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32());

        var streamsReport = new StringBuilder($"\n流目录 · {count} 项\n");
        var moduleRanges = new List<(ulong Base, uint Size, string Name)>();
        (ulong Address, uint Code, uint Thread)? crash = null;
        foreach (var (type, size, address) in streams)
        {
            token.ThrowIfCancellationRequested();
            var name = type < StreamNames.Length ? StreamNames[type] : $"Unknown({type})";
            streamsReport.AppendLine($"{name}   0x{address:X8}   {Files.FormatSize(size)}");
            try
            {
                EnsureRange(address, size, stream.Length);
                stream.Position = address;
                switch (type)
                {
                    case 3:
                    case 8:
                        var stride = type == 3 ? 48u : 64u;
                        var threads = ReadCount(reader, size, stride);
                        report.AppendLine().AppendLine($"线程 · {threads} 项");
                        for (var i = 0; i < Math.Min(threads, 300); i++)
                        {
                            stream.Position = address + 4L + i * (long)stride;
                            var id = reader.ReadUInt32();
                            stream.Position += 12;
                            var tib = reader.ReadUInt64();
                            var stack = reader.ReadUInt64();
                            report.AppendLine($"  TID {id} · TEB 0x{tib:X} · 栈 0x{stack:X}");
                        }
                        break;
                    case 4:
                        var modules = ReadCount(reader, size, 108);
                        report.AppendLine().AppendLine($"模块 · {modules} 项");
                        for (var i = 0; i < Math.Min(modules, 1000); i++)
                        {
                            stream.Position = address + 4L + i * 108L;
                            var imageBase = reader.ReadUInt64();
                            var imageSize = reader.ReadUInt32();
                            stream.Position += 8;
                            var moduleName = ReadString(reader, reader.ReadUInt32());
                            report.AppendLine($"  0x{imageBase:X}   {Files.FormatSize(imageSize)}   {moduleName}");
                            moduleRanges.Add((imageBase, imageSize, moduleName));
                        }
                        break;
                    case 5:
                        var regions = ReadCount(reader, size, 16);
                        report.AppendLine().AppendLine($"内存范围 · {regions} 项");
                        for (var i = 0; i < Math.Min(regions, 200); i++)
                        {
                            var rangeStart = reader.ReadUInt64();
                            var rangeSize = reader.ReadUInt32();
                            reader.ReadUInt32();
                            report.AppendLine($"  0x{rangeStart:X}   {Files.FormatSize(rangeSize)}");
                        }
                        break;
                    case 6:
                        EnsureRange(0, 32, size);
                        var thread = reader.ReadUInt32();
                        reader.ReadUInt32();
                        var code = reader.ReadUInt32();
                        stream.Position += 12;
                        crash = (reader.ReadUInt64(), code, thread);
                        break;
                    case 7:
                        EnsureRange(0, 20, size);
                        var architecture = reader.ReadUInt16();
                        stream.Position += 4;
                        var processors = reader.ReadByte();
                        stream.Position++;
                        var major = reader.ReadUInt32();
                        var minor = reader.ReadUInt32();
                        var build = reader.ReadUInt32();
                        var cpu = architecture switch { 0 => "x86", 9 => "x64", 12 => "ARM64", _ => architecture.ToString() };
                        report.AppendLine().AppendLine($"系统 · Windows {major}.{minor}.{build} · {cpu} · {processors} 个处理器");
                        break;
                    case 9:
                        EnsureRange(0, 16, size);
                        var ranges = reader.ReadUInt64();
                        reader.ReadUInt64();
                        if (ranges > (size - 16) / 16)
                            throw new InvalidDataException("64 位内存范围列表超出文件范围。");
                        report.AppendLine().AppendLine($"64 位内存范围 · {ranges} 项");
                        for (ulong i = 0; i < Math.Min(ranges, 200UL); i++)
                            report.AppendLine($"  0x{reader.ReadUInt64():X}   {reader.ReadUInt64():N0} B");
                        break;
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
            {
                report.AppendLine($"  {name} · {exception.Message}");
            }
        }

        if (crash is { } error)
        {
            var origin = moduleRanges.FirstOrDefault(module =>
                error.Address >= module.Base && error.Address - module.Base < module.Size);
            var moduleText = origin.Name is null ? "" : $"\n{origin.Name} +0x{error.Address - origin.Base:X}";
            report.Insert(0, $"异常代码 0x{error.Code:X8} · 地址 0x{error.Address:X} · 线程 {error.Thread}{moduleText}\n\n");
        }
        return report.Append(streamsReport).ToString();
    }

    private static uint ReadCount(BinaryReader reader, uint size, uint stride)
    {
        EnsureRange(0, 4, size);
        var count = reader.ReadUInt32();
        EnsureRange(4, count * (long)stride, size);
        return count;
    }

    private static string ReadString(BinaryReader reader, uint address)
    {
        var original = reader.BaseStream.Position;
        try
        {
            EnsureRange(address, 4, reader.BaseStream.Length);
            reader.BaseStream.Position = address;
            var size = reader.ReadUInt32();
            if (size > 65536 || size % 2 != 0)
                throw new InvalidDataException("模块名称长度无效。");
            EnsureRange(address + 4L, size, reader.BaseStream.Length);
            return Encoding.Unicode.GetString(reader.ReadBytes((int)size)).TrimEnd('\0');
        }
        finally { reader.BaseStream.Position = original; }
    }

    private static void EnsureRange(long offset, long size, long length)
    {
        if (offset > length || size > length - offset)
            throw new InvalidDataException("转储数据超出文件范围。");
    }
}
