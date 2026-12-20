using System.Text.Json;
using System.Threading.Channels;
using McManager.Agent;
using McManager.Shared;

var cfg = AgentConfig.LoadOrCreate();

if (args.Contains("--print-token"))
{
    Console.WriteLine(cfg.Token);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://{cfg.Bind}:{cfg.Port}");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = FileService.MaxUploadBytes + 1024 * 1024);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = Json.Options.PropertyNamingPolicy;
    foreach (var c in Json.Options.Converters) o.SerializerOptions.Converters.Add(c);
});
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(cfg.ProcessMode ? 100 : 15));

builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton<ActivityLog>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<RconClient>();
builder.Services.AddSingleton<ConsoleLog>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ConsoleLog>());
builder.Services.AddSingleton<ServerControl>();
builder.Services.AddSingleton<Notifier>();
builder.Services.AddSingleton<PlayerService>();
builder.Services.AddSingleton<CrashReports>();
builder.Services.AddSingleton<WorldService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorldService>());
builder.Services.AddSingleton<MonitorService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MonitorService>());
builder.Services.AddSingleton<Modrinth>();
builder.Services.AddSingleton<ModService>();
builder.Services.AddSingleton<PackService>();
builder.Services.AddSingleton<BackupService>();
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateService>());
builder.Services.AddSingleton<SchedulerService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<SchedulerService>());
builder.Services.AddSingleton<FileService>();
builder.Services.AddSingleton<McManager.Agent.Lab.JobGate>();
builder.Services.AddSingleton<McManager.Agent.Lab.LabServices>();
builder.Services.AddSingleton<McManager.Agent.Lab.LabService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<McManager.Agent.Lab.LabService>());
builder.Services.AddSingleton<StatusBuilder>();
builder.Services.AddSingleton<MapService>();
builder.Services.AddSingleton<WorldsService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorldsService>());

var app = builder.Build();
if (cfg.ProcessMode)
{
    // Host mode: this agent owns the Java process. Bring it back after a reboot, stop it cleanly on shutdown.
    var control = app.Services.GetRequiredService<ServerControl>();
    app.Lifetime.ApplicationStarted.Register(() => _ = control.BootAsync());
    app.Lifetime.ApplicationStopping.Register(() => control.ShutdownAsync().Wait(TimeSpan.FromSeconds(95)));
    // The McManager host asks each agent to save, stop its server and exit when the PC shuts down.
    app.MapPost("/api/host/shutdown", (IHostApplicationLifetime life) => { life.StopApplication(); return Results.Ok(); });
}
var version = StatusBuilder.Version;

// ---- bearer-token auth for everything under /api (constant-time compare)
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        var expected = "Bearer " + cfg.Token;
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(header), System.Text.Encoding.UTF8.GetBytes(expected)))
        {
            ctx.Response.StatusCode = 401;
            await ctx.Response.WriteAsync("unauthorized");
            return;
        }
    }
    try { await next(); }
    catch (Exception ex) when (!ctx.Response.HasStarted && !ctx.RequestAborted.IsCancellationRequested)
    {
        ctx.Response.StatusCode = ex switch
        {
            FileNotFoundException or DirectoryNotFoundException => 404,
            ArgumentException or InvalidOperationException or IOException => 400,
            RconException => 503,
            _ => 500,
        };
        await ctx.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});

app.MapGet("/", () => Results.Text($"McManager agent {version}. Use the desktop app."));

// Activity for settings changes made from the app.
var activityLog = app.Services.GetRequiredService<ActivityLog>();

// ======================================================================== status / control
app.MapGet("/api/status", (StatusBuilder sb) => sb.Build());

app.MapPost("/api/server/{action}", async (string action, ServerActionRequest? req, ServerControl server, UpdateService updates) =>
{
    if (updates.IsApplying) return Results.BadRequest(new { error = "An update is being applied right now" });
    var countdown = Math.Clamp(req?.CountdownSeconds ?? 0, 0, 600);
    switch (action)
    {
        case "start": await server.StartAsync(); break;
        case "stop": _ = Task.Run(() => server.StopAsync(countdown)); break;
        case "restart": _ = Task.Run(() => server.RestartAsync(countdown)); break;
        default: return Results.NotFound();
    }
    return Results.Ok(new { ok = true });
});

