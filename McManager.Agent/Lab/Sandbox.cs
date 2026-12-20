using System.Diagnostics;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent.Lab;

/// <summary>
/// A throwaway copy of the live server for lab tests: same jars, configs and (a snapshot of the)
/// world, on spare ports with its own RCON, never touching the live server's files. Optional extra
/// mods (Carpet for fake players, Chunky for pre-generation) are added only to the copy.
/// </summary>
public sealed partial class Sandbox : IAsyncDisposable
{
    public class Spec
    {
        /// <summary>Snapshot the live world into the copy (otherwise the copy has no world at all).</summary>
        public bool CopyWorld { get; set; } = true;
        /// <summary>Use the world from this backup archive instead of the live one (fire drill).</summary>
        public string? WorldFromBackup { get; set; }
        public bool EnsureCarpet { get; set; }
        public bool EnsureChunky { get; set; }
        public HashSet<string> DisableModIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Extra free disk (GB) the test needs on top of the copy itself.</summary>
        public double ExtraDiskGb { get; set; } = 3;
    }

    private readonly LabRun _run;
    public string Root { get; }
    public string ServerDir { get; }
    public string LevelName { get; private set; } = "world";
    public int GamePort { get; private set; }
    public int BedrockPort { get; private set; }
    public int RconPort { get; private set; }
    public RconClient Rcon { get; private set; } = null!;
    public List<string> JvmArgs { get; set; } = new() { "-Xms1G", "-Xmx4G" };
    public double XmxMb => LabRun.ParseHeapMb(JvmArgs, "-Xmx") ?? 4096;
    /// <summary>Mods that were added to / disabled in the copy (for the report).</summary>
    public List<string> Changes { get; } = new();

    private Process? _proc;
    private readonly LinkedList<string> _tail = new();
    private readonly object _tailGate = new();
    private StreamWriter? _log;
    private TaskCompletionSource<double>? _done;
    private Stopwatch _bootWatch = new();
    public event Action<string>? Line;
    public bool OutOfMemory { get; private set; }
    public int Boots { get; private set; }
    public int? Pid => _proc is { HasExited: false } p ? p.Id : null;
    public bool Running => _proc is { HasExited: false };
    public string LogPath => Path.Combine(Root, "sandbox.log");

    private Sandbox(LabRun run)
    {
        _run = run;
        Root = Path.Combine(run.WorkDir, "sandbox");
        ServerDir = Path.Combine(Root, "server");
    }

    // =====================================================================================
    // create
    // =====================================================================================

    public static async Task<Sandbox> CreateAsync(LabRun run, Spec spec)
    {
        var sb = new Sandbox(run);
        try
        {
            await sb.BuildAsync(spec);
            return sb;
        }
        catch
        {
            await sb.DisposeAsync();
            throw;
        }
    }

