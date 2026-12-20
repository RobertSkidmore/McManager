using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>
/// Runs one McManager agent per finished server (the same agent that runs Maple Valley SMP, in "process"
/// mode: it starts Java itself). The agent owns everything about a running server: console, players, backups,
/// mods and updates, worlds, performance. The app reaches it through /api/servers/{id}/agent/... on this host.
/// </summary>
public static class Agents
{
    record Running(Process? Proc, HttpClient Http, string BaseUrl);
    static readonly ConcurrentDictionary<string, Running> All = new();
    static volatile bool stopping;

    public static string Home(ServerInfo i) => Paths.Dir(Path.Combine(Paths.Data, "agents", i.Id));

    static string Binary()
    {
        if (Environment.GetEnvironmentVariable("MCM_AGENT_BIN") is { Length: > 0 } b) return b;
        var name = OperatingSystem.IsWindows() ? "mcmanager-agent.exe" : "mcmanager-agent";
        return Path.Combine(AppContext.BaseDirectory, name);
    }

    static string Random(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).Replace('+', 'x').Replace('/', 'y').TrimEnd('=');

    /// <summary>Agent config for a server (ports and secrets are made once and kept).</summary>
    public static void Prepare(ServerProcess s)
    {
        var i = s.Info;
        if (i.AgentPort == 0) { i.AgentPort = FreeAgentPort(); }
        i.AgentToken ??= Random(32);
        ServerManager.Save(s);
        var home = Home(i);
        var cfg = new JsonObject
        {
            ["token"] = i.AgentToken,
            ["port"] = i.AgentPort,
            ["bind"] = "127.0.0.1",
            ["serverDir"] = s.Dir,
            ["serviceName"] = "",
            ["rconHost"] = "127.0.0.1",
            ["backupDir"] = Paths.Dir(Path.Combine(Paths.Data, "backups", i.Id)),
            ["control"] = "process",
            ["javaPath"] = i.JavaPath ?? "java",
            ["javaArgs"] = new JsonArray(ServerProcess.JavaArgs(i).Select(a => (JsonNode)a!).ToArray()),
        };
        File.WriteAllText(Path.Combine(home, "agent.json"), cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        // Phone alerts through the public ntfy.sh service stay off until the owner turns them on.
        var settings = Path.Combine(Paths.Dir(Path.Combine(home, "data")), "settings.json");
        if (!File.Exists(settings)) File.WriteAllText(settings, "{\n  \"notificationsEnabled\": false\n}\n");
    }

    static int FreeAgentPort()
    {
        var used = ServerManager.List.Select(x => x.Info.AgentPort).ToHashSet();
        for (var p = 47810; p < 47900; p++)
        {
            if (used.Contains(p)) continue;
            try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, p); l.Start(); l.Stop(); return p; } catch { }
        }
        throw new InvalidOperationException("No free port for the agent");
    }

    /// <summary>Hand a finished server over to its agent. Set running=true to have the agent start it.</summary>
    public static void Adopt(ServerProcess s, bool running)
    {
        Prepare(s);
        var data = Paths.Dir(Path.Combine(Home(s.Info), "data"));
        var wanted = Path.Combine(data, "wanted-running");
        if (running) File.WriteAllText(wanted, "1"); else if (File.Exists(wanted)) File.Delete(wanted);
        Start(s);
    }

    public static void StartAll()
    {
        foreach (var s in ServerManager.List.Where(s => s.Info.Ready))
        {
            try { Prepare(s); Start(s); } catch (Exception e) { Console.Error.WriteLine($"Agent {s.Info.Id}: {e.Message}"); }
        }
    }

    static void Start(ServerProcess s)
    {
        var i = s.Info;
        if (All.TryGetValue(i.Id, out var r) && r.Proc is { HasExited: false }) return;
        var http0 = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http0.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", i.AgentToken);
        var url = $"http://127.0.0.1:{i.AgentPort}";
        // An agent left over from a host that stopped abruptly: keep using it.
        try
        {
            using var cts0 = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (http0.GetAsync(url + "/api/status", cts0.Token).Result.IsSuccessStatusCode) { All[i.Id] = new Running(null, http0, url); return; }
        }
        catch { }
        var bin = Binary();
        if (!File.Exists(bin)) throw new FileNotFoundException("McManager agent is missing", bin);
        var psi = new ProcessStartInfo(bin) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment["MCM_AGENT_HOME"] = Home(i);
        var log = Path.Combine(Paths.Dir(Path.Combine(Paths.Data, "logs")), $"agent-{i.Id}.log");
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        void write(string? l) { if (l == null) return; try { File.AppendAllText(log, $"{DateTime.Now:s} {l}\n"); } catch { } }
        p.OutputDataReceived += (_, e) => write(e.Data);
        p.ErrorDataReceived += (_, e) => write(e.Data);
        p.Exited += async (_, _) =>
        {
            write($"agent exited ({SafeExit(p)})");
            if (stopping || !All.ContainsKey(i.Id)) return;
            await Task.Delay(5000);
            if (!stopping && All.ContainsKey(i.Id)) try { Start(s); } catch (Exception e) { write("restart failed: " + e.Message); }
        };
        p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
        All[i.Id] = new Running(p, http0, url);
    }

    static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    public static bool Has(string id) => All.ContainsKey(id);

    /// <summary>Stops every agent. Each one saves and stops its server first (and starts it again next boot).</summary>
    public static async Task StopAll()
    {
        stopping = true;
        await Task.WhenAll(All.Values.Select(async r =>
        {
            // Ask the agent to save and stop its server, then exit (works the same on Windows and Linux).
            try { await r.Http.PostAsync(r.BaseUrl + "/api/host/shutdown", null); } catch { }
            if (r.Proc is not { HasExited: false } p) return;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            try { await p.WaitForExitAsync(cts.Token); } catch { try { p.Kill(true); } catch { } }
        }));
    }

    /// <summary>Stops one server and its agent for good (used when a server is deleted).</summary>
    public static async Task Retire(string id)
    {
        if (!All.TryRemove(id, out var r)) return;
        try { await r.Http.PostAsync(r.BaseUrl + "/api/host/shutdown", null); } catch { }
        if (r.Proc is { HasExited: false } p)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            try { await p.WaitForExitAsync(cts.Token); } catch { try { p.Kill(true); } catch { } }
        }
    }

    public static void Forget(string id)
    {
        if (All.TryRemove(id, out var r)) try { r.Proc?.Kill(true); } catch { }
    }

    /// <summary>Calls the agent's API and returns the raw response.</summary>
    public static async Task<HttpResponseMessage> Send(string id, HttpMethod method, string pathAndQuery, HttpContent? body = null, CancellationToken ct = default)
    {
        if (!All.TryGetValue(id, out var r)) throw new InvalidOperationException("This server's agent isn't running");
        var req = new HttpRequestMessage(method, r.BaseUrl + pathAndQuery) { Content = body };
        // The agent may still be starting (a second or two after the host starts).
        for (var attempt = 0; ; attempt++)
        {
            try { return await r.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException) when (attempt < 10)
            {
                await Task.Delay(500, ct);
                req = new HttpRequestMessage(method, r.BaseUrl + pathAndQuery) { Content = body };
            }
        }
    }

    public static async Task<JsonNode?> Get(string id, string path, CancellationToken ct = default)
    {
        using var res = await Send(id, HttpMethod.Get, path, null, ct);
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
    }

    public static async Task<JsonNode?> Post(string id, string path, object? body = null, CancellationToken ct = default)
    {
        var content = body == null ? null : JsonContent(body);
        using var res = await Send(id, HttpMethod.Post, path, content, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException(TryError(text) ?? $"Agent said {(int)res.StatusCode}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    static HttpContent JsonContent(object body) => new StringContent(JsonSerializer.Serialize(body, Net.JsonOpts), System.Text.Encoding.UTF8, "application/json");
    static string? TryError(string text) { try { return JsonNode.Parse(text)?["error"]?.GetValue<string>(); } catch { return null; } }

    /// <summary>Forwards an app request to the agent unchanged (the generic pass-through).</summary>
    public static async Task Proxy(HttpContext ctx, string id, string rest)
    {
        var method = new HttpMethod(ctx.Request.Method);
        HttpContent? body = null;
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            var ms = new MemoryStream(); await ctx.Request.Body.CopyToAsync(ms); ms.Position = 0;
            body = new StreamContent(ms);
            if (ctx.Request.ContentType is { } ctype) body.Headers.ContentType = MediaTypeHeaderValue.Parse(ctype);
        }
        using var res = await Send(id, method, "/api/" + rest + ctx.Request.QueryString, body, ctx.RequestAborted);
        ctx.Response.StatusCode = (int)res.StatusCode;
        if (res.Content.Headers.ContentType is { } ct) ctx.Response.ContentType = ct.ToString();
        if (res.Content.Headers.ContentDisposition is { } cd) ctx.Response.Headers.ContentDisposition = cd.ToString();
        await res.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    }
}