// ======================================================================== live stream (SSE)
// One long-lived response per app window: console lines as they happen, status every 2 s,
// activity entries instantly. The app falls back to polling if this drops.
app.MapGet("/api/stream", async (HttpContext ctx, long? after, ConsoleLog console, StatusBuilder sb, ActivityLog activity, Notifier notifier) =>
{
    ctx.Response.Headers.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    var ct = ctx.RequestAborted;
    var channel = Channel.CreateBounded<ActivityEntry>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
    void OnActivity(ActivityEntry e) => channel.Writer.TryWrite(e);
    activity.Added += OnActivity;
    var notes = Channel.CreateBounded<NotificationDto>(new BoundedChannelOptions(50) { FullMode = BoundedChannelFullMode.DropOldest });
    void OnNote(NotificationDto n) => notes.Writer.TryWrite(n);
    notifier.Added += OnNote;

    async Task Send(StreamEnvelope env)
    {
        await ctx.Response.WriteAsync("data: " + JsonSerializer.Serialize(env, Json.Options) + "\n\n", ct);
        await ctx.Response.Body.FlushAsync(ct);
    }

    try
    {
        var seq = after ?? console.Read(long.MaxValue).Next;
        var lastStatus = DateTime.MinValue;
        var lastPing = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            var page = console.Read(seq, 500);
            if (page.Next < seq) seq = 0; // agent console reset
            if (page.Lines.Count > 0)
            {
                seq = page.Next;
                await Send(new StreamEnvelope { Type = "console", Lines = page.Lines });
            }
            while (channel.Reader.TryRead(out var e)) await Send(new StreamEnvelope { Type = "activity", Activity = e });
            while (notes.Reader.TryRead(out var n)) await Send(new StreamEnvelope { Type = "notification", Notification = n });
            if (DateTime.UtcNow - lastStatus > TimeSpan.FromSeconds(2))
            {
                lastStatus = DateTime.UtcNow;
                await Send(new StreamEnvelope { Type = "status", Status = sb.Build() });
                lastPing = DateTime.UtcNow;
            }
            if (DateTime.UtcNow - lastPing > TimeSpan.FromSeconds(15))
            {
                await ctx.Response.WriteAsync(": ping\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
                lastPing = DateTime.UtcNow;
            }
            await Task.Delay(250, ct);
        }
    }
    catch (OperationCanceledException) { }
    catch (IOException) { }
    finally
    {
        activity.Added -= OnActivity;
        notifier.Added -= OnNote;
    }
});

// ======================================================================== console
app.MapGet("/api/console", (long? after, ConsoleLog console) => console.Read(after ?? 0));
app.MapPost("/api/console", async (CommandRequest req, ConsoleLog console, RconClient rcon) =>
{
    var cmd = req.Command.Trim().TrimStart('/');
    if (cmd.Length == 0) return new CommandResult { Ok = false, Error = "Empty command" };
    console.Add("> " + cmd, "command");
    try
    {
        var output = await rcon.SendAsync(cmd);
        if (output.Length > 0) console.Add(output, "response");
        return new CommandResult { Ok = true, Output = output };
    }
    catch (Exception ex)
    {
        console.Error(ex.Message);
        return new CommandResult { Ok = false, Error = ex.Message };
    }
});

// Root command names for console autocomplete (from the server's own command tree).
List<string>? commandCache = null;
app.MapGet("/api/console/commands", async (RconClient rcon) =>
{
    if (commandCache is { Count: > 0 }) return commandCache;
    var help = await rcon.TrySendAsync("help") ?? "";
    commandCache = System.Text.RegularExpressions.Regex.Matches(help, @"/([a-z0-9_:\-]+)")
        .Select(m => m.Groups[1].Value).Where(c => !c.Contains(':')).Distinct().OrderBy(c => c).ToList();
    return commandCache;
});

// ======================================================================== metrics / activity
app.MapGet("/api/metrics", (int? minutes, MonitorService mon) => mon.History(Math.Clamp(minutes ?? 15, 1, 30 * 24 * 60)));
app.MapGet("/api/map", (int? radius, MapService map) => map.Render(radius ?? 320));
app.MapGet("/api/map/players", async (MapService map, PlayerService players) => await map.PlayersAsync(players.OnlineNames));
app.MapGet("/api/metrics/latest", (MonitorService mon) => mon.Latest);
app.MapGet("/api/activity", (int? max, string? kind, long? before, ActivityLog a) => a.Recent(max ?? 200, kind, before));

