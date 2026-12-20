using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace McManager.Host;

public class JobStep
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string State { get; set; } = "todo";   // todo | now | done | error | needs-user | skipped
    public string? Detail { get; set; }
    public double Progress { get; set; }
    public string? Url { get; set; }               // for needs-user: what to open
}

public class Job
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n")[..12];
    public string ServerId { get; set; } = "";
    public List<JobStep> Steps { get; set; } = [];
    public string State { get; set; } = "running";  // running | done | error
    public string? Error { get; set; }
    public string? Address { get; set; }
    public string? LanAddress { get; set; }
    public DateTime Started { get; set; } = DateTime.UtcNow;
    internal CancellationTokenSource Cts { get; } = new();
    internal TaskCompletionSource<string>? ConnectChoice;
    JobStep S(string k) => Steps.First(s => s.Key == k);
    internal void Set(string k, string state, string? detail = null, double? progress = null)
    {
        var s = S(k); s.State = state; if (detail != null) s.Detail = detail; if (progress != null) s.Progress = progress.Value;
    }
    internal void Prog(string k, double p) => S(k).Progress = Math.Clamp(p, 0, 1);
    internal JobStep Step(string k) => S(k);
}

/// <summary>Optional extras come from the full "Change" form; leaving them out gives the friendly defaults.</summary>
public record CreateRequest(string Name, string Icon, string Size, string OwnerName, bool SkipConnect = false,
    string? Minecraft = null, string? Seed = null, string? GameMode = null, string? Difficulty = null, bool Hardcore = false, bool SpeedMods = true);

public class StepError(string msg, string? detail = null) : Exception(msg) { public string? Detail { get; } = detail; }

/// <summary>"Building your server": every real step, with progress the app polls.</summary>
public static class Jobs
{
    static readonly ConcurrentDictionary<string, Job> All = new();
    public static Job? Get(string id) => All.TryGetValue(id, out var j) ? j : null;
    internal static void Add(Job j) => All[j.Id] = j;

    /// <summary>Public address later, for a server that was set up for the home network only.</summary>
    public static Job StartPublic(ServerProcess s)
    {
        var running = All.Values.FirstOrDefault(j => j.ServerId == s.Info.Id && j.State == "running" && j.Steps.Count == 1);
        if (running != null) return running;
        var job = new Job { ServerId = s.Info.Id, Steps = [new() { Key = "connect", Label = "Opening it to friends" }] };
        All[job.Id] = job;
        _ = Task.Run(async () =>
        {
            job.LanAddress = $"{LanIp()}:{s.Info.Port}";
            await Connect(job, s, job.Cts.Token);
            job.Address = s.Info.PublicAddress;
            var st = job.Step("connect");
            job.State = s.Info.PublicAddress != null ? "done" : "error";
            if (job.State == "error") job.Error = st.Detail;
        });
        return job;
    }

    public static Job StartCreate(CreateRequest req)
    {
        var check = SystemCheck.Run();
        var want = req.Size switch { "lots" => 10240, "some" => 6144, _ => 4096 };
        var players = req.Size switch { "lots" => 20, "some" => 12, _ => 5 };
        var info = new ServerInfo
        {
            Name = req.Name.Trim(), Icon = req.Icon, MaxPlayers = players, OwnerName = req.OwnerName.Trim(),
            MemoryMb = Math.Max(2048, Math.Min(want, check.SuggestedMaxMemoryMb)),
            Port = SystemCheck.FindFreePort(),
        };
        var s = ServerManager.Create(info);
        var job = new Job
        {
            ServerId = s.Info.Id,
            Steps =
            [
                new() { Key = "check", Label = "Checking this PC" },
                new() { Key = "java", Label = "Getting Java" },
                new() { Key = "minecraft", Label = "Downloading Minecraft" },
                new() { Key = "world", Label = "Making your world" },
                new() { Key = "connect", Label = "Opening it to friends" },
            ],
        };
        All[job.Id] = job;
        _ = Task.Run(() => Run(job, s, req, check));
        return job;
    }

