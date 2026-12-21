using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace McManager.Host;

public class ServerInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "grass";
    public int Port { get; set; } = 25565;
    public int MaxPlayers { get; set; } = 5;
    public int MemoryMb { get; set; } = 4096;
    public string Minecraft { get; set; } = "";
    public int JavaMajor { get; set; } = 21;
    public string? JavaPath { get; set; }
    public string OwnerName { get; set; } = "";
    public bool Ready { get; set; }            // setup finished
    public bool AutoStart { get; set; } = true; // start when the host starts
    public string? PublicAddress { get; set; } // e.g. odd-name.joinmc.link
    public string? PlayitSecret { get; set; }
    public int BedrockPort { get; set; }          // Geyser: UDP this and this+1 (0 = never turned on)
    public string? BedrockAddress { get; set; } // public Bedrock address (playit UDP tunnel)
    public List<string> Mods { get; set; } = [];
    public int AgentPort { get; set; }          // the agent that runs this server listens here (127.0.0.1)
    public string? AgentToken { get; set; }
    public int RconPort { get; set; }
    public string? RconPassword { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public string? HostedFor { get; set; }      // made for a friend who asked (FriendHost.cs): their computer's id
    public string? HostedForName { get; set; }  // and its name
}

public enum RunState { Stopped, Starting, Running, Stopping, Crashed }

/// <summary>One running Minecraft process: stdin for commands, stdout kept in a ring buffer and parsed for events.</summary>
public class ServerProcess
{
    public ServerInfo Info { get; }
    public string Dir { get; }
    public RunState State { get; private set; } = RunState.Stopped;
    public readonly ConcurrentQueue<string> Log = new();
    public readonly HashSet<string> Online = [];
    public event Action<string>? Line;
    Process? proc;
    static readonly Regex Joined = new(@"\]: (\w{3,16}) joined the game", RegexOptions.Compiled);
    static readonly Regex Left = new(@"\]: (\w{3,16}) left the game", RegexOptions.Compiled);

    public ServerProcess(ServerInfo info, string dir) { Info = info; Dir = dir; }

    public static string[] JavaArgs(ServerInfo i) =>
        [$"-Xms{Math.Min(1024, i.MemoryMb)}M", $"-Xmx{i.MemoryMb}M", "-XX:+UseG1GC", "-jar", "fabric-server-launch.jar", "nogui"];

    public void Start()
    {
        if (proc is { HasExited: false }) return;
        var java = Info.JavaPath ?? "java";
        var psi = new ProcessStartInfo(java)
        {
            WorkingDirectory = Dir, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in JavaArgs(Info)) psi.ArgumentList.Add(a);
        State = RunState.Starting;
        Online.Clear();
        proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data); };
        proc.Exited += (_, _) =>
        {
            var code = proc?.ExitCode ?? 0;
            State = State == RunState.Stopping || code == 0 ? RunState.Stopped : RunState.Crashed;
            Online.Clear();
            OnLine($"[McManager] Server stopped (exit code {code})");
        };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
    }

    void OnLine(string l)
    {
        Log.Enqueue(l);
        while (Log.Count > 2000) Log.TryDequeue(out _);
        if (State == RunState.Starting && l.Contains("]: Done (")) State = RunState.Running;
        var m = Joined.Match(l); if (m.Success) lock (Online) Online.Add(m.Groups[1].Value);
        m = Left.Match(l); if (m.Success) lock (Online) Online.Remove(m.Groups[1].Value);
        try { File.AppendAllText(Path.Combine(Dir, "mcmanager-console.log"), l + Environment.NewLine); } catch { }
        Line?.Invoke(l);
    }

    public void Send(string command)
    {
        if (proc is not { HasExited: false }) throw new InvalidOperationException("The server isn't running");
        proc.StandardInput.WriteLine(command);
        proc.StandardInput.Flush();
    }

    public async Task Stop(TimeSpan? wait = null)
    {
        if (proc is not { HasExited: false }) { State = RunState.Stopped; return; }
        State = RunState.Stopping;
        try { Send("stop"); } catch { }
        var done = await Task.WhenAny(proc.WaitForExitAsync(), Task.Delay(wait ?? TimeSpan.FromSeconds(60)));
        if (!proc.HasExited) proc.Kill(true);
        State = RunState.Stopped;
    }

    /// <summary>Waits until a console line matches, or times out.</summary>
    public async Task<string?> WaitFor(Func<string, bool> match, TimeSpan timeout, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void h(string l) { if (match(l)) tcs.TrySetResult(l); }
        Line += h;
        try
        {
            var t = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct));
            return t == tcs.Task ? tcs.Task.Result : null;
        }
        finally { Line -= h; }
    }
}

