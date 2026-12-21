using System.Text.Json;
using System.Text.Json.Nodes;
using McManager.Host;

// mcmanager-host: the background service that makes and runs Minecraft servers on this machine.
// Subcommands: (none) run · install · uninstall · token · pair (show a code so another computer can add this one) · help
if (args.Length > 0 && args[0] is "install" or "uninstall" or "token" or "pair" or "help" or "--help" or "-h")
    return args[0] == "pair" ? await Installer.Pair(args) : Installer.Run(args[0]);

var port = int.TryParse(Environment.GetEnvironmentVariable("MCM_PORT"), out var pp) ? pp : 47800;
var token = Paths.Token();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Host.UseWindowsService(o => o.ServiceName = "McManagerHost");
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(120));
// The app on this PC uses 127.0.0.1; paired computers use the network port (their own token, see Remote.cs).
// Players' games fetch server resource packs from the pack port (read-only, see Packs.cs).
// Friends from anywhere come in through the encrypted port, which only playit.gg's tunnel reaches (FriendLink.cs).
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(System.Net.IPAddress.Loopback, port);
    k.Listen(System.Net.IPAddress.Any, Remote.Port);
    k.Listen(System.Net.IPAddress.Any, Packs.Port);
    k.Listen(System.Net.IPAddress.Loopback, FriendLink.Port, l => l.UseHttps(FriendLink.Cert()));
});
builder.Logging.ClearProviders().AddSimpleConsole(o => o.SingleLine = true).AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o => { o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase; });
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
app.UseCors();

// Only the desktop app (which can read the token file on this machine) may control servers.
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "";
    if (ctx.Connection.LocalPort == Packs.Port) { await Packs.Serve(ctx); return; }
    var outside = ctx.Connection.LocalPort == FriendLink.Port;
    if (ctx.Connection.LocalPort == Remote.Port || outside)
    {
        // From another computer: only pairing (and friends asking for a server) without a token; with a paired
        // token, servers but not pairing or machines. A friend's token only reaches the servers made for them.
        // From the internet (outside): only friends asking and friends' own servers; never pairing or full control.
        var free = path is "/api/health" || (path == "/api/pair/claim" && !outside) || path.StartsWith("/api/friend-host/");
        var blocked = path.StartsWith("/api/pair/") && !free || path.StartsWith("/api/machines") || path.StartsWith("/api/asking");
        var who = free ? null : Remote.Who(ctx.Request.Headers[Remote.Header]);
        if (blocked || (!free && who is null) || (outside && who != null && who.Servers == null))
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsJsonAsync(new { error = outside && who != null ? "Use your home network or Tailscale for this computer" : "This computer isn't paired" });
            return;
        }
        if (outside && path == "/api/health") { await ctx.Response.WriteAsJsonAsync(new { ok = true }); return; } // no folder names to the internet
        if (who?.Servers != null)
        {
            var why = path.StartsWith("/api/hosting") ? "Not allowed" : await FriendHost.Guard(ctx, who);
            if (why != null) { ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new { error = why }); return; }
            ctx.Items["friend"] = who;
        }
        await next();
        return;
    }
    if (path.StartsWith("/api/") && path != "/api/health" && ctx.Request.Method != "OPTIONS" && ctx.Request.Headers["X-McManager-Token"] != token)
    {
        ctx.Response.StatusCode = 401;
        await ctx.Response.WriteAsJsonAsync(new { error = "Missing or wrong token" });
        return;
    }
    await next();
});

ServerManager.Load();
Agents.StartAll();
foreach (var s in ServerManager.List.Where(s => s.Info.Ready)) try { Playit.StartFor(s); } catch { }
FriendHost.Startup();
// The PC's network address can change between restarts: re-point servers that offer a resource pack.
_ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(30)); foreach (var s in ServerManager.List.Where(s => s.Info.Ready).ToList()) await Packs.Refresh(s, CancellationToken.None); });
app.Lifetime.ApplicationStopping.Register(() =>
{
    Task.WhenAll(Agents.StopAll(), ServerManager.StopAll()).Wait(TimeSpan.FromSeconds(110));
    Playit.StopDaemon();
});