    private async Task BuildAsync(Spec spec)
    {
        var s = _run.S;
        var ct = _run.Ct;
        var src = s.ServerDir;
        LevelName = s.LevelName;
        var worldBytes = spec.CopyWorld && spec.WorldFromBackup == null ? UpdateService.DirSize(Path.Combine(src, LevelName)) : 0;
        var backupBytes = spec.WorldFromBackup != null ? new FileInfo(spec.WorldFromBackup).Length * 3 : 0;
        var needGb = (worldBytes + backupBytes) / 1073741824.0 + spec.ExtraDiskGb + 1;
        var freeGb = LabRun.DiskFreeGb(AgentConfig.DataDir);
        if (freeGb < needGb) throw new LabAbortException($"Not enough free disk for a test copy: need about {needGb:0.0} GB, {freeGb:0.0} GB free.");

        _run.Phase("Making a test copy of the server");
        await Shell.RemoveAsync(Root, ct);
        Directory.CreateDirectory(ServerDir);
        _log = new StreamWriter(LogPath) { AutoFlush = true };

        foreach (var entry in Directory.EnumerateFileSystemEntries(src))
        {
            var name = Path.GetFileName(entry);
            if (UpdateService.SkipTopLevel.Contains(name) || name == LevelName || name.EndsWith(".tmp") || name.EndsWith(".restoring-old")) continue;
            await Shell.CopyAsync(entry, Path.Combine(ServerDir, name), ct);
        }

        var world = Path.Combine(ServerDir, LevelName);
        if (spec.WorldFromBackup != null)
        {
            await ExtractWorldAsync(spec.WorldFromBackup, world);
        }
        else if (spec.CopyWorld)
        {
            _run.Log($"Snapshotting the world ({worldBytes / 1048576.0:0} MB)...");
            var held = false;
            try
            {
                if (s.LiveReady)
                {
                    held = await s.Rcon.TrySendAsync("save-off", ct) != null;
                    await s.Rcon.TrySendAsync("save-all flush", ct);
                    await Task.Delay(1500, ct);
                }
                await Shell.CopyAsync(Path.Combine(src, LevelName), world, ct);
            }
            finally
            {
                if (held) await s.Rcon.TrySendAsync("save-on", CancellationToken.None);
            }
        }
        if (File.Exists(Path.Combine(world, "session.lock"))) File.Delete(Path.Combine(world, "session.lock"));

        // ---- mods
        var modsDir = Path.Combine(ServerDir, "mods");
        foreach (var m in s.Mods.ScanLocal(modsDir).Where(m => m.Info.Enabled && spec.DisableModIds.Contains(m.Info.ModId)))
        {
            File.Move(m.Path, m.Path + ".disabled");
            Changes.Add($"{m.Info.Name} disabled in the test copy");
        }
        if (spec.EnsureCarpet) await EnsureModAsync("carpet", "carpet", "Carpet (fake players)");
        if (spec.EnsureChunky) await EnsureModAsync("chunky", "chunky", "Chunky (pre-generation)");

        // ---- isolate: ports, RCON, no whitelist, never pause
        var live = s.LiveProps;
        var livePort = int.TryParse(live.Get("server-port"), out var lp) ? lp : 25565;
        GamePort = UpdateService.FreeTcpPort(25620, livePort);
        RconPort = UpdateService.FreeTcpPort(GamePort + 1, livePort);
        BedrockPort = UpdateService.FreeUdpPort(19160);
        var password = AgentConfig.RandomToken(18);
        SetProperties(new Dictionary<string, string>
        {
            ["server-port"] = GamePort.ToString(),
            ["query.port"] = GamePort.ToString(),
            ["enable-query"] = "false",
            ["enable-rcon"] = "true",
            ["rcon.port"] = RconPort.ToString(),
            ["rcon.password"] = password,
            ["broadcast-rcon-to-ops"] = "false",
            ["broadcast-console-to-ops"] = "false",
            ["management-server-enabled"] = "false",
            ["motd"] = "[McManager test lab - not the real server]",
            ["white-list"] = "false",
            ["enforce-whitelist"] = "false",
            ["max-players"] = "250",
            ["pause-when-empty-seconds"] = "-1",
            ["level-name"] = LevelName,
        });
        UpdateService.RewritePorts(Path.Combine(ServerDir, "config"), livePort, GamePort, BedrockPort);
        Rcon = new RconClient("127.0.0.1", RconPort, password);
        _run.Log($"Test copy ready on port {GamePort} (RCON {RconPort}, Bedrock {BedrockPort})");
    }

    private async Task EnsureModAsync(string modId, string slug, string label)
    {
        var s = _run.S;
        var modsDir = Path.Combine(ServerDir, "mods");
        var mods = s.Mods.ScanLocal(modsDir);
        if (mods.Any(m => m.Info.Enabled && m.Info.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase))) return;
        var disabled = mods.FirstOrDefault(m => !m.Info.Enabled && m.Info.ModId.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (disabled != null)
        {
            File.Move(disabled.Path, disabled.Path[..^".disabled".Length]);
            Changes.Add($"{label}: enabled in the test copy");
            return;
        }
        var (mc, _) = s.Mods.InstalledVersions();
        var versions = await s.Modrinth.ProjectVersionsAsync(slug, "fabric", mc, _run.Ct);
        var pick = s.Mods.PickVersion(versions, allowBetaFallback: true)
                   ?? throw new LabAbortException($"This test needs {label}, but Modrinth has no Fabric build of it for Minecraft {mc} yet.");
        var file = pick.PrimaryFile ?? throw new LabAbortException($"{label} {pick.VersionNumber} has no download");
        await s.Mods.DownloadVerifiedAsync(file, Path.Combine(modsDir, Path.GetFileName(file.Filename)), _run.Ct);
        Changes.Add($"{label} {pick.VersionNumber} added to the test copy only");
        _run.Log($"Added {label} {pick.VersionNumber} to the test copy (your server is unchanged)");
    }

    private async Task ExtractWorldAsync(string archive, string worldDir)
    {
        var ct = _run.Ct;
        var list = await Shell.RunAsync("tar", new[] { "-tzf", archive }, timeout: TimeSpan.FromMinutes(30), ct: ct);
        if (!list.Ok) throw new IOException($"The backup can't be read: {list.StdErr.Trim()}");
        var top = list.StdOut.Split('\n').Select(l => l.Split('/')[0]).Where(x => x.Length > 0).Distinct().ToList();
        var archived = top.Contains(LevelName) && list.StdOut.Contains(LevelName + "/level.dat")
            ? LevelName
            : top.FirstOrDefault(t => list.StdOut.Contains(t + "/level.dat"));
        if (archived == null) throw new IOException("The backup has no world in it (no level.dat)");
        var tmp = Path.Combine(Root, "extract");
        Directory.CreateDirectory(tmp);
        var r = await Shell.RunAsync("tar", new[] { "-xzf", archive, "-C", tmp, archived }, timeout: TimeSpan.FromHours(1), ct: ct);
        if (!r.Ok) throw new IOException($"Extracting the backup failed: {r.Combined}");
        Directory.Move(Path.Combine(tmp, archived), worldDir);
        await Shell.RemoveAsync(tmp, ct);
    }