// ======================================================================== players
app.MapGet("/api/players", (PlayerService players) => players.Get());
app.MapGet("/api/players/details", (string name, PlayerService players) => players.GetDetailsAsync(name, CancellationToken.None));
app.MapPost("/api/players/action", (PlayerActionRequest req, PlayerService players) => players.ActionAsync(req, CancellationToken.None));

// ======================================================================== world
app.MapGet("/api/world", (WorldService w) => w.GetInfoAsync(CancellationToken.None));
app.MapPost("/api/world/chunky", async (ChunkyRequest req, WorldService w) => Results.Ok(new { output = await w.ChunkyAsync(req, CancellationToken.None) }));
app.MapGet("/api/world/gamerules", (WorldService w) => w.GameRulesAsync(CancellationToken.None));
app.MapPost("/api/world/gamerules", async (GameRuleSet req, WorldService w) => Results.Ok(new { output = await w.SetGameRuleAsync(req, CancellationToken.None) }));

// ======================================================================== worlds (several world folders, one active)
app.MapGet("/api/worlds", (bool? fresh, WorldsService w) => w.Overview(fresh == true));
app.MapGet("/api/worlds/options", (WorldsService w) => w.OptionsAsync(CancellationToken.None));
app.MapPost("/api/worlds/create", (WorldCreateRequest req, WorldsService w) => w.CreateAsync(req, CancellationToken.None));
app.MapPost("/api/worlds/datapack", async (HttpRequest req, string world, string name, WorldsService w) =>
    Results.Ok(new { name = await w.AddDatapackAsync(world, name, req.Body, req.HttpContext.RequestAborted) }));
app.MapPost("/api/worlds/switch", (WorldSwitchRequest req, WorldsService w) => { w.StartSwitch(req); return Results.Accepted(); });
app.MapPost("/api/worlds/import", async (HttpRequest req, string name, string file, WorldsService w) =>
{
    // Worlds are much bigger than ordinary uploads; lift the body limit for this request only.
    var limit = req.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = WorldsService.MaxImportBytes;
    return Results.Ok(await w.ImportAsync(name, file, req.Body, req.HttpContext.RequestAborted));
});
app.MapPost("/api/worlds/delete", (WorldDeleteRequest req, WorldsService w) => { w.Delete(req); return Results.Ok(); });
app.MapGet("/api/worlds/download", async (HttpContext ctx, string name, WorldsService w) =>
{
    var zip = await w.ExportAsync(name, ctx.RequestAborted);
    ctx.Response.OnCompleted(() => { try { File.Delete(zip); } catch { } return Task.CompletedTask; });
    return Results.File(zip, "application/zip", Path.GetFileName(zip));
});

// ======================================================================== packs (data packs, resource pack, Bedrock packs)
app.MapGet("/api/packs", (PackService p) => p.GetAsync(CancellationToken.None));
app.MapPost("/api/packs/datapack/toggle", async (DatapackToggleRequest req, PackService p) => Results.Ok(new { output = await p.ToggleAsync(req, CancellationToken.None) }));
app.MapPost("/api/packs/datapack/upload", async (HttpRequest req, string name, PackService p) =>
    Results.Ok(new { name = await p.AddDatapackAsync(name, req.Body, req.HttpContext.RequestAborted) }));
app.MapPost("/api/packs/datapack/delete", async (PackFileRequest req, PackService p) => { await p.RemoveDatapackAsync(req.FileName, CancellationToken.None); return Results.Ok(); });
app.MapGet("/api/packs/datapack/search", (string? q, PackService p) => p.SearchAsync(q ?? "", CancellationToken.None));
app.MapPost("/api/packs/datapack/install", async (ModInstallRequest req, PackService p) => Results.Ok(new { name = await p.InstallAsync(req.Project, CancellationToken.None) }));
app.MapPost("/api/packs/resource/upload", async (HttpRequest req, string name, PackService p) => await p.UploadResourceAsync(name, req.Body, req.HttpContext.RequestAborted));
app.MapGet("/api/packs/resource/download", (PackService p) =>
{
    var (full, name) = p.ResourceDownload();
    return Results.File(full, "application/zip", name);
});
app.MapPost("/api/packs/resource/stack", (ResourceStackRequest req, PackService p) => p.SetStack(req));
app.MapPost("/api/packs/resource/settings", (ResourcePackSettingsRequest req, PackService p) => p.ResourceSettings(req));
app.MapPost("/api/packs/bedrock/upload", async (HttpRequest req, string name, PackService p) =>
    Results.Ok(new { name = await p.AddBedrockAsync(name, req.Body, req.HttpContext.RequestAborted) }));
