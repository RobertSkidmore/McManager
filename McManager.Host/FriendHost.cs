using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McManager.Host;

/// <summary>
/// Friends ask for a server on this machine; the owner approves. Two halves, like Remote.cs:
///  • This machine as the host: the owner turns "Host for friends" on, sets limits and shares a host link
///    (mcmanager://host/KEY@ADDRESSES:PORT). A friend's McManager sends a request with the key; nothing is
///    made until the owner approves. On approval the server is made with the friend as owner, and the friend's
///    computer gets a token that only reaches the servers made for it (Remote.Client.Servers).
///  • This machine as the friend: it reads a host link, sends the request, and checks back. Once approved it
///    keeps the host as a Friend machine (Remote.Machine.Friend) so the server shows up like any other.
/// The key only lets someone ask; it never gives access. Making a new link stops the old one.
/// </summary>
public static class FriendHost
{
    public static readonly string[] Sizes = ["few", "some", "lots"]; // 4, 6, 10 GB (Jobs.StartCreate)
    public static int SizeMb(string size) => size switch { "lots" => 10240, "some" => 6144, _ => 4096 };

    static readonly object Gate = new();
    static string SettingsFile => Path.Combine(Paths.Data, "friend-host.json");
    static string RequestsFile => Path.Combine(Paths.Data, "friend-requests.json");
    static string SentFile => Path.Combine(Paths.Data, "friend-requests-sent.json");

    // ================================================================ this machine hosts for friends

    public class Settings
    {
        public bool Enabled { get; set; }
        public string MaxSize { get; set; } = "some";
        public int PerFriend { get; set; } = 1;
        public int ReserveMb { get; set; } = 12288;   // kept for the owner's own servers
        public string? Key { get; set; }              // in the host link; only lets people ask
        public string? Name { get; set; }             // what friends see, like "Jordan's PC" (set by the app)
    }

    public class Request
    {
        public string Id { get; set; } = "";
        public string SecretHash { get; set; } = "";     // the asker's proof for checking back or cancelling
        public string FromId { get; set; } = "";         // their computer's machine id
        public string FromName { get; set; } = "";       // their computer's name
        public string OwnerName { get; set; } = "";      // their Minecraft name
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "grass";
        public string Size { get; set; } = "few";
        public string? Minecraft { get; set; }
        public string? Message { get; set; }
        public DateTime Created { get; set; } = DateTime.UtcNow;
        public string State { get; set; } = "waiting";   // waiting | approved | declined | cancelled
        public string? Reason { get; set; }              // why it was declined
        public string? ServerId { get; set; }
        public string? JobId { get; set; }
        public string? Token { get; set; }               // handed over once, then forgotten
        public DateTime? Decided { get; set; }
    }

    static Settings settings = LoadSettings();
    static List<Request> requests = Remote.Load<Request>(RequestsFile);

