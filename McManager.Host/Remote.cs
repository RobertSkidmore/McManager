using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>
/// Servers on another computer. Two halves:
///  • This machine as a host for someone else: it shows a 6-digit code; the other PC's McManager types it in
///    and gets a token that lets it manage servers here (over the home network, or Tailscale from outside).
///  • This machine using other hosts: paired computers are kept in machines.json and every request for them
///    is forwarded with their token (/api/machines/{id}/...).
/// The code works once, for 10 minutes, and 5 wrong tries close it.
/// </summary>
public static class Remote
{
    public const string Header = "X-McManager-Remote";
    public static int Port => int.TryParse(Environment.GetEnvironmentVariable("MCM_REMOTE_PORT"), out var p) ? p : 47801;
    public static int DiscoveryPort => int.TryParse(Environment.GetEnvironmentVariable("MCM_DISCOVERY_PORT"), out var p) ? p : 47802;
    const string Ask = "MCM-DISCOVER-1", Answer = "MCM-HERE-1";

    static readonly object Gate = new();
    static string ClientsFile => Path.Combine(Paths.Data, "paired-clients.json");
    static string MachinesFile => Path.Combine(Paths.Data, "machines.json");

    public static string MachineName() => Environment.MachineName;
    public static string Os() => RuntimeInformation.OSDescription;
    public static string MachineId()
    {
        var f = Path.Combine(Paths.Data, "machine-id.txt");
        if (File.Exists(f)) { var t = File.ReadAllText(f).Trim(); if (t.Length >= 8) return t; }
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
        File.WriteAllText(f, id);
        return id;
    }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    static List<T> Load<T>(string f) { try { return File.Exists(f) ? JsonSerializer.Deserialize<List<T>>(File.ReadAllText(f), Net.JsonOpts) ?? [] : []; } catch { return []; } }
    static void Save<T>(string f, List<T> v)
    {
        File.WriteAllText(f, JsonSerializer.Serialize(v, Net.JsonOpts));
        if (!Paths.IsWindows) try { File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }

    // ================================================================ this machine as a host for others

    public record Client(string Id, string Name, string TokenHash, DateTime Paired);
    static List<Client> clients = Load<Client>(ClientsFile);
    static string? code; static DateTime codeUntil; static int wrong; static string? claimedBy;

    public static bool Allowed(string? token) { if (string.IsNullOrEmpty(token)) return false; var h = Hash(token); lock (Gate) return clients.Any(c => Same(c.TokenHash, h)); }
    static bool IsOpen => code != null && DateTime.UtcNow < codeUntil;

    public static object Open()
    {
        lock (Gate)
        {
            code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            codeUntil = DateTime.UtcNow.AddMinutes(10); wrong = 0; claimedBy = null;
        }
        StartResponder();
        return Status();
    }

    public static object Status()
    {
        lock (Gate) return new
        {
            open = IsOpen, code = IsOpen ? code : null, expiresAt = IsOpen ? codeUntil : (DateTime?)null, claimedBy,
            name = MachineName(), addresses = LanAddresses().Select(a => a.ToString()).ToArray(), port = Port,
            clients = clients.Select(c => new { c.Id, c.Name, c.Paired }).ToArray(),
        };
    }

    public static void Close() { lock (Gate) code = null; }

    public static IResult Claim(string? tryCode, string? name)
    {
        lock (Gate)
        {
            if (!IsOpen) return Results.Json(new { error = "That computer isn't showing a code right now" }, statusCode: 409);
            if (tryCode is null || !Same(tryCode.Trim(), code!))
            {
                if (++wrong >= 5) code = null;
                return Results.Json(new { error = wrong >= 5 ? "Too many wrong tries. Show a new code on the other computer" : "That code isn't right" }, statusCode: 403);
            }
            code = null;
            return Results.Ok(Grant(name));
        }
    }

    /// <summary>Adds a paired computer and returns what it needs to manage this one. Used by a correct code,
    /// and over SSH (mcmanager-host pair --for), where logging in already proved who it is.</summary>
    public static object Grant(string? name)
    {
        lock (Gate)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var who = string.IsNullOrWhiteSpace(name) ? "Another computer" : name.Trim()[..Math.Min(40, name.Trim().Length)];
            clients.Add(new Client(Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(), who, Hash(token), DateTime.UtcNow));
            Save(ClientsFile, clients);
            claimedBy = who;
            return new { token, machineId = MachineId(), name = MachineName(), os = Os(), port = Port };
        }
    }

    /// <summary>Saves a computer paired over SSH (the token came back through the SSH session).</summary>
    public static Machine AddPaired(string id, string name, string address, string token, string os)
    {
        var m = new Machine(id, name, address, token, os, DateTime.UtcNow);
        lock (Gate) { machines.RemoveAll(x => x.Id == m.Id); machines.Add(m); Save(MachinesFile, machines); }
        return m;
    }

    public static bool Unpair(string id) { lock (Gate) { var n = clients.RemoveAll(c => c.Id == id); Save(ClientsFile, clients); return n > 0; } }