    static async Task Run(Job job, ServerProcess s, CreateRequest req, CheckResult check)
    {
        var ct = job.Cts.Token;
        var cur = "check";
        try
        {
            job.Set("check", "now");
            if (check.Blocker != null) throw new StepError(check.Blocker);
            job.Set("check", "done", $"{check.MemoryTotalMb / 1024} GB memory · {check.DiskFreeMb / 1024} GB free", 1);

            cur = "java"; job.Set("java", "now");
            var v = await Downloads.For(req.Minecraft, ct);
            s.Info.Minecraft = v.Minecraft; s.Info.JavaMajor = v.JavaMajor;
            job.Step("minecraft").Label = $"Downloading Minecraft {v.Minecraft}";
            s.Info.JavaPath = await Downloads.EnsureJava(v.JavaMajor, p => job.Prog("java", p), ct);
            ServerManager.Save(s);
            job.Set("java", "done", $"Java {v.JavaMajor}", 1);

            cur = "minecraft"; job.Set("minecraft", "now");
            await Downloads.Fabric(s.Dir, v, p => job.Prog("minecraft", p * 0.7), ct);
            s.Info.Mods = await Downloads.Mods(s.Dir, v.Minecraft, req.SpeedMods ? Downloads.SpeedMods : ["fabric-api", "chunky"], p => job.Prog("minecraft", 0.7 + p * 0.3), ct);
            ServerManager.WriteConfig(s);
            ServerManager.SetProps(s, new()
            {
                ["level-seed"] = req.Seed?.Trim(),
                ["gamemode"] = req.GameMode is "survival" or "creative" or "adventure" ? req.GameMode : null,
                ["difficulty"] = req.Hardcore ? "hard" : req.Difficulty is "peaceful" or "easy" or "normal" or "hard" ? req.Difficulty : null,
                ["hardcore"] = req.Hardcore ? "true" : null,
            });
            ServerManager.Save(s);
            var speed = s.Info.Mods.Count(m => m is not "fabric-api" and not "chunky");
            job.Set("minecraft", "done", $"Fabric {v.FabricLoader} · {speed} speed mods", 1);

            cur = "world"; job.Set("world", "now", "Starting for the first time");
            s.Start();
            var done = await s.WaitFor(l => l.Contains("]: Done (") || l.Contains("[McManager] Server stopped"), TimeSpan.FromMinutes(8), ct);
            if (done == null || !done.Contains("Done (")) throw new StepError("Minecraft didn't start. See the server log for details", Tail(s));
            job.Prog("world", 0.15);
            s.Send($"whitelist add {req.OwnerName}");
            s.Send($"op {req.OwnerName}");
            if (s.Info.Mods.Contains("chunky"))
            {
                // Pre-make the spawn area so the first join is fast. Chunky prints "... (12.34%) ..." while it runs.
                var pct = new Regex(@"\((\d+(?:\.\d+)?)%\)");
                void onLine(string l) { var m = pct.Match(l); if (l.Contains("Chunky") && m.Success) job.Prog("world", 0.15 + double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) / 100 * 0.85); }
                s.Line += onLine;
                try
                {
                    s.Send("chunky spawn"); s.Send("chunky radius 192"); s.Send("chunky start");
                    await s.WaitFor(l => l.Contains("Task finished for") || l.Contains("Task stopped for"), TimeSpan.FromMinutes(10), ct);
                }
                finally { s.Line -= onLine; }
            }
            job.Set("world", "done", "Spawn area ready", 1);

            cur = "connect"; job.Set("connect", "now");
            job.LanAddress = $"{LanIp()}:{s.Info.Port}";
            if (req.SkipConnect) job.Set("connect", "skipped", "On this network only");
            else await Connect(job, s, ct);

            // Hand the server over to its agent, which runs it from now on (and brings it back after a reboot).
            await s.Stop(TimeSpan.FromSeconds(60));
            s.Info.Ready = true; ServerManager.Save(s);
            Agents.Adopt(s, running: true);
            await WaitRunning(s, ct);
            job.Address = s.Info.PublicAddress ?? job.LanAddress;
            job.State = "done";
        }
        catch (Exception e)
        {
            job.State = "error";
            job.Error = e is StepError se ? se.Message : e is OperationCanceledException ? "Stopped" : $"{e.GetType().Name}: {e.Message}";
            job.Set(cur, "error", job.Error);
            Console.Error.WriteLine($"Job {job.Id} failed at {cur}: {e}");
        }
    }

    /// <summary>playit.gg: ask for approval once per machine, then make a tunnel. The person can choose LAN only instead.</summary>
    internal static async Task Connect(Job job, ServerProcess s, CancellationToken ct)
    {
        try
        {
            if (Playit.Secret == null)
            {
                var claim = Playit.NewClaim();
                job.Set("connect", "needs-user", "Approve in your browser");
                job.Step("connect").Url = claim.Url;
                job.ConnectChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var claimTask = Playit.WaitForClaim(claim, st => { if (st == "WaitingForUser") job.Step("connect").Detail = "Waiting for you to approve"; }, ct);
                var first = await Task.WhenAny(claimTask, job.ConnectChoice.Task);
                if (first == job.ConnectChoice.Task) { job.Set("connect", "skipped", "On this network only"); return; }
                await claimTask;
                job.Step("connect").Url = null;
            }
            job.Set("connect", "now", "Making your address");
            await Playit.EnsureDaemon(ct);
            s.Info.PublicAddress = await Playit.EnsureTunnel(s, ct);
            ServerManager.Save(s);
            await Packs.Refresh(s, ct);
            if (s.Info.BedrockPort > 0)
            {
                try { s.Info.BedrockAddress = await Playit.EnsureTunnel(s, s.Info.BedrockPort, bedrock: true, ct); ServerManager.Save(s); }
                catch (Exception e) { Console.Error.WriteLine($"playit bedrock: {e.Message}"); }
            }
            job.Set("connect", "done", "Address ready", 1);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Not fatal: the server works on this network; the app shows other ways.
            job.Set("connect", "skipped", $"Couldn't make a public address: {e.Message}");
            Console.Error.WriteLine($"playit: {e}");
        }
    }

    internal static async Task WaitRunning(ServerProcess s, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddMinutes(4);
        while (DateTime.UtcNow < until)
        {
            try { if ((await Agents.Get(s.Info.Id, "/api/status", ct))?["state"]?.ToString() is "Running" or "running") return; } catch { }
            await Task.Delay(1500, ct);
        }
        throw new StepError("The server didn't come back after setup. See the server log for details");
    }

    public static bool ChooseLanOnly(string jobId) => Get(jobId)?.ConnectChoice?.TrySetResult("lan") ?? false;

    internal static string Tail(ServerProcess s) => string.Join("\n", s.Log.TakeLast(25));

    public static string LanIp()
    {
        try
        {
            using var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            sock.Connect("192.0.2.1", 65530); // no packets sent; picks the LAN interface
            return ((IPEndPoint)sock.LocalEndPoint!).Address.ToString();
        }
        catch { return "localhost"; }
    }

}