    // =====================================================================================
    // properties / paths
    // =====================================================================================

    public void SetProperties(Dictionary<string, string> values)
    {
        var p = PropertiesFile.Load(Path.Combine(ServerDir, "server.properties"));
        foreach (var (k, v) in values) p.Set(k, v);
        p.Save();
    }

    public string WorldDir => Path.Combine(ServerDir, LevelName);

    /// <summary>region | entities | poi folder of a dimension (26.x layout, or the legacy one).</summary>
    public static string DimFolder(string worldDir, string dim, string kind = "region")
    {
        var parts = dim.Split(':');
        var modern = Path.Combine(worldDir, "dimensions", parts[0], parts[1], kind);
        if (Directory.Exists(Path.Combine(worldDir, "dimensions"))) return modern;
        return dim switch
        {
            "minecraft:the_nether" => Path.Combine(worldDir, "DIM-1", kind),
            "minecraft:the_end" => Path.Combine(worldDir, "DIM1", kind),
            _ => Path.Combine(worldDir, kind),
        };
    }

    /// <summary>World spawn (x, z) from level.dat (26.x "spawn.pos", or legacy SpawnX/SpawnZ).</summary>
    public static (int X, int Z) WorldSpawn(string worldDir)
    {
        try
        {
            var root = Nbt.ReadFile(Path.Combine(worldDir, "level.dat"));
            if (root.TryGetValue("Data", out var d) && d is Dictionary<string, object?> data)
            {
                if (data.TryGetValue("spawn", out var sp) && sp is Dictionary<string, object?> spawn && spawn.TryGetValue("pos", out var pos) && pos is int[] { Length: 3 } p)
                    return (p[0], p[2]);
                if (Nbt.AsInt(data.GetValueOrDefault("SpawnX")) is int x && Nbt.AsInt(data.GetValueOrDefault("SpawnZ")) is int z)
                    return (x, z);
            }
        }
        catch { }
        return (0, 0);
    }

    // =====================================================================================
    // process
    // =====================================================================================

    [GeneratedRegex(@"\]: Done \(([\d.,]+)s\)!")]
    private static partial Regex DoneRx();