/// <summary>All servers on this machine, saved as servers/&lt;id&gt;/mcmanager.json.</summary>
public static class ServerManager
{
    static readonly ConcurrentDictionary<string, ServerProcess> All = new();

    public static void Load()
    {
        foreach (var d in Directory.EnumerateDirectories(Paths.Servers))
        {
            var f = Path.Combine(d, "mcmanager.json");
            if (!File.Exists(f)) continue;
            try
            {
                var info = JsonSerializer.Deserialize<ServerInfo>(File.ReadAllText(f), Net.JsonOpts);
                if (info != null) All[info.Id] = new ServerProcess(info, d);
            }
            catch { }
        }
    }

    public static IEnumerable<ServerProcess> List => All.Values.OrderBy(s => s.Info.Created);
    public static ServerProcess? Get(string id) => All.TryGetValue(id, out var s) ? s : null;
    public static bool PortTaken(int port) => All.Values.Any(s => s.Info.Port == port);

    public static ServerProcess Create(ServerInfo info)
    {
        var slug = Regex.Replace(info.Name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = "server";
        var id = slug; var n = 2;
        while (All.ContainsKey(id) || Directory.Exists(Path.Combine(Paths.Servers, id))) id = $"{slug}-{n++}";
        info.Id = id;
        var dir = Paths.Dir(Path.Combine(Paths.Servers, id));
        var sp = new ServerProcess(info, dir);
        All[id] = sp;
        Save(sp);
        return sp;
    }

    public static void Save(ServerProcess s) =>
        File.WriteAllText(Path.Combine(s.Dir, "mcmanager.json"), JsonSerializer.Serialize(s.Info, Net.JsonOpts));

    public static void Remove(string id) => All.TryRemove(id, out _);

    public static void AutoStart()
    {
        foreach (var s in List.Where(s => s.Info.Ready && s.Info.AutoStart))
        {
            try { s.Start(); Playit.StartFor(s); } catch (Exception e) { Console.Error.WriteLine($"Autostart {s.Info.Id}: {e.Message}"); }
        }
    }

    public static async Task StopAll() => await Task.WhenAll(List.Select(s => s.Stop(TimeSpan.FromSeconds(45))));

    /// <summary>Minecraft settings for a friends server: whitelist on, everyone else kept out.</summary>
    public static void WriteConfig(ServerProcess s, bool keepGameplay = false)
    {
        if (s.Info.RconPort == 0) s.Info.RconPort = FreeRconPort(s);
        s.Info.RconPassword ??= Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        File.WriteAllText(Path.Combine(s.Dir, "eula.txt"), "# Accepted in McManager\neula=true\n");
        var motd = s.Info.Name.Replace("\\", "").Replace("\n", " ");
        var props = new Dictionary<string, string>
        {
            ["motd"] = motd,
            ["server-port"] = s.Info.Port.ToString(),
            ["max-players"] = s.Info.MaxPlayers.ToString(),
            ["white-list"] = "true",
            ["enforce-whitelist"] = "true",
            ["view-distance"] = s.Info.MaxPlayers > 12 ? "10" : "12",
            ["simulation-distance"] = "8",
            ["difficulty"] = "normal",
            ["spawn-protection"] = "0",
            ["enable-command-block"] = "false",
            // The agent sends commands over RCON (local only: the firewall rule covers game ports, not this one).
            ["enable-rcon"] = "true",
            ["rcon.port"] = s.Info.RconPort.ToString(),
            ["rcon.password"] = s.Info.RconPassword!,
            ["broadcast-rcon-to-ops"] = "false",
        };
        if (keepGameplay)
            foreach (var k in new[] { "motd", "max-players", "view-distance", "simulation-distance", "difficulty", "spawn-protection", "enable-command-block" }) props.Remove(k);
        SetProps(s, props!);
    }

    /// <summary>Sets server.properties keys, keeping every other line. Null values are left as they are.</summary>
    public static void SetProps(ServerProcess s, Dictionary<string, string?> props)
    {
        var path = Path.Combine(s.Dir, "server.properties");
        var existing = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        foreach (var (k, v) in props)
        {
            if (v == null) continue;
            var i = existing.FindIndex(l => l.StartsWith(k + "="));
            if (i >= 0) existing[i] = $"{k}={v}"; else existing.Add($"{k}={v}");
        }
        File.WriteAllLines(path, existing);
    }

    static int FreeRconPort(ServerProcess self)
    {
        var used = List.Where(x => x != self).Select(x => x.Info.RconPort).ToHashSet();
        for (var p = 25575 + 100; p < 25575 + 400; p++)
        {
            if (used.Contains(p)) continue;
            try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, p); l.Start(); l.Stop(); return p; } catch { }
        }
        throw new InvalidOperationException("No free RCON port");
    }
}