app.MapGet("/api/packs/mobvolume", (PackService p) => p.MobVolume());
app.MapPost("/api/packs/mobvolume", (MobVolumeDefaultsRequest req, PackService p) => p.SetMobVolumeAsync(req, CancellationToken.None));
app.MapPost("/api/packs/bedrock/delete", (PackFileRequest req, PackService p) => { p.RemoveBedrock(req.FileName); return Results.Ok(); });

// ======================================================================== mods
app.MapGet("/api/mods", async (ModService mods) => (await mods.ScanAsync(CancellationToken.None)).Select(m => m.Info).ToList());
app.MapPost("/api/mods/toggle", (ModToggleRequest req, ModService mods) => Results.Ok(new { fileName = mods.Toggle(req.FileName, req.Enabled) }));
app.MapPost("/api/mods/settings", (ModSettingsRequest req, ModService mods) => { mods.UpdateModSettings(req); return Results.Ok(); });
app.MapGet("/api/mods/search", (string q, ModService mods) => mods.SearchAsync(q, CancellationToken.None));
app.MapPost("/api/mods/install", async (ModInstallRequest req, ModService mods) => Results.Ok(new { installed = await mods.InstallAsync(req.Project, CancellationToken.None) }));

// ======================================================================== updates
app.MapGet("/api/updates", (UpdateService u) => u.Snapshot());
app.MapPost("/api/updates/check", (UpdateCheckRequest? req, UpdateService u) =>
{
    _ = Task.Run(async () => { try { await u.CheckAsync(string.IsNullOrWhiteSpace(req?.TargetMc) ? null : req!.TargetMc, CancellationToken.None); } catch { } });
    return Results.Accepted();
});
app.MapPost("/api/updates/auto", (UpdateService u) =>
{
    _ = Task.Run(async () => { try { await u.AutoCycleAsync(CancellationToken.None); } catch { } });
    return Results.Accepted();
});
app.MapPost("/api/updates/test", (PlanRequest req, UpdateService u) =>
{
    _ = Task.Run(() => u.TestAsync(req.PlanId, CancellationToken.None));
    return Results.Accepted();
});
app.MapPost("/api/updates/approve", async (PlanRequest req, UpdateService u) => { await u.ApproveAsync(req.PlanId, "app"); return Results.Ok(); });
app.MapPost("/api/updates/decline", (PlanRequest req, UpdateService u) => { u.Decline(req.PlanId, "app"); return Results.Ok(); });
app.MapPost("/api/updates/dismiss", (UpdateService u) => { u.Cancel(); return Results.Ok(); });
app.MapPost("/api/updates/rollback", (UpdateService u) =>
{
    if (!u.CanRollback) return Results.BadRequest(new { error = "No rollback snapshot available" });
    _ = Task.Run(async () => { try { await u.RollbackLastAsync(CancellationToken.None); } catch { } });
    return Results.Accepted();
});
app.MapGet("/api/updates/testlog", () =>
{
    var f = Directory.Exists(cfg.StagingDir) ? Directory.GetFiles(cfg.StagingDir, "test-boot.log", SearchOption.AllDirectories).FirstOrDefault() : null;
    return Results.Text(f != null ? File.ReadAllText(f) : "(no test log - staging is cleaned up after an update is applied or declined)");
});

// ======================================================================== backups
app.MapGet("/api/backups", (BackupService b) => b.List());
app.MapPost("/api/backups", async (BackupRequest? req, BackupService b) => await b.CreateAsync("manual", req?.Label, CancellationToken.None));
app.MapPost("/api/backups/restore", (RestoreRequest req, BackupService b, ConsoleLog console) =>
{
    _ = Task.Run(async () =>
    {
        try { await b.RestoreAsync(req.Name, CancellationToken.None); }
        catch (Exception ex) { console.Error($"Restore failed: {ex.Message}"); }
    });
    return Results.Accepted();
});
app.MapPost("/api/backups/check", async (RestoreRequest req, BackupService b) => Results.Ok(await b.CheckAsync(req.Name, CancellationToken.None)));
app.MapPost("/api/backups/delete", (RestoreRequest req, BackupService b) => { b.Delete(req.Name); return Results.Ok(); });

