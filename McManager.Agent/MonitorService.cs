using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// The heartbeat: every 2 s refreshes systemd state and process stats; every 5 s asks the server
/// for tick timings (/tick query); every 10 s reconciles the player list; every 15 s reads JVM heap
/// via jcmd. Keeps 1 h of 2-second samples and 7 days of 1-minute averages (persisted). Also the
/// crash detector and the low-TPS alarm.
/// </summary>
public partial class MonitorService : BackgroundService
{
    private readonly AgentConfig _cfg;
    private readonly ServerControl _server;
    private readonly RconClient _rcon;
    private readonly ConsoleLog _console;
    private readonly PlayerService _players;
    private readonly Notifier _notifier;
    private readonly SettingsStore _settings;
    private readonly CrashReports _crashes;

    private readonly object _gate = new();
    private readonly LinkedList<MetricsSample> _recent = new();
    private readonly LinkedList<MetricsSample> _longTerm;
    private readonly List<MetricsSample> _minuteBucket = new();
    private readonly string _historyPath;
    // 10-minute averages kept for 30 days, for the month view (the 1-minute history keeps 7 days).
    private readonly LinkedList<MetricsSample> _month;
    private readonly List<MetricsSample> _tenBucket = new();
    private readonly string _monthPath;
    private DateTime _lastHistorySave = DateTime.UtcNow;

    private static readonly int Cores = Environment.ProcessorCount;
    private long _lastProcTicks, _lastSysTotal, _lastSysIdle;
    private int? _lastPid;
    private DateTime _lastProcSample;

    private double? _mspt, _p50, _p95, _p99, _tps;
    private double? _heapUsed, _heapCommitted, _heapMax;
    private int _tick;
    private string _lastActiveState = "unknown";
    private readonly List<DateTimeOffset> _crashTimes = new();
    private int _slowSamples;
    private DateTime _lastLowTpsAlert = DateTime.MinValue;

    public MetricsSample? Latest { get; private set; }
    public double? Mspt => _mspt;
    public double? Tps => _tps;

    private readonly ActivityLog _activity;
    private readonly WorldService _world;
    private DateTimeOffset? _bootStarted;

    public MonitorService(AgentConfig cfg, ServerControl server, RconClient rcon, ConsoleLog console,
        PlayerService players, Notifier notifier, SettingsStore settings, CrashReports crashes,
        ActivityLog activity, WorldService world)
    {
        _activity = activity;
        _world = world;
        console.ServerBooting += () => _bootStarted = DateTimeOffset.Now;
        _cfg = cfg;
        _server = server;
        _rcon = rcon;
        _console = console;
        _players = players;
        _notifier = notifier;
        _settings = settings;
        _crashes = crashes;
        _historyPath = Path.Combine(cfg.StateDir, "metrics-history.json");
        _longTerm = new LinkedList<MetricsSample>(JsonFile.Load<List<MetricsSample>>(_historyPath)
            .Where(s => s.T > DateTimeOffset.Now.AddDays(-7)));
        _monthPath = Path.Combine(cfg.StateDir, "metrics-month.json");
        var month = JsonFile.Load<List<MetricsSample>>(_monthPath).Where(s => s.T > DateTimeOffset.Now.AddDays(-30)).ToList();
        if (month.Count == 0 && _longTerm.Count > 0) // first run with this feature: start from the week we have
            month = _longTerm.GroupBy(s => s.T.ToUnixTimeSeconds() / 600).Select(g => Average(g.ToList())).ToList();
        _month = new LinkedList<MetricsSample>(month);
        _crashTimes.AddRange(JsonFile.Load<List<DateTimeOffset>>(Path.Combine(cfg.StateDir, "crashes.json")));

        console.ServerDone += () =>
        {
            _server.ExpectedDowntime = false;
            _console.Agent("Server is up (Done).");
            var took = _bootStarted is DateTimeOffset b ? $" in {(DateTimeOffset.Now - b).TotalSeconds:0} s" : "";
            _activity.Add("server", "good", $"Server online{took}");
        };
        players.Joined += name =>
        {
            if (_settings.Current.NotifyOnJoin)
                _ = _notifier.SendAsync("Player joined", $"{name} joined the server", 2, new[] { "video_game" });
        };
    }