    static Settings LoadSettings()
    {
        try { return File.Exists(SettingsFile) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile), Net.JsonOpts) ?? new() : new(); }
        catch { return new(); }
    }
    static void SaveSettings()
    {
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(settings, Net.JsonOpts));
        if (!Paths.IsWindows) try { File.SetUnixFileMode(SettingsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }
    static void SaveRequests() => Remote.Save(RequestsFile, requests);

    static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    static bool KeyOk(string? key) { lock (Gate) return settings.Enabled && settings.Key != null && key != null && Remote.Same(key.Trim(), settings.Key); }

    public static string Link()
    {
        var addrs = Remote.LanAddresses().Select(a => a.ToString()).Distinct().ToList();
        var anywhere = FriendLink.Address is { } pub ? $"/{pub}/{FriendLink.Fingerprint()}" : "";
        return $"mcmanager://host/{settings.Key}@{string.Join(',', addrs)}:{Remote.Port}{anywhere}";
    }

    /// <summary>On start: keep the public address up while hosting is on or friends' servers live here.</summary>
    public static void Startup()
    {
        if (settings.Enabled || ServerManager.List.Any(s => s.Info.HostedFor != null)) _ = FriendLink.Ensure();
    }

    /// <summary>Memory the friends' servers here use now (servers made from approved requests that still exist).</summary>
    static long FriendsMb() => ServerManager.List.Where(s => s.Info.HostedFor != null).Sum(s => (long)s.Info.MemoryMb);
    static long MeMb() => ServerManager.List.Where(s => s.Info.HostedFor == null).Sum(s => (long)s.Info.MemoryMb);
    static long RoomMb() => Math.Max(0, SystemCheck.TotalMemoryMb() - settings.ReserveMb - FriendsMb());

    /// <summary>For the owner's app: switch, limits, link, memory, and every request.</summary>
    public static object Overview()
    {
        lock (Gate)
        {
            return new
            {
                settings.Enabled, settings.MaxSize, settings.PerFriend, settings.ReserveMb, name = Shown(),
                link = settings.Enabled && settings.Key != null ? Link() : null,
                @public = FriendLink.Status(),
                memory = new { totalMb = SystemCheck.TotalMemoryMb(), mineMb = MeMb(), friendsMb = FriendsMb(), roomMb = RoomMb() },
                requests = requests.Where(r => r.State == "waiting" || (r.Decided ?? r.Created) > DateTime.UtcNow.AddDays(-14))
                    .OrderByDescending(r => r.Created)
                    .Select(r => new { r.Id, r.FromName, r.OwnerName, r.Name, r.Icon, r.Size, sizeMb = SizeMb(r.Size), r.Minecraft, r.Message, r.Created, r.State, r.Reason, r.ServerId, r.JobId, r.Decided }),
                friends = ServerManager.List.Where(s => s.Info.HostedFor != null)
                    .Select(s => new { s.Info.Id, s.Info.Name, s.Info.Icon, s.Info.OwnerName, s.Info.HostedForName, s.Info.MemoryMb }),
            };
        }
    }

    public record SettingsEdit(bool? Enabled, string? MaxSize, int? PerFriend, int? ReserveMb, string? Name = null);
    static string Shown() => settings.Name ?? Remote.MachineName();

    public static IResult Update(SettingsEdit e)
    {
        lock (Gate)
        {
            if (e.MaxSize is { } m) { if (!Sizes.Contains(m)) return Results.BadRequest(new { error = "Unknown size" }); settings.MaxSize = m; }
            if (e.PerFriend is { } p) { if (p is < 1 or > 5) return Results.BadRequest(new { error = "Servers per friend must be 1 to 5" }); settings.PerFriend = p; }
            if (e.ReserveMb is { } r) { if (r < 0 || r > SystemCheck.TotalMemoryMb()) return Results.BadRequest(new { error = "This PC doesn't have that much memory" }); settings.ReserveMb = r; }
            if (Clip(e.Name, 40) is { } n) settings.Name = n;
            if (e.Enabled is { } on)
            {
                settings.Enabled = on;
                if (on && settings.Key == null) settings.Key = NewKey();
                if (on) _ = FriendLink.Ensure();
                else if (!ServerManager.List.Any(s => s.Info.HostedFor != null)) _ = FriendLink.Remove();
            }
            SaveSettings();
        }
        return Results.Ok(Overview());
    }

    public static object NewLink() { lock (Gate) { settings.Key = NewKey(); SaveSettings(); } return Overview(); }

    // ---- what a friend's computer may call (remote port, no token, but the key)

    public record InfoAsk(string? Key);
    public static IResult Info(InfoAsk a)
    {
        if (!KeyOk(a.Key)) return Results.Json(new { error = "That host link isn't working any more. Ask for a new one" }, statusCode: 403);
        lock (Gate)
        {
            var room = RoomMb();
            return Results.Ok(new
            {
                machineId = Remote.MachineId(), name = Shown(),
                maxSize = settings.MaxSize, perFriend = settings.PerFriend,
                sizes = Sizes.Select(s => new { id = s, mb = SizeMb(s), allowed = Array.IndexOf(Sizes, s) <= Array.IndexOf(Sizes, settings.MaxSize), fits = SizeMb(s) <= room }),
            });
        }
    }

    public record Ask(string? Key, string? FromId, string? FromName, string? OwnerName, string? Name, string? Icon, string? Size, string? Minecraft, string? Message);

    public static IResult Receive(Ask a)
    {
        if (!KeyOk(a.Key)) return Results.Json(new { error = "That host link isn't working any more. Ask for a new one" }, statusCode: 403);
        var name = (a.Name ?? "").Trim();
        if (name.Length is < 3 or > 32) return Results.BadRequest(new { error = "Name must be 3 to 32 characters" });
        if (!Regex.IsMatch(a.OwnerName ?? "", "^[A-Za-z0-9_]{3,16}$")) return Results.BadRequest(new { error = "That isn't a Minecraft name" });
        if (string.IsNullOrWhiteSpace(a.FromId) || a.FromId.Length > 40) return Results.BadRequest(new { error = "Missing computer id" });
        var size = Sizes.Contains(a.Size) ? a.Size! : "few";
        lock (Gate)
        {
            if (Array.IndexOf(Sizes, size) > Array.IndexOf(Sizes, settings.MaxSize)) return Results.BadRequest(new { error = "That size is bigger than this computer allows" });
            if (requests.Count(r => r.FromId == a.FromId && r.State == "waiting") >= 3) return Results.Json(new { error = "You already have requests waiting" }, statusCode: 429);
            if (requests.Count(r => r.State == "waiting") >= 20) return Results.Json(new { error = "Too many requests are waiting. Try again later" }, statusCode: 429);
            if (ServerManager.List.Count(s => s.Info.HostedFor == a.FromId) >= settings.PerFriend)
                return Results.Json(new { error = settings.PerFriend == 1 ? "You already have a server here" : $"You already have {settings.PerFriend} servers here" }, statusCode: 409);
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            var r = new Request
            {
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), SecretHash = Remote.Hash(secret),
                FromId = a.FromId.Trim(), FromName = Clip(a.FromName, 40) ?? "A friend's computer", OwnerName = a.OwnerName!.Trim(),
                Name = name, Icon = Regex.IsMatch(a.Icon ?? "", "^[a-z_-]{1,24}$") ? a.Icon! : "grass", Size = size,
                Minecraft = Regex.IsMatch(a.Minecraft ?? "", @"^[0-9a-z.\-]{1,20}$") ? a.Minecraft : null,
                Message = Clip(a.Message, 300),
            };
            requests.Add(r);
            SaveRequests();
            return Results.Ok(new { id = r.Id, secret, hostId = Remote.MachineId(), hostName = Shown() });
        }
    }

    static string? Clip(string? s, int n) { s = s?.Trim(); return string.IsNullOrEmpty(s) ? null : s.Length > n ? s[..n] : s; }

    static Request? Mine(string id, string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return null;
        var h = Remote.Hash(secret);
        return requests.FirstOrDefault(r => r.Id == id && Remote.Same(r.SecretHash, h));
    }

    /// <summary>The asker checks back. Once approved, the token comes with it until they say they have it.</summary>
    public static IResult Check(string id, string? secret)
    {
        lock (Gate)
        {
            if (Mine(id, secret) is not { } r) return Results.NotFound(new { error = "That request isn't here any more" });
            var ready = r.ServerId != null && ServerManager.Get(r.ServerId)?.Info.Ready == true;
            return Results.Ok(new { r.State, r.Reason, r.ServerId, r.Size, ready, token = r.State == "approved" ? r.Token : null });
        }
    }

    public static IResult Collected(string id, string? secret)
    {
        lock (Gate)
        {
            if (Mine(id, secret) is not { } r) return Results.NotFound();
            r.Token = null; SaveRequests();
            return Results.Ok();
        }
    }

    public static IResult Withdraw(string id, string? secret)
    {
        lock (Gate)
        {
            if (Mine(id, secret) is not { } r) return Results.NotFound();
            if (r.State == "waiting") { r.State = "cancelled"; r.Decided = DateTime.UtcNow; SaveRequests(); }
            return Results.Ok();
        }
    }

    // ---- the owner decides

    public record Decision(string? Size, string? Reason);

    public static IResult Approve(string id, Decision d)
    {
        Request r;
        lock (Gate)
        {
            if (requests.FirstOrDefault(x => x.Id == id) is not { } found) return Results.NotFound();
            if (found.State != "waiting") return Results.Conflict(new { error = "This request was already answered" });
            r = found;
            if (d.Size is { } sz && Sizes.Contains(sz)) r.Size = sz;
            if (SizeMb(r.Size) > RoomMb() + 0) { /* the owner chose; they saw the memory bar */ }
            var job = Jobs.StartCreate(new CreateRequest(r.Name, r.Icon, r.Size, r.OwnerName, SkipConnect: Playit.Secret == null, Minecraft: r.Minecraft));
            var s = ServerManager.Get(job.ServerId)!;
            s.Info.HostedFor = r.FromId; s.Info.HostedForName = r.FromName;
            ServerManager.Save(s);
            var theirs = ServerManager.List.Where(x => x.Info.HostedFor == r.FromId).Select(x => x.Info.Id).ToList();
            r.Token = Remote.GrantServers("f-" + r.FromId, r.FromName, theirs);
            // Any older request of theirs still holding a token: that token no longer works.
            foreach (var o in requests.Where(x => x.FromId == r.FromId && x != r)) o.Token = null;
            r.State = "approved"; r.ServerId = s.Info.Id; r.JobId = job.Id; r.Decided = DateTime.UtcNow;
            SaveRequests();
        }
        return Results.Ok(Overview());
    }

    public static IResult Decline(string id, Decision d)
    {
        lock (Gate)
        {
            if (requests.FirstOrDefault(x => x.Id == id) is not { } r) return Results.NotFound();
            if (r.State != "waiting") return Results.Conflict(new { error = "This request was already answered" });
            r.State = "declined"; r.Reason = Clip(d.Reason, 200); r.Decided = DateTime.UtcNow;
            SaveRequests();
        }
        return Results.Ok(Overview());
    }

    public static bool HasWaiting() { lock (Gate) return requests.Any(r => r.State == "waiting"); }

    // ---- what a friend may do with a server here (remote port, friend token)

    static readonly Regex ServerPath = new(@"^/api/servers/(?<id>[A-Za-z0-9_-]+)(?<rest>/.*)?$");
    static readonly Regex SafeJvm = new(@"^\s*(-Xm[sx]\d{1,6}[MmGg]\s*)*$");

    /// <summary>Null = allowed. Otherwise the reason it isn't. Friends get their own servers and nothing else
    /// on this machine: no new servers, no pairing, no files or settings that could run programs here.</summary>
    public static async Task<string?> Guard(HttpContext ctx, Remote.Client c)
    {
        var path = ctx.Request.Path.Value ?? ""; var method = ctx.Request.Method;
        if (path is "/api/health" or "/api/check" or "/api/versions") return null;
        if (path == "/api/servers" && method == "GET") return null; // filtered in Program.cs
        if (path.StartsWith("/api/jobs/"))
        {
            var jid = path.Split('/')[3];
            return Jobs.Get(jid) is { } j && c.Servers!.Contains(j.ServerId) && (method == "GET" || path.EndsWith("/lan-only")) ? null : "Not yours";
        }
        var m = ServerPath.Match(path);
        if (!m.Success || !c.Servers!.Contains(m.Groups["id"].Value)) return "That server isn't one of yours on this computer";
        var rest = m.Groups["rest"].Value;
        if (rest == "/files/upload") return "Uploading files isn't allowed on a friend's computer. Add mods from the Mods tab";
        if (rest == "/public" && Playit.Secret == null) return "Ask the owner of this computer to set up public addresses first";
        if (rest.StartsWith("/agent/"))
        {
            var a = rest[7..];
            if (a.StartsWith("host/")) return "Not allowed";
            if (a is "files/write" or "files/rename" or "files/mkdir" or "files/trash/restore")
                return "Changing files isn't allowed on a friend's computer";
            if (a == "settings" && method == "PUT")
            {
                ctx.Request.EnableBuffering();
                try
                {
                    var j = await JsonNode.ParseAsync(ctx.Request.Body);
                    ctx.Request.Body.Position = 0;
                    var jvm = j?["testJvmArgs"]?.GetValue<string>() ?? j?["TestJvmArgs"]?.GetValue<string>() ?? "";
                    if (!SafeJvm.IsMatch(jvm)) return "Only memory settings are allowed for test runs here";
                }
                catch { return "Couldn't read those settings"; }
            }
        }
        if (rest == "" && method == "PUT")
        {
            ctx.Request.EnableBuffering();
            try
            {
                var j = await JsonNode.ParseAsync(ctx.Request.Body);
                ctx.Request.Body.Position = 0;
                if (j?["memoryMb"] is { } mm && ServerManager.Get(m.Groups["id"].Value) is { } s)
                {
                    var allowed = Math.Max(s.Info.MemoryMb, requests.Where(r => r.ServerId == s.Info.Id).Select(r => SizeMb(r.Size)).DefaultIfEmpty(0).Max());
                    if (mm.GetValue<int>() > allowed) return $"This server can use up to {allowed / 1024} GB here. Ask the owner for more";
                }
            }
            catch { return "Couldn't read that change"; }
        }
        return null;
    }

    // ================================================================ this machine asks a friend

    public class Sent
    {
        public string Id { get; set; } = "";
        public string Secret { get; set; } = "";
        public string HostAddress { get; set; } = "";
        public string HostId { get; set; } = "";
        public string HostName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Icon { get; set; } = "grass";
        public string Size { get; set; } = "few";
        public string State { get; set; } = "waiting"; // waiting | approved | declined | gone
        public string? Reason { get; set; }
        public string? ServerId { get; set; }
        public bool Ready { get; set; }
        public DateTime Created { get; set; } = DateTime.UtcNow;
        public DateTime? Checked { get; set; }
        public bool Unreachable { get; set; }
        public string? Public { get; set; }   // public address and certificate pin (from the host link)
        public string? Pin { get; set; }
        public bool ViaPublic { get; set; }   // which way worked last
    }

    static Route RouteOf(Sent s) => s.ViaPublic && s.Public != null && s.Pin != null ? new Route(s.Public, true, s.Pin) : new Route(s.HostAddress, false, null);

    /// <summary>Sends to the friend's computer the way that worked last; if it can't connect, tries the other way.</summary>
    static async Task<HttpResponseMessage> Call(Sent s, HttpMethod method, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            var r = RouteOf(s);
            try
            {
                using var req = new HttpRequestMessage(method, r.Url(path));
                req.Headers.Add(Remote.Header + "-Request", s.Secret);
                return await r.Client.SendAsync(req);
            }
            catch (Exception e) when ((e is HttpRequestException or TaskCanceledException) && attempt == 0 && s.Public != null && s.Pin != null && s.HostAddress != "")
            { s.ViaPublic = !s.ViaPublic; }
        }
    }

    static List<Sent> sent = Remote.Load<Sent>(SentFile);
    static void SaveSent() => Remote.Save(SentFile, sent);
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>Home-network/Tailscale addresses (plain, fast) and the public address with its certificate pin.</summary>
    public record Parsed(string Key, List<string> Targets, string? Public, string? Pin);

    /// <summary>mcmanager://host/KEY@ADDR1,ADDR2:PORT[/PUBLIC:PORT/PIN] (also without the scheme, inside a web
    /// link, or with spaces around).</summary>
    public static Parsed ParseLink(string? link)
    {
        var t = Uri.UnescapeDataString((link ?? "").Trim());
        var mm = Regex.Match(t, @"(?<key>[0-9a-f]{16,64})@(?<addrs>[0-9A-Za-z.,\-]+)(?::(?<port>\d{2,5}))?(?:/(?<pub>[0-9A-Za-z.\-]+:\d{2,5})/(?<pin>[0-9a-f]{32}))?");
        if (!mm.Success) throw new ArgumentException("That doesn't look like a host link. It starts with mcmanager://host/");
        var port = mm.Groups["port"].Success ? mm.Groups["port"].Value : Remote.Port.ToString();
        var targets = mm.Groups["addrs"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => $"{a}:{port}").ToList();
        return new(mm.Groups["key"].Value, targets, mm.Groups["pub"].Success ? mm.Groups["pub"].Value : null, mm.Groups["pin"].Success ? mm.Groups["pin"].Value : null);
    }

    /// <summary>One way to the friend's computer: plain on the home network/Tailscale, or encrypted and pinned from anywhere.</summary>
    public record Route(string Address, bool Public, string? Pin)
    {
        public string Url(string path) => Public ? $"https://{Address}{path}" : $"http://{Address}{path}";
        public HttpClient Client => Public ? FriendLink.Client(Pin!, TimeSpan.FromSeconds(15)) : Http;
    }

    /// <summary>Tries every way at once; the home network wins when it answers, else the public address.</summary>
    static async Task<Route> Pick(Parsed p)
    {
        async Task<Route?> Try(Route r, int ms)
        {
            try { using var cts = new CancellationTokenSource(ms); using var res = await r.Client.GetAsync(r.Url("/api/health"), cts.Token); return res.IsSuccessStatusCode ? r : null; }
            catch { return null; }
        }
        var near = p.Targets.Select(t => Try(new Route(t, false, null), 2500)).ToList();
        var far = p.Public != null && p.Pin != null ? Try(new Route(p.Public, true, p.Pin), 12000) : Task.FromResult<Route?>(null);
        foreach (var r in await Task.WhenAll(near)) if (r != null) return r;
        return await far ?? throw new InvalidOperationException(p.Public != null
            ? "Couldn't reach your friend's computer. Check it's on and McManager is running there"
            : "Couldn't reach your friend's computer. Ask them for a new link (theirs only works on the same network or Tailscale)");
    }

    static async Task<(Route Route, JsonNode Body)> First(Parsed p, string path, object body)
    {
        var r = await Pick(p);
        try
        {
            using var res = await r.Client.PostAsJsonAsync(r.Url(path), body);
            var j = JsonNode.Parse(await res.Content.ReadAsStringAsync());
            if (!res.IsSuccessStatusCode) throw new InvalidOperationException(j?["error"]?.ToString() ?? $"It answered {(int)res.StatusCode}");
            return (r, j!);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new InvalidOperationException("Lost the connection to your friend's computer. Try again"); }
    }

    public record LinkAsk(string? Link);
    public static async Task<IResult> Look(LinkAsk a)
    {
        try
        {
            var p = ParseLink(a.Link);
            var (r, j) = await First(p, "/api/friend-host/info", new { key = p.Key });
            j["address"] = r.Address; j["fromAnywhere"] = p.Public != null; j["viaPublic"] = r.Public;
            return Results.Ok(j);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { error = e.Message }); }
    }

    public record SendAsk(string? Link, string? OwnerName, string? Name, string? Icon, string? Size, string? Minecraft, string? Message);
    public static async Task<IResult> Send(SendAsk a)
    {
        try
        {
            var p = ParseLink(a.Link);
            var (r, j) = await First(p, "/api/friend-host/request", new
            {
                key = p.Key, fromId = Remote.MachineId(), fromName = Remote.MachineName(),
                ownerName = a.OwnerName, name = a.Name, icon = a.Icon, size = a.Size, minecraft = a.Minecraft, message = a.Message,
            });
            var s = new Sent
            {
                Id = j["id"]!.ToString(), Secret = j["secret"]!.ToString(), HostAddress = r.Public ? p.Targets.FirstOrDefault() ?? "" : r.Address,
                Public = p.Public, Pin = p.Pin, ViaPublic = r.Public, HostId = j["hostId"]!.ToString(),
                HostName = j["hostName"]?.ToString() ?? "A friend's computer", Name = (a.Name ?? "").Trim(), Icon = a.Icon ?? "grass", Size = a.Size ?? "few",
            };
            lock (Gate) { sent.Add(s); SaveSent(); }
            return Results.Ok(View(s));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { error = e.Message }); }
    }

    static object View(Sent s) => new { s.Id, s.HostName, s.HostId, s.Name, s.Icon, s.Size, s.State, s.Reason, s.ServerId, s.Ready, s.Created, s.Unreachable };

    /// <summary>Requests this machine sent; waiting ones are checked with the friend (at most every 10 s).</summary>
    public static async Task<object> MySent()
    {
        List<Sent> list; lock (Gate) list = sent.ToList();
        await Task.WhenAll(list.Where(s => s.State == "waiting" || (s.State == "approved" && !s.Ready))
            .Where(s => s.Checked == null || DateTime.UtcNow - s.Checked > TimeSpan.FromSeconds(10)).Select(Refresh));
        lock (Gate) { SaveSent(); return sent.Where(s => s.State != "gone").OrderByDescending(s => s.Created).Select(View).ToList(); }
    }

    static async Task Refresh(Sent s)
    {
        s.Checked = DateTime.UtcNow;
        try
        {
            using var res = await Call(s, HttpMethod.Get, $"/api/friend-host/request/{s.Id}");
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) { s.State = "gone"; return; }
            var j = JsonNode.Parse(await res.Content.ReadAsStringAsync());
            s.Unreachable = false;
            s.State = j?["state"]?.ToString() switch { "approved" => "approved", "declined" => "declined", "cancelled" => "gone", _ => "waiting" };
            s.Reason = j?["reason"]?.ToString(); s.Size = j?["size"]?.ToString() ?? s.Size; s.ServerId = j?["serverId"]?.ToString(); s.Ready = j?["ready"]?.GetValue<bool>() == true;
            if (j?["token"]?.ToString() is { Length: > 0 } token)
            {
                Remote.AddPaired(s.HostId, s.HostName, s.HostAddress, token, "", friend: true, pub: s.Public, pin: s.Pin, viaPublic: s.ViaPublic);
                try { using var _ = await Call(s, HttpMethod.Post, $"/api/friend-host/request/{s.Id}/collected"); } catch { }
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { s.Unreachable = true; }
    }

    public static async Task<IResult> CancelSent(string id)
    {
        Sent? s; lock (Gate) s = sent.FirstOrDefault(x => x.Id == id);
        if (s is null) return Results.NotFound();
        if (s.State == "waiting")
        {
            try
            {
                using var _ = await Call(s, HttpMethod.Post, $"/api/friend-host/request/{s.Id}/cancel");
            }
            catch { }
        }
        lock (Gate) { sent.Remove(s); SaveSent(); }
        return Results.Ok();
    }
}
