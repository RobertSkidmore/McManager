using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace McManager.Shared;

/// <summary>Result of pinging a Minecraft server the way a game client's server list does.</summary>
public class PingResult
{
    public bool Ok { get; set; }
    public double LatencyMs { get; set; }
    public string? Motd { get; set; }
    public string? Version { get; set; }
    public int? Online { get; set; }
    public int? Max { get; set; }
    public string? Error { get; set; }

    public override string ToString() => Ok ? $"ok|{LatencyMs:0}|{Version}|{Online}/{Max}" : $"fail|{Error}";

    public static PingResult? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var p = s.Split('|');
        if (p[0] == "ok")
            return new PingResult { Ok = true, LatencyMs = p.Length > 1 && double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var l) ? l : 0, Version = p.Length > 2 ? p[2] : null };
        return new PingResult { Ok = false, Error = p.Length > 1 ? string.Join('|', p[1..]) : "failed" };
    }
}

/// <summary>Java "server list ping" (TCP) and Bedrock RakNet unconnected ping (UDP).</summary>
public static class McPing
{
    public static async Task<PingResult> JavaAsync(string host, int port, TimeSpan? timeout = null)
    {
        var t = timeout ?? TimeSpan.FromSeconds(5);
        using var cts = new CancellationTokenSource(t);
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(host, port, cts.Token);
            var connectMs = sw.Elapsed.TotalMilliseconds;
            var s = tcp.GetStream();

            // Handshake: id 0, protocol -1 (status), host, port, next state 1.
            var hs = new List<byte>();
            WriteVarInt(hs, 0);
            WriteVarInt(hs, -1);
            var hb = Encoding.UTF8.GetBytes(host);
            WriteVarInt(hs, hb.Length);
            hs.AddRange(hb);
            hs.Add((byte)(port >> 8));
            hs.Add((byte)port);
            WriteVarInt(hs, 1);
            await SendPacket(s, hs, cts.Token);
            await SendPacket(s, new List<byte> { 0 }, cts.Token); // status request

            var len = await ReadVarInt(s, cts.Token);
            if (len <= 0 || len > 1 << 21) throw new IOException("bad status response");
            var buf = new byte[len];
            await s.ReadExactlyAsync(buf, cts.Token);
            var pos = 0;
            ReadVarInt(buf, ref pos); // packet id
            var jsonLen = ReadVarInt(buf, ref pos);
            var json = Encoding.UTF8.GetString(buf, pos, Math.Min(jsonLen, buf.Length - pos));

            var r = new PingResult { Ok = true, LatencyMs = connectMs };
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("version", out var v) && v.TryGetProperty("name", out var vn)) r.Version = vn.GetString();
            if (root.TryGetProperty("players", out var pl))
            {
                if (pl.TryGetProperty("online", out var on)) r.Online = on.GetInt32();
                if (pl.TryGetProperty("max", out var mx)) r.Max = mx.GetInt32();
            }
            if (root.TryGetProperty("description", out var d)) r.Motd = DescText(d);
            return r;
        }
        catch (Exception ex)
        {
            return new PingResult { Ok = false, Error = ex is OperationCanceledException ? "timed out" : ex is SocketException se ? se.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "connection refused (nothing listening on that port)",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable => "host unreachable",
                SocketError.TimedOut => "timed out",
                _ => se.Message,
            } : ex.Message };
        }
    }

    /// <summary>Plain TCP connect test (e.g. Geyser's NetherNet signaling port).</summary>
    public static async Task<PingResult> TcpAsync(string host, int port, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(4));
        try
        {
            using var tcp = new TcpClient();
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(host, port, cts.Token);
            return new PingResult { Ok = true, LatencyMs = sw.Elapsed.TotalMilliseconds };
        }
        catch (Exception ex)
        {
            return new PingResult { Ok = false, Error = ex is OperationCanceledException ? "timed out" : ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused } ? "connection refused" : ex.Message };
        }
    }

    private static readonly byte[] RakMagic = { 0x00, 0xff, 0xff, 0x00, 0xfe, 0xfe, 0xfe, 0xfe, 0xfd, 0xfd, 0xfd, 0xfd, 0x12, 0x34, 0x56, 0x78 };

    public static async Task<PingResult> BedrockAsync(string host, int port, TimeSpan? timeout = null)
    {
        var t = timeout ?? TimeSpan.FromSeconds(4);
        try
        {
            var addrs = IPAddress.TryParse(host, out var ip) ? new[] { ip } : await Dns.GetHostAddressesAsync(host);
            var target = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.First();
            using var udp = new UdpClient(target.AddressFamily);
            var ping = new byte[1 + 8 + 16 + 8];
            ping[0] = 0x01;
            BinaryPrimitives.WriteInt64BigEndian(ping.AsSpan(1), Environment.TickCount64);
            RakMagic.CopyTo(ping, 9);
            BinaryPrimitives.WriteInt64BigEndian(ping.AsSpan(25), Random.Shared.NextInt64());
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(t);
            // UDP: resend a couple of times in case a packet is lost.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await udp.SendAsync(ping, new IPEndPoint(target, port), cts.Token);
                var recv = udp.ReceiveAsync(cts.Token).AsTask();
                var done = await Task.WhenAny(recv, Task.Delay(TimeSpan.FromMilliseconds(t.TotalMilliseconds / 3), cts.Token));
                if (done != recv) continue;
                var data = recv.Result.Buffer;
                if (data.Length < 35 || data[0] != 0x1c) continue;
                var r = new PingResult { Ok = true, LatencyMs = sw.Elapsed.TotalMilliseconds };
                var strLen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(33));
                var str = Encoding.UTF8.GetString(data, 35, Math.Min(strLen, data.Length - 35));
                var f = str.Split(';');
                if (f.Length > 1) r.Motd = f[1];
                if (f.Length > 3) r.Version = f[3];
                if (f.Length > 5 && int.TryParse(f[4], out var on) && int.TryParse(f[5], out var mx)) { r.Online = on; r.Max = mx; }
                return r;
            }
            return new PingResult { Ok = false, Error = "no answer (UDP blocked, wrong port, or Geyser not running)" };
        }
        catch (Exception ex)
        {
            return new PingResult { Ok = false, Error = ex is OperationCanceledException ? "no answer (timed out)" : ex.Message };
        }
    }

    private static string DescText(JsonElement d)
    {
        if (d.ValueKind == JsonValueKind.String) return d.GetString() ?? "";
        var sb = new StringBuilder();
        if (d.TryGetProperty("text", out var t)) sb.Append(t.GetString());
        if (d.TryGetProperty("extra", out var ex) && ex.ValueKind == JsonValueKind.Array)
            foreach (var e in ex.EnumerateArray()) sb.Append(DescText(e));
        return sb.ToString();
    }

    private static void WriteVarInt(List<byte> b, int v)
    {
        var u = (uint)v;
        do
        {
            var x = (byte)(u & 0x7f);
            u >>= 7;
            if (u != 0) x |= 0x80;
            b.Add(x);
        } while (u != 0);
    }

    private static async Task SendPacket(Stream s, List<byte> body, CancellationToken ct)
    {
        var pkt = new List<byte>();
        WriteVarInt(pkt, body.Count);
        pkt.AddRange(body);
        await s.WriteAsync(pkt.ToArray(), ct);
    }

    private static async Task<int> ReadVarInt(Stream s, CancellationToken ct)
    {
        int v = 0, shift = 0;
        var one = new byte[1];
        while (true)
        {
            await s.ReadExactlyAsync(one, ct);
            v |= (one[0] & 0x7f) << shift;
            if ((one[0] & 0x80) == 0) return v;
            shift += 7;
            if (shift > 35) throw new IOException("varint too long");
        }
    }

    private static int ReadVarInt(byte[] b, ref int pos)
    {
        int v = 0, shift = 0;
        while (pos < b.Length)
        {
            var x = b[pos++];
            v |= (x & 0x7f) << shift;
            if ((x & 0x80) == 0) return v;
            shift += 7;
            if (shift > 35) break;
        }
        return v;
    }
}