app.MapGet("/api/health", () => new { ok = true, version = "1.0.0", data = Paths.Data });
app.MapGet("/api/check", () => SystemCheck.Run());

// ---- pairing: this PC runs servers for another computer
app.MapPost("/api/pair/open", () => Remote.Open());
app.MapGet("/api/pair/status", () => Remote.Status());
app.MapPost("/api/pair/grant", (PairClaim c) => Results.Ok(Remote.Grant(c.Name)));
app.MapPost("/api/pair/close", () => { Remote.Close(); return Results.Ok(); });
app.MapPost("/api/pair/claim", (PairClaim c) => Remote.Claim(c.Code, c.Name));
app.MapDelete("/api/pair/clients/{id}", (string id) => Remote.Unpair(id) ? Results.Ok() : Results.NotFound());

// ---- friends ask for a server here (Machine settings → Host for friends); the owner approves
app.MapGet("/api/hosting", () => FriendHost.Overview());
app.MapPut("/api/hosting", (FriendHost.SettingsEdit e) => FriendHost.Update(e));
app.MapPost("/api/hosting/link", () => FriendHost.NewLink());
app.MapPost("/api/hosting/public", () => FriendLink.Setup());
app.MapPost("/api/hosting/requests/{id}/approve", (string id, FriendHost.Decision d) => FriendHost.Approve(id, d));
app.MapPost("/api/hosting/requests/{id}/decline", (string id, FriendHost.Decision d) => FriendHost.Decline(id, d));
// what a friend's computer calls (remote port, with the key from the host link or the request's own secret)
const string AskHeader = Remote.Header + "-Request";
app.MapPost("/api/friend-host/info", (FriendHost.InfoAsk a) => FriendHost.Info(a));
app.MapPost("/api/friend-host/request", (FriendHost.Ask a) => FriendHost.Receive(a));
app.MapGet("/api/friend-host/request/{id}", (HttpContext c, string id) => FriendHost.Check(id, c.Request.Headers[AskHeader]));
app.MapPost("/api/friend-host/request/{id}/collected", (HttpContext c, string id) => FriendHost.Collected(id, c.Request.Headers[AskHeader]));
app.MapPost("/api/friend-host/request/{id}/cancel", (HttpContext c, string id) => FriendHost.Withdraw(id, c.Request.Headers[AskHeader]));
// this PC asking a friend for a server
app.MapGet("/api/asking", async () => await FriendHost.MySent());
app.MapPost("/api/asking/look", (FriendHost.LinkAsk a) => FriendHost.Look(a));
app.MapPost("/api/asking", (FriendHost.SendAsk a) => FriendHost.Send(a));
app.MapDelete("/api/asking/{id}", (string id) => FriendHost.CancelSent(id));

// ---- other computers this PC manages
app.MapGet("/api/machines", async () =>
{
    var list = Remote.All();
    var checks = await Task.WhenAll(list.Select(Remote.Check));
    return list.Select((m, i) => new { m.Id, m.Name, m.Address, m.Os, m.Paired, m.Friend, online = checks[i] != null, check = checks[i] });
});
app.MapPost("/api/machines/ssh-install", (SshInstall.Request r) =>
{
    try { return Results.Ok(Ssh(SshInstall.Start(r))); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
});
app.MapGet("/api/machines/ssh-install/{id}", (string id) => SshInstall.Get(id) is { } j ? Results.Ok(Ssh(j)) : Results.NotFound());
static object Ssh(SshInstall.Job j) => new { j.Id, j.Host, j.Finished, j.Error, j.Help, j.Warning, j.MachineId, j.Name, j.Os,
    steps = j.Steps.Select(s => new { s.Id, s.Label, s.State, s.Detail }) };
app.MapPost("/api/machines/pair", async (PairRequest r) =>
{
    try { var m = await Remote.Pair(r.Code, r.Address); return Results.Ok(new { m.Id, m.Name, m.Address, m.Os }); }
    catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return Results.BadRequest(new { error = e.Message }); }
});
app.MapDelete("/api/machines/{mid}", (string mid) => Remote.Forget(mid) ? Results.Ok() : Results.NotFound());
app.Map("/api/machines/{mid}/{**rest}", async (HttpContext ctx, string mid, string rest) =>
{
    if (Remote.Get(mid) is not { } m) { ctx.Response.StatusCode = 404; await ctx.Response.WriteAsJsonAsync(new { error = "No such computer" }); return; }
    await Remote.Proxy(ctx, m, rest);
});