    /// <summary>Boots the copy and waits for "Done". Returns the boot time in seconds.</summary>
    public async Task<double> StartAsync(TimeSpan? timeout = null, int nice = 0)
    {
        if (Running) throw new InvalidOperationException("The test server is already running");
        OutOfMemory = false;
        var psi = new ProcessStartInfo(nice != 0 ? "nice" : "java")
        {
            WorkingDirectory = ServerDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (nice != 0)
        {
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add(nice.ToString());
            psi.ArgumentList.Add("java");
        }
        foreach (var a in JvmArgs) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add("fabric-server-launch.jar");
        psi.ArgumentList.Add("nogui");

        _done = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        _bootWatch = Stopwatch.StartNew();
        _log?.WriteLine($"===== boot {Boots + 1}: java {string.Join(' ', JvmArgs)}");
        var proc = Process.Start(psi) ?? throw new IOException("Could not start java for the test server");
        _proc = proc;
        proc.OutputDataReceived += (_, e) => OnLine(e.Data);
        proc.ErrorDataReceived += (_, e) => OnLine(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var limit = timeout ?? TimeSpan.FromSeconds(Math.Max(300, _run.S.Settings.Current.TestBootTimeoutSeconds));
        var exited = proc.WaitForExitAsync(_run.Ct);
        var first = await Task.WhenAny(_done.Task, exited, Task.Delay(limit, _run.Ct));
        _run.Check();
        if (first == _done.Task)
        {
            Boots++;
            Rcon.Close();
            // "Done" is printed just before the RCON listener starts; wait until it really answers.
            var rconBy = DateTime.UtcNow + TimeSpan.FromSeconds(45);
            while (true)
            {
                _run.Check();
                if (await Rcon.TrySendAsync("list", _run.Ct) != null) break;
                if (DateTime.UtcNow > rconBy || proc.HasExited)
                    throw new IOException("The test server started but its RCON never answered");
                await Task.Delay(TimeSpan.FromSeconds(3.5), _run.Ct);
            }
            return _done.Task.Result;
        }
        var why = first == exited ? $"exited during startup (code {SafeExit(proc)})" : $"didn't finish starting within {limit.TotalSeconds:0} s";
        await KillAsync();
        throw new IOException($"The test server {why}. Last lines:\n{string.Join("\n", Tail(12))}");
    }

    private static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

    private void OnLine(string? line)
    {
        if (line == null) return;
        lock (_tailGate)
        {
            _tail.AddLast(line);
            while (_tail.Count > 3000) _tail.RemoveFirst();
            try { _log?.WriteLine(line); } catch { }
        }
        if (DoneRx().IsMatch(line)) _done?.TrySetResult(_bootWatch.Elapsed.TotalSeconds);
        if (line.Contains("OutOfMemoryError")) OutOfMemory = true;
        try { Line?.Invoke(line); } catch { }
    }

    public List<string> Tail(int n)
    {
        lock (_tailGate) return _tail.TakeLast(n).ToList();
    }

    /// <summary>All lines since the last boot started (for log analysis).</summary>
    public List<string> LinesSinceBoot()
    {
        lock (_tailGate)
        {
            var all = _tail.ToList();
            var i = all.FindLastIndex(l => l.Contains("Loading Minecraft") || l.Contains("Starting minecraft server"));
            return i >= 0 ? all[i..] : all;
        }
    }

    /// <summary>Waits for a console line matching <paramref name="pred"/>.</summary>
    public async Task<string?> WaitForLineAsync(Func<string, bool> pred, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(string l) { if (pred(l)) tcs.TrySetResult(l); }
        Line += Handler;
        try
        {
            var first = await Task.WhenAny(tcs.Task, Task.Delay(timeout, _run.Ct));
            _run.Check();
            return first == tcs.Task ? tcs.Task.Result : null;
        }
        finally { Line -= Handler; }
    }

    public async Task<string> CmdAsync(string command) => await Rcon.SendAsync(command, _run.Ct);

    public async Task<string?> TryCmdAsync(string command)
    {
        try { return await Rcon.SendAsync(command, _run.Ct); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Clean stop ("stop" on the console), killing it if it hangs.</summary>
    public async Task StopAsync()
    {
        var proc = _proc;
        if (proc == null || proc.HasExited) return;
        Rcon.Close();
        try
        {
            await proc.StandardInput.WriteLineAsync("stop");
            await proc.StandardInput.FlushAsync();
        }
        catch { }
        var exited = proc.WaitForExitAsync(CancellationToken.None);
        if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(150))) != exited)
        {
            _run.Log("Test server didn't stop in time; killing it");
            await KillAsync();
        }
    }

    public async Task KillAsync()
    {
        var proc = _proc;
        if (proc == null) return;
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)); } catch { }
    }

    public async Task RestartAsync(Dictionary<string, string>? props = null, int nice = 0)
    {
        await StopAsync();
        if (props != null) SetProperties(props);
        await StartAsync(nice: nice);
    }

    public async ValueTask DisposeAsync()
    {
        try { await KillAsyncIfRunningAsync(); } catch { }
        try { Rcon?.Dispose(); } catch { }
        lock (_tailGate) { try { _log?.Dispose(); } catch { } _log = null; }
        // Keep the log next to the reports; delete the (large) copy itself.
        try
        {
            var keep = Path.Combine(_run.S.Cfg.StateDir, "lab", _run.Status.RunId + ".log");
            Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
            if (File.Exists(LogPath)) File.Copy(LogPath, keep, overwrite: true);
        }
        catch { }
        try { await Shell.RemoveAsync(Root, CancellationToken.None); } catch { }
    }

    private async Task KillAsyncIfRunningAsync()
    {
        if (!Running) return;
        await StopAsync();
    }

    // =====================================================================================
    // process stats
    // =====================================================================================

    private long _lastTicks;
    private DateTime _lastSample;

    /// <summary>CPU of the test server as % of the whole machine since the last call.</summary>
    public double? CpuPercent()
    {
        if (Pid is not int pid) return null;
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var rest = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            var ticks = long.Parse(rest[11]) + long.Parse(rest[12]);
            var now = DateTime.UtcNow;
            double? pct = null;
            if (_lastTicks > 0 && now > _lastSample)
                pct = (ticks - _lastTicks) / 100.0 / (now - _lastSample).TotalSeconds / Environment.ProcessorCount * 100;
            _lastTicks = ticks;
            _lastSample = now;
            return pct;
        }
        catch { return null; }
    }

    public double? RssMb()
    {
        if (Pid is not int pid) return null;
        try
        {
            foreach (var line in File.ReadLines($"/proc/{pid}/status"))
                if (line.StartsWith("VmRSS:")) return long.Parse(Regex.Match(line, @"\d+").Value) / 1024.0;
        }
        catch { }
        return null;
    }
}