// ======================================================================== config (server.properties + config/)
app.MapGet("/api/config/properties", () =>
{
    var p = PropertiesFile.Load(Path.Combine(cfg.ServerDir, "server.properties"));
    return new PropertiesDto { Raw = p.Raw, Values = p.ToDictionary() };
});
app.MapPut("/api/config/properties", (PropertiesDto dto, ConsoleLog console) =>
{
    var path = Path.Combine(cfg.ServerDir, "server.properties");
    File.Copy(path, Path.Combine(cfg.StateDir, "server.properties.bak"), overwrite: true);
    PropertiesFile p;
    if (!string.IsNullOrWhiteSpace(dto.Raw)) p = PropertiesFile.Parse(path, dto.Raw);
    else p = PropertiesFile.Load(path);
    foreach (var (k, v) in dto.Values) p.Set(k, v);
    p.Save();
    console.Agent("server.properties saved (restart the server to apply)");
    activityLog.Add("config", "info", "server.properties changed",
        dto.Values.Count > 0 ? string.Join(", ", dto.Values.Keys.Where(k => !k.Contains("password") && !k.Contains("secret"))) : "edited as raw text");
    return Results.Ok();
});

string ConfigRoot() => Path.GetFullPath(Path.Combine(cfg.ServerDir, "config"));
string? SafeConfigPath(string rel)
{
    var full = Path.GetFullPath(Path.Combine(ConfigRoot(), rel));
    return full.StartsWith(ConfigRoot() + Path.DirectorySeparatorChar) ? full : null;
}
app.MapGet("/api/config/files", () =>
{
    var root = ConfigRoot();
    if (!Directory.Exists(root)) return new List<FileEntry>();
    return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(f => new FileInfo(f))
        .Where(f => f.Length < 2_000_000 && !f.Name.EndsWith(".mcm-bak"))
        .Select(f => new FileEntry { Name = Path.GetRelativePath(root, f.FullName), Size = f.Length, Modified = f.LastWriteTime })
        .OrderBy(f => f.Name).ToList();
});
app.MapGet("/api/config/file", (string path) =>
{
    var full = SafeConfigPath(path);
    if (full == null || !File.Exists(full)) return Results.NotFound();
    return Results.Ok(new FileContent { Path = path, Content = File.ReadAllText(full) });
});
app.MapPut("/api/config/file", (FileContent fc, ConsoleLog console) =>
{
    var full = SafeConfigPath(fc.Path);
    if (full == null || !File.Exists(full)) return Results.NotFound();
    File.Copy(full, full + ".mcm-bak", overwrite: true);
    File.WriteAllText(full, fc.Content);
    console.Agent($"Saved config/{fc.Path} (previous version kept as .mcm-bak; restart to apply)");
    activityLog.Add("config", "info", $"Edited config/{fc.Path}");
    return Results.Ok();
});

// ======================================================================== file manager
app.MapGet("/api/files", (string? path, FileService fs) => fs.List(path));
app.MapGet("/api/files/read", (string path, FileService fs) => fs.ReadText(path));
app.MapPut("/api/files/write", (FsOp op, FileService fs) => { fs.WriteText(op.Path, op.Content ?? ""); return Results.Ok(); });
app.MapGet("/api/files/download", (string path, FileService fs) =>
{
    var (full, name) = fs.ForDownload(path);
    return Results.File(full, "application/octet-stream", name, enableRangeProcessing: true);
});
app.MapPost("/api/files/upload", async (HttpRequest req, string dir, string name, FileService fs) =>
    Results.Ok(new { path = await fs.UploadAsync(dir, name, req.Body, req.HttpContext.RequestAborted) }));
app.MapGet("/api/files/trash", (FileService fs) => fs.TrashList());
app.MapPost("/api/files/trash/restore", (FsOp op, FileService fs) => Results.Ok(new { path = fs.TrashRestore(op.Path) }));
app.MapPost("/api/files/trash/delete", (FsOp op, FileService fs) => { fs.TrashDelete(op.Path); return Results.Ok(); });
app.MapPost("/api/files/delete", (FsOp op, FileService fs) => { fs.Delete(op.Path); return Results.Ok(); });
app.MapPost("/api/files/rename", (FsOp op, FileService fs) => Results.Ok(new { path = fs.Rename(op.Path, op.NewName ?? "") }));
app.MapPost("/api/files/mkdir", (FsOp op, FileService fs) => Results.Ok(new { path = fs.MakeDir(op.Path, op.NewName ?? "") }));