    // Answers "is anyone pairing?" broadcasts on the home network, only while a code is showing.
    static int responding;
    static void StartResponder()
    {
        if (Interlocked.Exchange(ref responding, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var udp = new UdpClient();
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                while (true)
                {
                    var r = await udp.ReceiveAsync();
                    if (!IsOpen || Encoding.UTF8.GetString(r.Buffer) != Ask) continue;
                    var reply = Encoding.UTF8.GetBytes($"{Answer}|{Port}|{MachineName()}");
                    await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint);
                }
            }
            catch (Exception e) { Console.Error.WriteLine($"Pairing responder stopped: {e.Message}"); Interlocked.Exchange(ref responding, 0); }
        });
    }

    /// <summary>Container and VM bridges (Docker, WSL, Hyper-V, VirtualBox) aren't ways in from another computer.</summary>
    static bool Virtual(NetworkInterface n)
    {
        var x = (n.Name + " " + n.Description).ToLowerInvariant();
        return x.StartsWith("docker") || x.StartsWith("br-") || x.StartsWith("veth") || x.StartsWith("virbr") || x.Contains("vethernet") || x.Contains("hyper-v")
            || x.Contains("virtualbox") || x.Contains("vmware") || x.Contains("wsl");
    }

    static IEnumerable<IPAddress> LanAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && !Virtual(n))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address);

    static IEnumerable<IPAddress> Broadcasts()
    {
        yield return IPAddress.Broadcast;
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            foreach (var a in n.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask is not null))
            {
                var ip = a.Address.GetAddressBytes(); var mask = a.IPv4Mask.GetAddressBytes();
                yield return new IPAddress(ip.Select((b, i) => (byte)(b | ~mask[i])).ToArray());
            }
    }

    // ================================================================ this machine using other hosts

    public record Machine(string Id, string Name, string Address, string Token, string Os, DateTime Paired);
    static List<Machine> machines = Load<Machine>(MachinesFile);
    public static Machine? Get(string id) { lock (Gate) return machines.FirstOrDefault(m => m.Id == id); }
    public static List<Machine> All() { lock (Gate) return machines.ToList(); }
    public static bool Forget(string id) { lock (Gate) { var n = machines.RemoveAll(m => m.Id == id); Save(MachinesFile, machines); return n > 0; } }

    /// <summary>Computers on the home network that are showing a code right now.</summary>
    public static async Task<List<(string Address, string Name)>> Find(int ms = 1500)
    {
        var found = new Dictionary<string, string>();
        using var udp = new UdpClient(0) { EnableBroadcast = true };
        var ask = Encoding.UTF8.GetBytes(Ask);
        foreach (var b in Broadcasts().Distinct()) try { await udp.SendAsync(ask, ask.Length, new IPEndPoint(b, DiscoveryPort)); } catch { }
        using var cts = new CancellationTokenSource(ms);
        try
        {
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token);
                var parts = Encoding.UTF8.GetString(r.Buffer).Split('|', 3);
                if (parts.Length == 3 && parts[0] == Answer && int.TryParse(parts[1], out var port))
                    found[$"{r.RemoteEndPoint.Address}:{port}"] = parts[2];
            }
        }
        catch (OperationCanceledException) { }
        return found.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public static async Task<Machine> Pair(string code, string? address)
    {
        code = new string((code ?? "").Where(char.IsDigit).ToArray());
        if (code.Length != 6) throw new ArgumentException("The code has 6 digits");
        List<string> targets;
        if (!string.IsNullOrWhiteSpace(address))
        {
            var a = address.Trim().Replace("http://", "").TrimEnd('/');
            targets = [a.Contains(':') ? a : $"{a}:{Port}"];
        }
        else
        {
            targets = (await Find()).Select(f => f.Address).ToList();
            if (targets.Count == 0) throw new InvalidOperationException("No computer on this network is showing a code. Check it's on and McManager is open there, or type its address");
        }
        string? lastError = null;
        foreach (var t in targets)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                using var res = await Http.PostAsync($"http://{t}/api/pair/claim",
                    new StringContent(JsonSerializer.Serialize(new { code, name = MachineName() }), Encoding.UTF8, "application/json"), cts.Token);
                var j = JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token));
                if (!res.IsSuccessStatusCode) { lastError = j?["error"]?.ToString() ?? $"It answered {(int)res.StatusCode}"; continue; }
                var m = new Machine(j!["machineId"]!.ToString(), j["name"]!.ToString(), t, j["token"]!.ToString(), j["os"]?.ToString() ?? "", DateTime.UtcNow);
                lock (Gate) { machines.RemoveAll(x => x.Id == m.Id); machines.Add(m); Save(MachinesFile, machines); }
                return m;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { lastError = $"Couldn't reach {t}"; }
        }
        throw new InvalidOperationException(lastError ?? "Pairing didn't work");
    }

    public static async Task<HttpResponseMessage> Send(Machine m, HttpMethod method, string pathAndQuery, HttpContent? body, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, $"http://{m.Address}{pathAndQuery}") { Content = body };
        req.Headers.Add(Header, m.Token);
        return await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <summary>Is a paired computer reachable? Returns its check (memory, disk…) or null.</summary>
    public static async Task<JsonNode?> Check(Machine m)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            using var res = await Send(m, HttpMethod.Get, "/api/check", null, cts.Token);
            return res.IsSuccessStatusCode ? JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token)) : null;
        }
        catch { return null; }
    }

    /// <summary>Forwards an app request to a paired computer's host unchanged.</summary>
    public static async Task Proxy(HttpContext ctx, Machine m, string rest)
    {
        HttpContent? body = null;
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            var ms = new MemoryStream(); await ctx.Request.Body.CopyToAsync(ms); ms.Position = 0;
            body = new StreamContent(ms);
            if (ctx.Request.ContentType is { } ctype) body.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(ctype);
        }
        try
        {
            using var res = await Send(m, new HttpMethod(ctx.Request.Method), "/api/" + rest + ctx.Request.QueryString, body, ctx.RequestAborted);
            ctx.Response.StatusCode = (int)res.StatusCode;
            if (res.Content.Headers.ContentType is { } ct) ctx.Response.ContentType = ct.ToString();
            await res.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            ctx.Response.StatusCode = 502;
            await ctx.Response.WriteAsJsonAsync(new { error = $"{m.Name} isn't reachable right now" });
        }
    }
}
