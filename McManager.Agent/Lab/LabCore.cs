using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent.Lab;

/// <summary>
/// One heavy job at a time across the agent: a Test lab run and an update test/apply must never
/// overlap (both boot extra servers or stop the live one).
/// </summary>
public class JobGate
{
    private readonly object _g = new();
    public string? Current { get; private set; }

    /// <summary>The lab stopped the live server for an accurate test; the scheduler must not restart it.</summary>
    public bool LiveStoppedByLab { get; set; }

    public bool TryEnter(string name)
    {
        lock (_g)
        {
            if (Current != null) return false;
            Current = name;
            return true;
        }
    }

    public void Exit(string name)
    {
        lock (_g) if (Current == name) Current = null;
    }

    /// <summary>Waits until the gate is free, then takes it.</summary>
    public async Task EnterAsync(string name, Action<string>? waiting, CancellationToken ct)
    {
        var told = false;
        while (!TryEnter(name))
        {
            if (!told) { waiting?.Invoke(Current ?? "another job"); told = true; }
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }
}

/// <summary>Everything a lab test may use, bundled so test classes stay small.</summary>
public class LabServices(AgentConfig cfg, SettingsStore settings, ServerControl server, RconClient rcon, ConsoleLog console,
    PlayerService players, WorldService world, MonitorService monitor, ModService mods, Modrinth modrinth,
    BackupService backups, Notifier notifier, ActivityLog activity, JobGate jobs, CrashReports crashes)
{
    public AgentConfig Cfg { get; } = cfg;
    public SettingsStore Settings { get; } = settings;
    public ServerControl Server { get; } = server;
    public RconClient Rcon { get; } = rcon;
    public ConsoleLog Console { get; } = console;
    public PlayerService Players { get; } = players;
    public WorldService World { get; } = world;
    public MonitorService Monitor { get; } = monitor;
    public ModService Mods { get; } = mods;
    public Modrinth Modrinth { get; } = modrinth;
    public BackupService Backups { get; } = backups;
    public Notifier Notifier { get; } = notifier;
    public ActivityLog Activity { get; } = activity;
    public JobGate Jobs { get; } = jobs;
    public CrashReports Crashes { get; } = crashes;

    /// <summary>Set by LabService (for tests that compare with earlier reports).</summary>
    public LabService? Lab { get; set; }

    public bool LiveReady => Server.ActiveState == "active" && Console.DoneSinceStart;
    public string ServerDir => Cfg.ServerDir;
    public PropertiesFile LiveProps => PropertiesFile.Load(Path.Combine(Cfg.ServerDir, "server.properties"));
    public string LevelName => LiveProps.Get("level-name") ?? "world";
}

public interface ILabTest
{
    LabTestInfo Info { get; }
    Task RunAsync(LabRun run);
}

/// <summary>Thrown to stop a run for a reason the user should see (e.g. someone joined the live server).</summary>
public class LabAbortException(string message) : Exception(message);

/// <summary>State and helpers for one test run: progress, log, options, live chart points, guards.</summary>
public sealed class LabRun
{
    private readonly object _g = new();
    public LabServices S { get; }
    public ILabTest Test { get; }
    public LabRunStatus Status { get; }
    public LabReport Report { get; }
    public Dictionary<string, string> Options { get; }
    public bool Forced { get; }
    public string WorkDir { get; }
    public CancellationTokenSource Cts { get; } = new();
    public CancellationToken Ct => Cts.Token;
    public string? AbortReason { get; set; }
    /// <summary>Started by the weekly schedule rather than from the app.</summary>
    public bool Scheduled { get; set; }
    /// <summary>Called if the run is stopped early, so a test can still write up what it measured.</summary>
    public Action? PartialReport { get; set; }

    public LabRun(LabServices s, ILabTest test, LabRunRequest req)
    {
        S = s;
        Test = test;
        Forced = req.Force;
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + test.Info.Id;
        WorkDir = Path.Combine(AgentConfig.DataDir, "lab", id);
        // Fill in defaults for anything the app didn't send.
        Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in test.Info.Options) Options[o.Key] = o.Default;
        foreach (var (k, v) in req.Options) Options[k] = v;
        Status = new LabRunStatus { RunId = id, TestId = test.Info.Id, Name = test.Info.Name, StartedAt = DateTimeOffset.Now, Phase = "Starting" };
        Report = new LabReport { Id = id, TestId = test.Info.Id, Name = test.Info.Name, StartedAt = DateTimeOffset.Now, Options = new(Options) };
    }