// ======================================================================== logs & crash reports
app.MapGet("/api/logs", (CrashReports c) => c.ListLogs());
app.MapGet("/api/crashes", (CrashReports c) => c.ListCrashes());
app.MapGet("/api/logs/read", (string kind, string name, CrashReports c) =>
{
    var text = c.Read(kind, name);
    return text == null ? Results.NotFound() : Results.Text(text);
});

app.MapPost("/api/schedule/skip-restart", (ServerActionRequest req, SchedulerService sched) =>
{
    // CountdownSeconds > 0 means "skip"; 0 means "un-skip" (reuses the small request type).
    var skip = req.CountdownSeconds > 0;
    sched.SetSkipNextRestart(skip);
    activityLog.Add("server", "info", skip ? "Next scheduled restart will be skipped" : "Next scheduled restart re-enabled");
    return Results.Ok(new { skipped = sched.IsNextRestartSkipped });
});

// ======================================================================== test lab
app.MapGet("/api/lab", (McManager.Agent.Lab.LabService lab) => lab.Overview());
app.MapGet("/api/lab/status", (McManager.Agent.Lab.LabService lab) => lab.CurrentStatus());
app.MapPost("/api/lab/run", (LabRunRequest req, McManager.Agent.Lab.LabService lab) => Results.Ok(new { runId = lab.Start(req) }));
app.MapPost("/api/lab/cancel", (McManager.Agent.Lab.LabService lab) => Results.Ok(new { cancelled = lab.Cancel() }));
app.MapGet("/api/lab/reports/{id}", (string id, McManager.Agent.Lab.LabService lab) =>
    lab.GetReport(id) is { } r ? Results.Ok(r) : Results.NotFound(new { error = "No such report" }));
app.MapPost("/api/lab/reports/delete", (RestoreRequest req, McManager.Agent.Lab.LabService lab) => { lab.DeleteReport(req.Name); return Results.Ok(); });
app.MapGet("/api/lab/reports/{id}/log", (string id) =>
{
    if (id.Contains('/') || id.Contains('\\') || id.Contains("..")) return Results.BadRequest(new { error = "Bad id" });
    var f = Path.Combine(cfg.StateDir, "lab", id + ".log");
    return File.Exists(f) ? Results.Text(File.ReadAllText(f)) : Results.Text("(no test-server log for this run)");
});

// ======================================================================== settings & notifications
app.MapGet("/api/settings", (SettingsStore s) => s.Current);
app.MapPut("/api/settings", (AgentSettings next, SettingsStore s) =>
{
    s.Update(next);
    activityLog.Add("config", "info", "Manager settings changed");
    return Results.Ok(s.Current);
});
// Notifications: one list for the desktop and phone apps; phones also get a Firebase push.
app.MapGet("/api/notifications", (int? max, Notifier n) => n.List(max ?? 100));
app.MapPost("/api/notifications/read", (NotificationReadRequest req, Notifier n) => { n.MarkRead(req.Ids); return Results.Ok(); });
app.MapPost("/api/notifications/clear", (Notifier n) => { n.Clear(); return Results.Ok(); });
app.MapPost("/api/notifications/act", (NotificationActRequest req, Notifier n) => Results.Ok(new NotificationActResult { Resolved = n.Act(req) }));
app.MapGet("/api/push", (Notifier n) => n.PushStatus());
app.MapPost("/api/push/register", (PushRegisterRequest req, Notifier n) => { n.Register(req); return Results.Ok(n.PushStatus()); });
app.MapPost("/api/push/unregister", (PushRegisterRequest req, Notifier n) => { n.Unregister(req); return Results.Ok(); });
app.MapPost("/api/notify/test", async (Notifier n) =>
{
    var pushed = await n.SendAsync("Test notification", "If you can read this, McManager notifications work.", 3, new[] { "wave" }, force: true);
    var st = n.PushStatus();
    return Results.Ok(new
    {
        pushed,
        message = pushed ? $"Sent to {st.Devices.Count} phone(s)."
            : !st.Configured ? "Added to the Notifications list. Phone push isn't set up yet (no Firebase key on the server)."
            : st.Devices.Count == 0 ? "Added to the Notifications list. No phone has registered yet: open the McManager phone app once."
            : $"Added to the Notifications list, but the phone push failed: {st.LastError}",
    });
});

app.Lifetime.ApplicationStopping.Register(() =>
{
    app.Services.GetRequiredService<PlayerService>().Flush();
    app.Services.GetRequiredService<MonitorService>().SaveHistory();
    activityLog.Flush();
});

activityLog.Add("server", "info", $"Manager agent {version} started");
app.Run();
