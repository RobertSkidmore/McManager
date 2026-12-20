using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>
/// Minecraft's server list ping: whether a server is up, its message, version and who is on it.
/// Follows the game's own rules for addresses, including the _minecraft._tcp SRV record playit.gg uses.
/// </summary>
public static class Ping
{
    public record Result(bool Online, string Address, string? Motd, string? Version, int Players, int Max, List<string> Sample, int Ms, string? Icon);

    public static async Task<Result> Run(string address, CancellationToken ct)
    {
        address = address.Trim();
        if (address.Length is 0 or > 255 || address.Any(char.IsWhiteSpace)) throw new ArgumentException("That isn't a server address");
        var (host, port) = Split(address);
        if (port == null)
        {
            var srv = await Srv($"_minecraft._tcp.{host}", ct);
            if (srv != null) { host = srv.Value.target; port = srv.Value.port; }
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(6));
        using var tcp = new TcpClient();
        var sw = Stopwatch.StartNew();
        try { await tcp.ConnectAsync(host, port ?? 25565, cts.Token); }
        catch (Exception) { return new(false, address, null, null, 0, 0, [], 0, null); }
        var ms = (int)sw.ElapsedMilliseconds;
        var s = tcp.GetStream();
        var hs = new List<byte>();
        VarInt(hs, 0); VarInt(hs, 767); Str(hs, host); hs.Add((byte)((port ?? 25565) >> 8)); hs.Add((byte)((port ?? 25565) & 0xff)); VarInt(hs, 1);
        await Send(s, hs, cts.Token);
        await Send(s, [0], cts.Token);
        await ReadVarInt(s, cts.Token);           // length
        await ReadVarInt(s, cts.Token);           // packet id
        var len = await ReadVarInt(s, cts.Token); // json length
        var buf = new byte[len];
        await s.ReadExactlyAsync(buf, cts.Token);
        var j = JsonNode.Parse(Encoding.UTF8.GetString(buf));
        var sample = j?["players"]?["sample"]?.AsArray().Select(p => p?["name"]?.GetValue<string>() ?? "").Where(n => n.Length > 0 && !n.Contains('§')).ToList() ?? [];
        return new(true, address, Motd(j?["description"]), j?["version"]?["name"]?.GetValue<string>(),
            j?["players"]?["online"]?.GetValue<int>() ?? 0, j?["players"]?["max"]?.GetValue<int>() ?? 0, sample, ms, j?["favicon"]?.GetValue<string>());
    }

    static (string host, int? port) Split(string a)
    {
        var i = a.LastIndexOf(':');
        if (i > 0 && !a.Contains(']') && a.IndexOf(':') == i && int.TryParse(a[(i + 1)..], out var p) && p is > 0 and < 65536) return (a[..i], p);
        return (a, null);
    }

    /// <summary>Plain text of a message that may be a string or chat JSON with "extra" parts; colour codes removed.</summary>
    static string? Motd(JsonNode? d)
    {
        if (d == null) return null;
        var sb = new StringBuilder();
        void walk(JsonNode? n)
        {
            if (n is JsonValue v) { sb.Append(v.ToString()); return; }
            if (n is JsonArray a) { foreach (var x in a) walk(x); return; }
            if (n?["text"] is JsonNode t) sb.Append(t.ToString());
            if (n?["extra"] is JsonArray e) foreach (var x in e) walk(x);
        }
        walk(d);
        var txt = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "§.", "");
        return txt.Trim();
    }

    static void VarInt(List<byte> b, int v) { var u = (uint)v; do { var x = (byte)(u & 0x7f); u >>= 7; if (u != 0) x |= 0x80; b.Add(x); } while (u != 0); }
    static void Str(List<byte> b, string s) { var x = Encoding.UTF8.GetBytes(s); VarInt(b, x.Length); b.AddRange(x); }
    static async Task Send(NetworkStream s, List<byte> body, CancellationToken ct)
    {
        var p = new List<byte>(); VarInt(p, body.Count); p.AddRange(body);
        await s.WriteAsync(p.ToArray(), ct);
    }
    static async Task<int> ReadVarInt(NetworkStream s, CancellationToken ct)
    {
        int v = 0, shift = 0; var one = new byte[1];
        while (true)
        {
            await s.ReadExactlyAsync(one, ct);
            v |= (one[0] & 0x7f) << shift;
            if ((one[0] & 0x80) == 0) return v;
            shift += 7; if (shift > 28) throw new InvalidDataException("Bad reply");
        }
    }

    /// <summary>One SRV lookup against this computer's DNS servers (no extra libraries).</summary>
    public static async Task<(string target, int port)?> Srv(string name, CancellationToken ct)
    {
        var servers = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => { try { return n.GetIPProperties().DnsAddresses; } catch { return []; } })
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)).Distinct().ToList();
        // systemd-resolved lists only 127.0.0.53, which is skipped above; ask it too.
        if (!OperatingSystem.IsWindows()) servers.Add(IPAddress.Parse("127.0.0.53"));
        servers.Add(IPAddress.Parse("1.1.1.1"));
        var id = (ushort)Random.Shared.Next(65536);
        var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.TrimEnd('.').Split('.')) { var b = Encoding.ASCII.GetBytes(label); q.Add((byte)b.Length); q.AddRange(b); }
        q.AddRange(new byte[] { 0, 0, 33, 0, 1 });
        foreach (var server in servers)
        {
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(2));
                await udp.SendAsync(q.ToArray(), new IPEndPoint(server, 53), cts.Token);
                var r = (await udp.ReceiveAsync(cts.Token)).Buffer;
                if (r.Length < 12 || r[0] != q[0] || r[1] != q[1]) continue;
                var rcode = r[3] & 0x0f;
                if (rcode == 3) return null; // no such name: plain host
                int qd = r[4] << 8 | r[5], an = r[6] << 8 | r[7], p = 12;
                for (var i = 0; i < qd; i++) { SkipName(r, ref p); p += 4; }
                for (var i = 0; i < an; i++)
                {
                    SkipName(r, ref p);
                    int type = r[p] << 8 | r[p + 1], rdlen = r[p + 8] << 8 | r[p + 9]; p += 10;
                    if (type == 33)
                    {
                        var port = r[p + 4] << 8 | r[p + 5];
                        var q2 = p + 6;
                        return (ReadName(r, q2), port);
                    }
                    p += rdlen;
                }
                return null;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }

    static void SkipName(byte[] r, ref int p)
    {
        while (true) { var l = r[p]; if (l == 0) { p++; return; } if ((l & 0xc0) == 0xc0) { p += 2; return; } p += l + 1; }
    }

    static string ReadName(byte[] r, int p)
    {
        var parts = new List<string>();
        for (var hops = 0; hops < 20; hops++)
        {
            var l = r[p];
            if (l == 0) break;
            if ((l & 0xc0) == 0xc0) { p = (l & 0x3f) << 8 | r[p + 1]; continue; }
            parts.Add(Encoding.ASCII.GetString(r, p + 1, l)); p += l + 1;
        }
        return string.Join('.', parts);
    }
}