    // ------------------------------------------------------------------ progress / log

    public void Log(string line)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss}  {line}";
        lock (_g)
        {
            Status.Log.Add(stamped);
            if (Status.Log.Count > 300) Status.Log.RemoveRange(0, Status.Log.Count - 300);
            Report.Log.Add(stamped);
            if (Report.Log.Count > 2000) Report.Log.RemoveRange(0, Report.Log.Count - 2000);
        }
        S.Console.Agent("[lab] " + line);
    }

    public void Phase(string phase)
    {
        lock (_g) Status.Phase = phase;
        Log(phase);
    }

    public void Progress(double p)
    {
        p = Math.Clamp(p, 0, 1);
        lock (_g)
        {
            Status.Progress = p;
            var elapsed = DateTimeOffset.Now - Status.StartedAt;
            Status.Eta = p > 0.02 ? DateTimeOffset.Now + TimeSpan.FromSeconds(elapsed.TotalSeconds / p * (1 - p)) : null;
        }
    }

    public void Point(LabPoint pt)
    {
        lock (_g)
        {
            Status.Live.Add(pt);
            if (Status.Live.Count > 400) Status.Live.RemoveRange(0, Status.Live.Count - 400);
        }
    }

    public LabRunStatus Snapshot()
    {
        lock (_g)
            return new LabRunStatus
            {
                RunId = Status.RunId, TestId = Status.TestId, Name = Status.Name, State = Status.State, Phase = Status.Phase,
                Progress = Status.Progress, StartedAt = Status.StartedAt, Eta = Status.Eta, Log = Status.Log.TakeLast(60).ToList(),
                Live = Status.Live.ToList(), ReportId = Status.ReportId,
            };
    }

    // ------------------------------------------------------------------ report helpers

    public void Finding(string severity, string text, string? detail = null) =>
        Report.Findings.Add(new LabFinding { Severity = severity, Text = text, Detail = detail });

    // ------------------------------------------------------------------ options

    public string Opt(string key) => Options.TryGetValue(key, out var v) ? v : "";
    public bool OptBool(string key) => Opt(key).Equals("true", StringComparison.OrdinalIgnoreCase);
    public int OptInt(string key, int def, int min = int.MinValue, int max = int.MaxValue) =>
        int.TryParse(Opt(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : def;
    public double OptDouble(string key, double def) =>
        double.TryParse(Opt(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;

    /// <summary>"1, 2, 4-8" -> [1,2,4,5,6,7,8] (sorted, distinct, clamped).</summary>
    public List<int> OptInts(string key, int min, int max)
    {
        var result = new SortedSet<int>();
        foreach (var part in Opt(key).Split(',', ';', ' '))
        {
            var p = part.Trim();
            if (p.Length == 0) continue;
            var dash = p.IndexOf('-', 1);
            if (dash > 0 && int.TryParse(p[..dash], out var a) && int.TryParse(p[(dash + 1)..], out var b))
                for (var i = Math.Max(min, a); i <= Math.Min(max, b); i++) result.Add(i);
            else if (int.TryParse(p, out var n) && n >= min && n <= max) result.Add(n);
        }
        return result.ToList();
    }

    // ------------------------------------------------------------------ guards

    public bool NeedsEmptyServer => Test.Info.Heavy || Test.Info.UsesSandbox;

    /// <summary>Lower the test server's CPU priority when it was forced to run next to real players.</summary>
    public int Nice => Forced && S.Players.OnlineNames.Count > 0 ? 10 : 0;

    /// <summary>Throws if the run should stop (cancelled, or someone joined the live server).</summary>
    public void Check()
    {
        if (AbortReason != null) throw new LabAbortException(AbortReason);
        Ct.ThrowIfCancellationRequested();
    }

    public async Task Delay(TimeSpan t)
    {
        try { await Task.Delay(t, Ct); }
        catch (OperationCanceledException) when (AbortReason != null) { throw new LabAbortException(AbortReason); }
        Check();
    }

    // ------------------------------------------------------------------ machine facts

    public static double MemAvailableMb()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
                if (line.StartsWith("MemAvailable:")) return long.Parse(Regex.Match(line, @"\d+").Value) / 1024.0;
        }
        catch { }
        return 0;
    }

    public static double DiskFreeGb(string path)
    {
        try { return new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace / 1073741824.0; }
        catch { return 0; }
    }

    /// <summary>The live server's JVM options (everything before -jar), from the running process or the unit file.</summary>
    public List<string> LiveJvmArgs()
    {
        try
        {
            if (S.Server.Pid is int pid && File.Exists($"/proc/{pid}/cmdline"))
            {
                var argv = File.ReadAllText($"/proc/{pid}/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var jar = Array.IndexOf(argv, "-jar");
                if (jar > 0) return argv[1..jar].ToList();
            }
            var r = Shell.RunAsync("systemctl", new[] { "show", "-p", "ExecStart", S.Cfg.ServiceName }, timeout: TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            var m = Regex.Match(r.StdOut, @"argv\[\]=(.*?) ;");
            if (m.Success)
            {
                var parts = m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var jar = Array.IndexOf(parts, "-jar");
                if (jar > 0) return parts[1..jar].ToList();
            }
        }
        catch { }
        return new List<string> { "-Xms2G", "-Xmx4G" };
    }

    public static double? ParseHeapMb(IEnumerable<string> jvm, string flag)
    {
        foreach (var a in jvm)
        {
            var m = Regex.Match(a, $@"^{flag}(\d+)([kKmMgG]?)$");
            if (!m.Success) continue;
            var n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return m.Groups[2].Value.ToUpperInvariant() switch { "K" => n / 1024, "M" => n, "G" => n * 1024, _ => n / 1048576 };
        }
        return null;
    }

    /// <summary>
    /// JVM options for a sandbox: the live ones, with the heap capped to what the machine can spare
    /// right now (so a test can never push the live server into swap). Returns the heap actually used.
    /// </summary>
    public (List<string> Args, double XmxMb, string? Note) SandboxJvm(List<string> baseArgs, double reserveMb = 2500)
    {
        var args = baseArgs.Where(a => !a.StartsWith("-Xmx") && !a.StartsWith("-Xms") && a != "-XX:+AlwaysPreTouch").ToList();
        var wantMax = ParseHeapMb(baseArgs, "-Xmx") ?? 4096;
        var wantMin = ParseHeapMb(baseArgs, "-Xms") ?? Math.Min(1024, wantMax);
        var budget = MemAvailableMb() - reserveMb;
        string? note = null;
        var max = wantMax;
        if (budget < wantMax)
        {
            max = Math.Max(1024, Math.Floor(budget / 512) * 512);
            note = $"Test servers ran with a {max / 1024:0.#} GB heap instead of {wantMax / 1024:0.#} GB because that's all the memory the machine could spare while the live server runs.";
        }
        var min = Math.Min(wantMin, max);
        args.Insert(0, $"-Xmx{(int)max}M");
        args.Insert(0, $"-Xms{(int)min}M");
        return (args, max, note);
    }

    // ------------------------------------------------------------------ typical player counts

    /// <summary>(peak, typical) players over the last 7 days from the monitor's history.</summary>
    public (int Peak, int Typical) PlayerHistory()
    {
        var h = S.Monitor.History(7 * 24 * 60);
        var peak = h.Count > 0 ? h.Max(x => x.Players) : 0;
        var busy = h.Where(x => x.Players > 0).Select(x => x.Players).OrderBy(x => x).ToList();
        var typical = busy.Count > 0 ? busy[(int)Math.Min(busy.Count - 1, Math.Floor(busy.Count * 0.9))] : 0;
        return (Math.Max(peak, S.Players.OnlineNames.Count), typical);
    }
}

/// <summary>Formatting helpers shared by reports.</summary>
public static class LabFmt
{
    public static string Ms(double? v) => v is double d ? $"{d:0.0} ms" : "-";
    public static string Pct(double v) => $"{v:0}%";
    public static string Mb(double mb) => mb >= 1024 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";
    public static string Dur(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{t.TotalSeconds:0} s";
    public static string Inv(double v, string fmt = "0.##") => v.ToString(fmt, CultureInfo.InvariantCulture);
    public static LabCell C(string text, string? sev = null, string? tip = null) => new() { Text = text, Severity = sev, Tooltip = tip };
}