app.MapPost("/api/servers", (CreateRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length is < 3 or > 32) return Results.BadRequest(new { error = "Name must be 3 to 32 characters" });
    if (!System.Text.RegularExpressions.Regex.IsMatch(req.OwnerName ?? "", "^[A-Za-z0-9_]{3,16}$")) return Results.BadRequest(new { error = "That isn't a Minecraft name" });
    var job = Jobs.StartCreate(req);
    return Results.Ok(new { serverId = job.ServerId, jobId = job.Id });
});

app.MapGet("/api/versions", async () => (await Downloads.Releases(CancellationToken.None)).Take(25));

app.MapGet("/api/import/scan", (string path) => Import.Scan(path));
app.MapPost("/api/servers/import", (ImportRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Trim().Length is < 3 or > 32) return Results.BadRequest(new { error = "Name must be 3 to 32 characters" });
    if (!System.Text.RegularExpressions.Regex.IsMatch(req.OwnerName ?? "", "^[A-Za-z0-9_]{3,16}$")) return Results.BadRequest(new { error = "That isn't a Minecraft name" });
    try { var job = Import.Start(req); return Results.Ok(new { serverId = job.ServerId, jobId = job.Id }); }
    catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
});

app.MapPost("/api/servers/{id}/public", (string id) =>
    ServerManager.Get(id) is { } s && s.Info.Ready ? Results.Ok(new { jobId = Jobs.StartPublic(s).Id }) : Results.NotFound());

// "Servers you play on": is a friend's server up, and who's on it (Minecraft's own server list ping).
app.MapGet("/api/ping", async (string address) =>
{
    try { return Results.Ok(await Ping.Run(address, CancellationToken.None)); }
    catch (Exception e) { return Results.Ok(new { online = false, error = e.Message }); }
});

// Server resource pack: the app sends the file (base64); the agent adds it to the combined pack.
app.MapPost("/api/servers/{id}/resource-pack", async (string id, JsonObject body) =>
{
    if (ServerManager.Get(id) is not { } s || !Agents.Has(id)) return Results.NotFound();
    var name = Path.GetFileName(body["name"]?.GetValue<string>() ?? "");
    byte[] data;
    try { data = Convert.FromBase64String(body["data"]?.GetValue<string>() ?? ""); } catch { return Results.BadRequest(new { error = "That file didn't arrive whole. Try again" }); }
    if (data.Length == 0) return Results.BadRequest(new { error = "That file is empty" });
    try { return Results.Ok(await Packs.Upload(s, name, data, CancellationToken.None)); }
    catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return Results.BadRequest(new { error = e.Message }); }
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(400_000_000));

