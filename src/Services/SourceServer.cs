using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LytVpk.Avalonia.Services;

internal sealed record ServerAddress(string Host, int Port)
{
    public string Value => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static ServerAddress Parse(string input)
    {
        var address = input.Trim();
        const string protocol = "steam://connect/";
        if (address.StartsWith(protocol, StringComparison.OrdinalIgnoreCase))
            address = address[protocol.Length..].TrimEnd('/');
        if (address.StartsWith("connect ", StringComparison.OrdinalIgnoreCase))
            address = address[8..].Trim();
        if (!address.StartsWith('[') && IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            return new(ip.ToString(), 27015);

        if (!Uri.TryCreate("udp://" + address, UriKind.Absolute, out var uri) ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            uri.Port == 0 || address.Any(char.IsWhiteSpace))
            throw new FormatException("请输入有效的服务器地址和端口（1–65535）。");

        var host = uri.IdnHost.Trim('[', ']').ToLowerInvariant();
        return new(host, uri.Port < 0 ? 27015 : uri.Port);
    }
}

internal sealed record ServerOnline(string Name, string Map, string Mode, int Players, int Capacity)
{
    public string PlayerCount => $"{Players} / {Capacity}";
}
internal sealed record ServerPlayer(string Name, int Score, float Seconds)
{
    public string Summary
    {
        get
        {
            var minutes = float.IsFinite(Seconds) ? Math.Clamp((double)Seconds / 60, 0, int.MaxValue) : 0;
            return $"{Score} 分 · {minutes.ToString("0", CultureInfo.InvariantCulture)} 分钟";
        }
    }
}

internal static class SourceServer
{
    public static async Task<ServerOnline> InfoAsync(ServerAddress address, CancellationToken token)
    {
        var response = await QueryAsync(address, [0xff, 0xff, 0xff, 0xff, 0x54, .. "Source Engine Query\0"u8], 0x49, token)
            .ConfigureAwait(false);
        using var reader = new BinaryReader(new MemoryStream(response, 5, response.Length - 5));
        reader.ReadByte();
        var name = ReadString(reader);
        var map = ReadString(reader);
        ReadString(reader);
        var mode = ReadString(reader);
        reader.ReadUInt16();
        return new(name, map, mode, reader.ReadByte(), reader.ReadByte());
    }

    public static async Task<ServerPlayer[]> PlayersAsync(ServerAddress address, CancellationToken token)
    {
        var response = await QueryAsync(address, [0xff, 0xff, 0xff, 0xff, 0x55, 0xff, 0xff, 0xff, 0xff], 0x44, token)
            .ConfigureAwait(false);
        using var reader = new BinaryReader(new MemoryStream(response, 5, response.Length - 5));
        var result = new ServerPlayer[reader.ReadByte()];
        for (var i = 0; i < result.Length; i++)
        {
            reader.ReadByte();
            result[i] = new(ReadString(reader), reader.ReadInt32(), reader.ReadSingle());
        }
        return result;
    }

    private static async Task<byte[]> QueryAsync(ServerAddress address, byte[] request, byte type, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var ips = await Dns.GetHostAddressesAsync(address.Host, deadline.Token).ConfigureAwait(false);
            var ip = ips.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ??
                ips.FirstOrDefault() ?? throw new IOException("服务器地址无法解析。");
            using var socket = new UdpClient(ip.AddressFamily);
            socket.Connect(ip, address.Port);
            await socket.SendAsync(request, deadline.Token).ConfigureAwait(false);
            var packet = await ReceiveAsync(socket, deadline.Token).ConfigureAwait(false);
            if (packet.Length >= 9 && packet[4] == 0x41)
            {
                var challenge = packet[5..9];
                request = request[4] == 0x55 ? [.. request[..5], .. challenge] : [.. request, .. challenge];
                await socket.SendAsync(request, deadline.Token).ConfigureAwait(false);
                packet = await ReceiveAsync(socket, deadline.Token).ConfigureAwait(false);
            }

            if (packet.Length < 5 || BinaryPrimitives.ReadInt32LittleEndian(packet) != -1 || packet[4] != type)
                throw new InvalidDataException("服务器返回了不支持的查询响应。");
            return packet;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("服务器查询超时。");
        }
    }

    private static async Task<byte[]> ReceiveAsync(UdpClient socket, CancellationToken token)
    {
        var first = (await socket.ReceiveAsync(token).ConfigureAwait(false)).Buffer;
        if (first.Length < 12 || BinaryPrimitives.ReadInt32LittleEndian(first) != -2)
            return first;

        var request = BinaryPrimitives.ReadUInt32LittleEndian(first.AsSpan(4));
        if ((request & 0x80000000u) != 0)
            throw new InvalidDataException("服务器使用了压缩分包响应。");

        var packetCount = first[8];
        if (packetCount is 0 or > 32)
            throw new InvalidDataException("服务器分包数量无效。");
        var parts = new byte[packetCount][];
        var packet = first;
        var remaining = parts.Length;
        for (var received = 0; received < parts.Length * 2; received++)
        {
            if (packet.Length >= 12 && BinaryPrimitives.ReadInt32LittleEndian(packet) == -2 &&
                BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)) == request &&
                packet[8] == parts.Length && packet[9] < parts.Length && parts[packet[9]] is null)
            {
                parts[packet[9]] = packet[12..];
                if (--remaining == 0)
                    return parts.SelectMany(part => part).ToArray();
            }
            packet = (await socket.ReceiveAsync(token).ConfigureAwait(false)).Buffer;
        }
        throw new InvalidDataException("服务器分包响应不完整。");
    }

    private static string ReadString(BinaryReader reader)
    {
        using var buffer = new MemoryStream();
        byte value;
        while ((value = reader.ReadByte()) != 0)
        {
            if (buffer.Length >= 4096)
                throw new InvalidDataException("服务器返回的文本过长。");
            buffer.WriteByte(value);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