    public int CrashesLast24h
    {
        get { lock (_gate) return _crashTimes.Count(t => t > DateTimeOffset.Now.AddDays(-1)); }
    }

    public List<MetricsSample> History(int minutes)
    {
        lock (_gate)
        {
            var since = DateTimeOffset.Now.AddMinutes(-minutes);
            if (minutes > 7 * 24 * 60)
            {
                var firstMinute = _longTerm.First?.Value.T ?? DateTimeOffset.MaxValue;
                var list = _month.Where(s => s.T >= since && s.T < firstMinute).ToList();
                list.AddRange(_longTerm);
                return list;
            }
            if (minutes > 60) return _longTerm.Where(s => s.T >= since).ToList();
            // Fine-grained samples are in memory only; after an agent restart, fill the start of the
            // window from the persisted 1-minute averages so charts aren't empty.
            var recent = _recent.Where(s => s.T >= since).ToList();
            var firstRecent = recent.Count > 0 ? recent[0].T : DateTimeOffset.MaxValue;
            var older = _longTerm.Where(s => s.T >= since && s.T < firstRecent).ToList();
            older.AddRange(recent);
            return older;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(1500, ct);
        while (!ct.IsCancellationRequested)
        {
            var started = DateTime.UtcNow;
            try { await TickAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"monitor: {ex}"); }
            var elapsed = DateTime.UtcNow - started;
            var wait = TimeSpan.FromSeconds(2) - elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        _tick++;
        await _server.RefreshAsync();
        DetectCrash();

        var up = _server.ActiveState == "active";
        var ready = up && _console.DoneSinceStart;

        if (ready && _tick % 5 == 0) await _players.ReconcileAsync(ct);
        if (!up) _players.ServerStopped();
        if (ready && _tick % 3 == 0 && !_console.Paused) await SampleTickTimesAsync(ct);
        if (!ready) { _mspt = _p50 = _p95 = _p99 = _tps = null; }
        if (up && _server.Pid is int pid && (_tick % 8 == 1 || _heapUsed == null)) await SampleHeapAsync(pid, ct);
        if (!up) _heapUsed = _heapCommitted = _heapMax = null;

        var sample = new MetricsSample
        {
            T = DateTimeOffset.Now,
            Mspt = _mspt, P50 = _p50, P95 = _p95, P99 = _p99,
            Tps = _console.Paused && ready ? null : _tps,
            Paused = _console.Paused && ready,
            Players = _players.OnlineNames.Count,
            HeapUsedMb = _heapUsed, HeapCommittedMb = _heapCommitted, HeapMaxMb = _heapMax,
            Entities = _world.TotalEntities,
            ItemEntities = _world.ItemEntities,
        };
        SampleProcess(sample, up ? _server.Pid : null);
        SampleSystem(sample);
        Latest = sample;
        CheckLowTps(sample);

        lock (_gate)
        {
            _recent.AddLast(sample);
            while (_recent.Count > 1800) _recent.RemoveFirst();
            _minuteBucket.Add(sample);
            if (_minuteBucket.Count > 0 && sample.T - _minuteBucket[0].T >= TimeSpan.FromMinutes(1))
            {
                var avg = Average(_minuteBucket);
                _longTerm.AddLast(avg);
                _minuteBucket.Clear();
                _tenBucket.Add(avg);
                if (avg.T - _tenBucket[0].T >= TimeSpan.FromMinutes(10))
                {
                    _month.AddLast(Average(_tenBucket));
                    _tenBucket.Clear();
                    while (_month.Count > 0 && _month.First!.Value.T < DateTimeOffset.Now.AddDays(-30)) _month.RemoveFirst();
                }
                while (_longTerm.Count > 0 && _longTerm.First!.Value.T < DateTimeOffset.Now.AddDays(-7)) _longTerm.RemoveFirst();
            }
        }
        if (DateTime.UtcNow - _lastHistorySave > TimeSpan.FromMinutes(10))
        {
            _lastHistorySave = DateTime.UtcNow;
            SaveHistory();
        }
    }

    public void SaveHistory()
    {
        List<MetricsSample> copy, month;
        lock (_gate) { copy = _longTerm.ToList(); month = _month.ToList(); }
        try { JsonFile.Save(_historyPath, copy); } catch { }
        try { JsonFile.Save(_monthPath, month); } catch { }
    }

    private static MetricsSample Average(List<MetricsSample> b)
    {
        static double? Avg(IEnumerable<double?> xs) { var v = xs.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return v.Count > 0 ? v.Average() : null; }
        static double? Max(IEnumerable<double?> xs) { var v = xs.Where(x => x.HasValue).Select(x => x!.Value).ToList(); return v.Count > 0 ? v.Max() : null; }
        var last = b[^1];
        return new MetricsSample
        {
            T = last.T,
            ProcCpu = Avg(b.Select(s => s.ProcCpu)),
            ProcRssMb = Avg(b.Select(s => s.ProcRssMb)),
            HeapUsedMb = Avg(b.Select(s => s.HeapUsedMb)),
            HeapCommittedMb = last.HeapCommittedMb,
            HeapMaxMb = last.HeapMaxMb,
            Threads = last.Threads,
            SysCpu = b.Average(s => s.SysCpu),
            SysMemUsedMb = b.Average(s => s.SysMemUsedMb),
            SysMemTotalMb = last.SysMemTotalMb,
            Load1 = b.Average(s => s.Load1),
            DiskFreeGb = last.DiskFreeGb,
            Mspt = Avg(b.Select(s => s.Mspt)),
            P50 = Avg(b.Select(s => s.P50)),
            P95 = Max(b.Select(s => s.P95)), // worst-case p95 in the minute is what matters for lag
            P99 = Max(b.Select(s => s.P99)),
            Tps = Avg(b.Select(s => s.Tps)),
            Paused = b.All(s => s.Paused),
            Players = b.Max(s => s.Players),
            Entities = b.LastOrDefault(s => s.Entities != null)?.Entities,
            ItemEntities = b.LastOrDefault(s => s.ItemEntities != null)?.ItemEntities,
        };
    }

    // ---------------- tick timings ----------------

    [GeneratedRegex(@"Average time per tick:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)]
    private static partial Regex AvgRx();
    [GeneratedRegex(@"P50:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)]
    private static partial Regex P50Rx();
    [GeneratedRegex(@"P95:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)]
    private static partial Regex P95Rx();
    [GeneratedRegex(@"P99:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)]
    private static partial Regex P99Rx();
    [GeneratedRegex(@"Target tick rate:?\s*([\d.,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex RateRx();

    private static double? Num(Regex rx, string s)
    {
        var m = rx.Match(s);
        return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private async Task SampleTickTimesAsync(CancellationToken ct)
    {
        var resp = await _rcon.TrySendAsync("tick query", ct);
        if (resp == null) return;
        _mspt = Num(AvgRx(), resp);
        _p50 = Num(P50Rx(), resp);
        _p95 = Num(P95Rx(), resp);
        _p99 = Num(P99Rx(), resp);
        var rate = Num(RateRx(), resp) ?? 20;
        var budget = 1000.0 / rate;
        _tps = _mspt is double m ? Math.Round(Math.Min(rate, rate * budget / Math.Max(m, budget)), 2) : null;
    }

    // ---------------- JVM heap ----------------

    [GeneratedRegex(@"used (\d+)([KMG])", RegexOptions.IgnoreCase)]
    private static partial Regex UsedRx();
    [GeneratedRegex(@"committed (\d+)([KMG])|capacity (\d+)([KMG])", RegexOptions.IgnoreCase)]
    private static partial Regex CommittedRx();
    [GeneratedRegex(@"-Xmx(\d+)([kmgKMG])")]
    private static partial Regex XmxRx();

    private static double ToMb(string n, string unit) => double.Parse(n, CultureInfo.InvariantCulture) * unit.ToUpperInvariant() switch
    {
        "K" => 1.0 / 1024, "M" => 1, "G" => 1024, _ => 1.0 / (1024 * 1024),
    };

    private async Task SampleHeapAsync(int pid, CancellationToken ct)
    {
        try
        {
            if (_heapMax == null)
            {
                var cmdline = OperatingSystem.IsLinux() ? File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ') : string.Join(' ', _cfg.JavaArgs);
                var x = XmxRx().Match(cmdline);
                if (x.Success) _heapMax = ToMb(x.Groups[1].Value, x.Groups[2].Value);
            }
            var r = await Shell.RunAsync("jcmd", new[] { pid.ToString(), "GC.heap_info" }, timeout: TimeSpan.FromSeconds(10), ct: ct);
            if (!r.Ok) return;
            var u = UsedRx().Match(r.StdOut);
            if (u.Success) _heapUsed = ToMb(u.Groups[1].Value, u.Groups[2].Value);
            var c = CommittedRx().Match(r.StdOut);
            if (c.Success)
                _heapCommitted = c.Groups[1].Success ? ToMb(c.Groups[1].Value, c.Groups[2].Value) : ToMb(c.Groups[3].Value, c.Groups[4].Value);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // jcmd missing or attach refused - heap just stays blank.
        }
    }

    // ---------------- /proc ----------------

    private void SampleProcess(MetricsSample s, int? pid)
    {
        if (pid is not int p)
        {
            _lastPid = null;
            return;
        }
        if (!OperatingSystem.IsLinux()) { SampleProcessPortable(s, p); return; }
        try
        {
            var stat = File.ReadAllText($"/proc/{p}/stat");
            var rest = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            var ticks = long.Parse(rest[11]) + long.Parse(rest[12]);
            s.Threads = int.Parse(rest[17]);
            var now = DateTime.UtcNow;
            if (_lastPid == p)
            {
                var secs = (now - _lastProcSample).TotalSeconds;
                if (secs > 0) s.ProcCpu = Math.Round((ticks - _lastProcTicks) / 100.0 / secs / Cores * 100, 1);
            }
            _lastPid = p;
            _lastProcTicks = ticks;
            _lastProcSample = now;

            foreach (var line in File.ReadLines($"/proc/{p}/status"))
            {
                if (!line.StartsWith("VmRSS:")) continue;
                s.ProcRssMb = Math.Round(long.Parse(Regex.Match(line, @"\d+").Value) / 1024.0, 1);
                break;
            }
        }
        catch { _lastPid = null; }
    }

    /// <summary>Windows/macOS: CPU and memory of the Java process through System.Diagnostics.</summary>
    private void SampleProcessPortable(MetricsSample s, int p)
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(p);
            var ticks = proc.TotalProcessorTime.Ticks;
            var now = DateTime.UtcNow;
            if (_lastPid == p)
            {
                var secs = (now - _lastProcSample).TotalSeconds;
                if (secs > 0) s.ProcCpu = Math.Round((ticks - _lastProcTicks) / (double)TimeSpan.TicksPerSecond / secs / Cores * 100, 1);
            }
            _lastPid = p; _lastProcTicks = ticks; _lastProcSample = now;
            s.Threads = proc.Threads.Count;
            s.ProcRssMb = Math.Round(proc.WorkingSet64 / 1048576.0, 1);
        }
        catch { _lastPid = null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExt; }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemStatus m);

    private void SampleSystemWindows(MetricsSample s)
    {
        try
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                var total = kernel + user; // kernel time includes idle time
                if (_lastSysTotal > 0 && total > _lastSysTotal)
                    s.SysCpu = Math.Round(100.0 * (1 - (double)(idle - _lastSysIdle) / (total - _lastSysTotal)), 1);
                _lastSysTotal = total; _lastSysIdle = idle;
            }
            var m = new MemStatus { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemStatus>() };
            if (GlobalMemoryStatusEx(ref m))
            {
                s.SysMemTotalMb = Math.Round(m.TotalPhys / 1048576.0);
                s.SysMemUsedMb = Math.Round((m.TotalPhys - m.AvailPhys) / 1048576.0);
            }
            s.DiskFreeGb = Math.Round(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_cfg.ServerDir))!).AvailableFreeSpace / 1073741824.0, 1);
        }
        catch { }
    }

    private void SampleSystem(MetricsSample s)
    {
        if (OperatingSystem.IsWindows()) { SampleSystemWindows(s); return; }
        try
        {
            var cpu = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(long.Parse).ToArray();
            var idle = cpu[3] + (cpu.Length > 4 ? cpu[4] : 0);
            var total = cpu.Sum();
            if (_lastSysTotal > 0 && total > _lastSysTotal)
                s.SysCpu = Math.Round(100.0 * (1 - (double)(idle - _lastSysIdle) / (total - _lastSysTotal)), 1);
            _lastSysTotal = total;
            _lastSysIdle = idle;

            long memTotal = 0, memAvail = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (line.StartsWith("MemTotal:")) memTotal = long.Parse(Regex.Match(line, @"\d+").Value);
                else if (line.StartsWith("MemAvailable:")) memAvail = long.Parse(Regex.Match(line, @"\d+").Value);
            }
            s.SysMemTotalMb = Math.Round(memTotal / 1024.0);
            s.SysMemUsedMb = Math.Round((memTotal - memAvail) / 1024.0);
            s.Load1 = double.Parse(File.ReadAllText("/proc/loadavg").Split(' ')[0], CultureInfo.InvariantCulture);
            s.DiskFreeGb = Math.Round(new DriveInfo(_cfg.ServerDir).AvailableFreeSpace / 1073741824.0, 1);
        }
        catch { }
    }

    // ---------------- alerts ----------------

    private void DetectCrash()
    {
        var prev = _lastActiveState;
        var now = _server.ActiveState;
        _lastActiveState = now;
        if (prev == now) return;

        // systemd's Restart=on-failure shows as active -> activating(auto-restart) quickly. A clean
        // stop by someone else (exit 0 / SIGTERM 143 -> inactive) is not a crash.
        var cleanStop = now == "inactive" && _server.ExecMainStatus is 0 or 143;
        if (prev == "active" && now != "active" && now != "deactivating" && !cleanStop && !_server.ExpectedDowntime)
        {
            var report = _crashes.Newest(TimeSpan.FromMinutes(5));
            var detail = report != null ? $"\nCrash report: {report.Name}\n{report.Summary}" : "";
            var tail = string.Join("\n", _console.RecentLogLines(4));
            _console.Error($"Server went down unexpectedly (systemd: {now}).{detail}");
            _activity.Add("crash", "bad", "Server crashed", report != null ? $"{report.Name}: {report.Summary}" : $"systemd state: {now}");
            lock (_gate)
            {
                _crashTimes.Add(DateTimeOffset.Now);
                _crashTimes.RemoveAll(t => t < DateTimeOffset.Now.AddDays(-7));
                try { JsonFile.Save(Path.Combine(_cfg.StateDir, "crashes.json"), _crashTimes); } catch { }
            }
            if (_settings.Current.NotifyOnCrash)
                _ = _notifier.SendAsync("Minecraft server crashed",
                    $"The server stopped unexpectedly (state: {now}). systemd will try to restart it.{detail}\n\nLast log lines:\n{tail}",
                    5, new[] { "rotating_light" });
        }
    }

    private void CheckLowTps(MetricsSample s)
    {
        var st = _settings.Current;
        if (!st.NotifyOnLowTps || s.Mspt is not double m || s.Paused) { _slowSamples = 0; return; }
        if (m > st.LowTpsMsptThreshold) _slowSamples++;
        else _slowSamples = 0;
        // ~30 s of sustained lag (samples refresh every 6 s; this runs every 2 s).
        if (_slowSamples >= 15 && DateTime.UtcNow - _lastLowTpsAlert > TimeSpan.FromMinutes(30))
        {
            _lastLowTpsAlert = DateTime.UtcNow;
            _activity.Add("alert", "warn", $"Sustained lag: {m:0.0} ms/tick", $"{s.Players} player(s) online, P95 {s.P95:0.0} ms, {s.Entities?.ToString() ?? "?"} entities ({s.ItemEntities?.ToString() ?? "?"} items)");
            _ = _notifier.SendAsync("Server is lagging",
                $"Average tick time {m:0.0} ms (TPS {s.Tps:0.0}) for 30+ seconds with {s.Players} player(s) online. P95: {s.P95:0.0} ms.",
                3, new[] { "snail" });
        }
    }
}