// Files tab: the app's bridge only carries text, so uploads and downloads travel as base64.
app.MapPost("/api/servers/{id}/files/upload", async (string id, JsonObject body) =>
{
    if (ServerManager.Get(id) is null || !Agents.Has(id)) return Results.NotFound();
    var dir = body["dir"]?.GetValue<string>() ?? ""; var name = Path.GetFileName(body["name"]?.GetValue<string>() ?? "");
    byte[] data;
    try { data = Convert.FromBase64String(body["data"]?.GetValue<string>() ?? ""); } catch { return Results.BadRequest(new { error = "That file didn't arrive whole. Try again" }); }
    using var res = await Agents.Send(id, HttpMethod.Post, $"/api/files/upload?dir={Uri.EscapeDataString(dir)}&name={Uri.EscapeDataString(name)}", new ByteArrayContent(data));
    var text = await res.Content.ReadAsStringAsync();
    return res.IsSuccessStatusCode ? Results.Content(text, "application/json") : Results.Content(text, "application/json", statusCode: (int)res.StatusCode);
}).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(400_000_000));
app.MapGet("/api/servers/{id}/files/fetch", async (string id, string path) =>
{
    if (ServerManager.Get(id) is null || !Agents.Has(id)) return Results.NotFound();
    using var res = await Agents.Send(id, HttpMethod.Get, $"/api/files/download?path={Uri.EscapeDataString(path)}");
    if (!res.IsSuccessStatusCode) return Results.Content(await res.Content.ReadAsStringAsync(), "application/json", statusCode: (int)res.StatusCode);
    if (res.Content.Headers.ContentLength > 200_000_000) return Results.BadRequest(new { error = "That file is too big to download here (over 200 MB)" });
    var bytes = await res.Content.ReadAsByteArrayAsync();
    return Results.Ok(new { name = Path.GetFileName(path), data = Convert.ToBase64String(bytes) });
});

// Bedrock players (Geyser + Floodgate).
app.MapGet("/api/servers/{id}/bedrock", async (string id) =>
    ServerManager.Get(id) is { } s && Agents.Has(id) ? Results.Ok(await Bedrock.Status(s, CancellationToken.None)) : Results.NotFound());
app.MapPost("/api/servers/{id}/bedrock", async (string id, JsonObject body) =>
{
    if (ServerManager.Get(id) is not { } s || !Agents.Has(id)) return Results.NotFound();
    try { return Results.Ok(await Bedrock.Set(s, body["enabled"]?.GetValue<bool>() == true, CancellationToken.None)); }
    catch (Exception e) when (e is InvalidOperationException or HttpRequestException) { return Results.BadRequest(new { error = e.Message }); }
});
app.MapPost("/api/servers/{id}/bedrock/allow", async (string id, JsonObject body) =>
{
    if (ServerManager.Get(id) is not { } s || !Agents.Has(id)) return Results.NotFound();
    var name = body["name"]?.GetValue<string>()?.Trim() ?? "";
    if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9 ]{1,16}$")) return Results.BadRequest(new { error = "That isn't an Xbox gamertag" });
    try { await Bedrock.Allow(s, name.Contains(' ') ? $"\"{name}\"" : name, CancellationToken.None); return Results.Ok(new { name }); }
    catch (InvalidOperationException e) { return Results.BadRequest(new { error = e.Message }); }
});

app.MapGet("/api/jobs/{id}", (string id) => Jobs.Get(id) is { } j ? Results.Ok(j) : Results.NotFound());
app.MapPost("/api/jobs/{id}/lan-only", (string id) => Jobs.ChooseLanOnly(id) ? Results.Ok() : Results.NotFound());

// A finished server is run by its agent; a server still being set up is run by the setup job.
async Task<object> Summary(ServerProcess s)
{
    string state = s.State.ToString().ToLowerInvariant();
    string[] online = s.Online.ToArray();
    JsonNode? st = null;
    if (s.Info.Ready && Agents.Has(s.Info.Id))
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            st = await Agents.Get(s.Info.Id, "/api/status", cts.Token);
            state = (st?["state"]?.ToString() ?? "unknown").ToLowerInvariant();
            online = st?["onlinePlayers"]?.AsArray().Select(x => x!.ToString()).ToArray() ?? [];
        }
        catch { state = "unknown"; }
    }
    return new
    {
        s.Info.Id, s.Info.Name, s.Info.Icon, s.Info.Port, s.Info.MaxPlayers, s.Info.MemoryMb, s.Info.Minecraft, s.Info.Ready, s.Info.Mods,
        s.Info.OwnerName, s.Info.Created, s.Info.HostedForName, hostedForFriend = s.Info.HostedFor != null,
        state, address = s.Info.PublicAddress, lanAddress = $"{Jobs.LanIp()}:{s.Info.Port}", online,
        status = st, // the agent's full status (TPS, memory, uptime, last backup...) for the dashboard
    };
}

app.MapGet("/api/servers", async (HttpContext ctx) =>
{
    var friend = ctx.Items["friend"] as Remote.Client; // a friend's computer sees only its own servers here
    return await Task.WhenAll(ServerManager.List.Where(s => friend is null || friend.Servers!.Contains(s.Info.Id)).Select(Summary));
});
app.MapGet("/api/servers/{id}", async (string id) => ServerManager.Get(id) is { } s ? Results.Ok(await Summary(s)) : Results.NotFound());

// Owner edits from Settings: name, memory (applies at the next start), players at once.
app.MapPut("/api/servers/{id}", async (string id, ServerEdit e) =>
{
    if (ServerManager.Get(id) is not { } s) return Results.NotFound();
    var i = s.Info;
    if (e.Name is { } n)
    {
        n = n.Trim();
        if (n.Length is < 3 or > 32) return Results.BadRequest(new { error = "The name needs 3 to 32 characters" });
        i.Name = n;
    }
    if (e.MemoryMb is { } m)
    {
        var total = SystemCheck.TotalMemoryMb();
        if (m < 1024 || (total > 0 && m > total - 1024)) return Results.BadRequest(new { error = "That much memory isn't available on this PC" });
        i.MemoryMb = m;
    }
    if (e.MaxPlayers is { } mp)
    {
        if (mp is < 1 or > 200) return Results.BadRequest(new { error = "Players at once must be 1 to 200" });
        i.MaxPlayers = mp;
        if (Agents.Has(id)) try { await Agents.Send(id, HttpMethod.Put, "/api/config/properties", System.Net.Http.Json.JsonContent.Create(new { values = new Dictionary<string, string> { ["max-players"] = mp.ToString() } })); } catch { }
    }
    ServerManager.Save(s);
    if (Agents.Has(id)) Agents.Prepare(s); // new Java memory is read by the agent at the next start
    return Results.Ok(await Summary(s));
});

// Delete a server: stop it, then move its files to data/deleted (kept, in case it was a mistake).
app.MapDelete("/api/servers/{id}", async (string id) =>
{
    if (ServerManager.Get(id) is not { } s) return Results.NotFound();
    await Agents.Retire(id);
    try { await s.Stop(TimeSpan.FromSeconds(30)); } catch { }
    ServerManager.Remove(id);
    Remote.DropServer(id);
    var bin = Paths.Dir(Path.Combine(Paths.Data, "deleted"));
    var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    try { Directory.Move(s.Dir, Path.Combine(bin, $"{id}-{stamp}")); } catch (Exception ex) { return Results.Problem($"Stopped, but the files could not be moved: {ex.Message}"); }
    var home = Path.Combine(Paths.Data, "agents", id);
    try { if (Directory.Exists(home)) Directory.Move(home, Path.Combine(bin, $"{id}-{stamp}-agent")); } catch { }
    return Results.Ok();
});

app.MapPost("/api/servers/{id}/{action:regex(^(start|stop|restart)$)}", async (string id, string action) =>
{
    if (ServerManager.Get(id) is not { } s) return Results.NotFound();
    if (!Agents.Has(id)) return Results.Conflict(new { error = "This server is still being set up" });
    try { await Agents.Post(id, $"/api/server/{action}", new { }); }
    catch (Exception e) { return Results.Conflict(new { error = e.Message }); }
    if (action != "stop") Playit.StartFor(s);
    return Results.Ok(await Summary(s));
});

// Everything else about a finished server goes straight to its agent: /api/servers/{id}/agent/<agent route>
app.Map("/api/servers/{id}/agent/{**rest}", async (HttpContext ctx, string id, string rest) =>
{
    if (ServerManager.Get(id) is null || !Agents.Has(id)) { ctx.Response.StatusCode = 404; await ctx.Response.WriteAsJsonAsync(new { error = "No such server" }); return; }
    try { await Agents.Proxy(ctx, id, rest); }
    catch (Exception e) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = 502; await ctx.Response.WriteAsJsonAsync(new { error = e.Message }); }
});

// Console lines for the setup job's first start (before the agent takes over) or from the agent.
app.MapGet("/api/servers/{id}/console", async (string id, int? tail) =>
{
    if (ServerManager.Get(id) is not { } s) return Results.NotFound();
    if (!Agents.Has(id)) return Results.Ok(s.Log.TakeLast(Math.Clamp(tail ?? 200, 1, 2000)));
    var lines = (await Agents.Get(id, "/api/console"))?["lines"]?.AsArray().Select(l => l?["text"]?.ToString() ?? "") ?? [];
    return Results.Ok(lines.TakeLast(Math.Clamp(tail ?? 200, 1, 2000)));
});

app.MapPost("/api/servers/{id}/command", async (string id, JsonObject body) =>
{
    if (!Agents.Has(id)) return Results.Conflict(new { error = "This server is still being set up" });
    return Results.Ok(await Agents.Post(id, "/api/console", new { command = body["command"]?.GetValue<string>() ?? "" }));
});

// Who can join (whitelist). Minecraft looks the name up itself.
app.MapGet("/api/servers/{id}/whitelist", (string id) =>
{
    if (ServerManager.Get(id) is not { } s) return Results.NotFound();
    var f = Path.Combine(s.Dir, "whitelist.json");
    var names = File.Exists(f) ? (JsonNode.Parse(File.ReadAllText(f))?.AsArray().Select(e => e?["name"]?.GetValue<string>()).OfType<string>().ToArray() ?? []) : [];
    return Results.Ok(names);
});
app.MapPost("/api/servers/{id}/whitelist", async (string id, JsonObject body) =>
{
    if (ServerManager.Get(id) is null || !Agents.Has(id)) return Results.NotFound();
    var name = body["name"]?.GetValue<string>() ?? "";
    if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9_]{3,16}$")) return Results.BadRequest(new { error = "That isn't a Minecraft name" });
    JsonNode? r = null;
    try { r = await Agents.Post(id, "/api/console", new { command = $"whitelist add {name}" }); } catch { }
    if (r?["ok"]?.GetValue<bool>() != true)
    {
        // Server is off: write whitelist.json ourselves (Minecraft reads it on start).
        try
        {
            var p = await Net.Json($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(name)}");
            var raw = p["id"]!.GetValue<string>(); var real = p["name"]!.GetValue<string>();
            var uuid = $"{raw[..8]}-{raw[8..12]}-{raw[12..16]}-{raw[16..20]}-{raw[20..]}";
            var file = Path.Combine(ServerManager.Get(id)!.Dir, "whitelist.json");
            var list = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file))?.AsArray() ?? [] : new JsonArray();
            if (!list.Any(x => x?["uuid"]?.GetValue<string>() == uuid)) list.Add(new JsonObject { ["uuid"] = uuid, ["name"] = real });
            File.WriteAllText(file, list.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return Results.Ok(new { name = real });
        }
        catch (HttpRequestException e) when (e.StatusCode is null) { return Results.Json(new { error = "Couldn’t reach Minecraft’s name lookup. Check the internet connection" }, statusCode: 502); }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or InvalidDataException or NullReferenceException) { return Results.BadRequest(new { error = "No Minecraft player has that name" }); }
    }
    var output = r?["output"]?.ToString() ?? "";
    if (output.Contains("does not exist", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "No Minecraft player has that name" });
    return Results.Ok(new { name });
});
app.MapDelete("/api/servers/{id}/whitelist/{name}", async (string id, string name) =>
{
    if (!Agents.Has(id)) return Results.NotFound();
    var r = await Agents.Post(id, "/api/console", new { command = $"whitelist remove {name}" });
    return r?["ok"]?.GetValue<bool>() == true ? Results.Ok() : Results.Conflict(new { error = "Start the server first" });
});

app.Run();
return 0;

record ServerEdit(string? Name, int? MemoryMb, int? MaxPlayers);
record PairClaim(string? Code, string? Name);
record PairRequest(string Code, string? Address);
