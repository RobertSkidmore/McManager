using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Talks to systemd about minecraft.service. The service (not the agent) owns the Java process, so
/// the server keeps running even if the agent is restarted or upgraded. Start/stop/restart use
/// passwordless sudo rules limited to exactly those three commands (/etc/sudoers.d/mcmanager).
/// </summary>
public class ServerControl
{
    private readonly AgentConfig _cfg;
    private readonly ConsoleLog _console;
    private readonly RconClient _rcon;

    public string ActiveState { get; private set; } = "unknown";
    public string SubState { get; private set; } = "";
    public int? Pid { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public int? ExecMainStatus { get; private set; }

    /// <summary>True while the agent itself is deliberately stopping/restarting the server, so the
    /// crash detector doesn't treat it as a crash.</summary>
    public bool ExpectedDowntime { get; set; }

    private readonly ActivityLog _activity;

    public ServerControl(AgentConfig cfg, ConsoleLog console, RconClient rcon, ActivityLog activity)
    {
        _cfg = cfg;
        _console = console;
        _rcon = rcon;
        _activity = activity;
    }

    public async Task RefreshAsync()
    {
        if (_cfg.ProcessMode) { RefreshProcess(); return; }
        var r = await Shell.RunAsync("systemctl", new[]
        {
            "show", _cfg.ServiceName, "--no-pager",
            "-p", "ActiveState", "-p", "SubState", "-p", "MainPID", "-p", "ExecMainStartTimestamp", "-p", "ExecMainStatus",
        }, timeout: TimeSpan.FromSeconds(10));
        foreach (var line in r.StdOut.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var k = line[..eq];
            var v = line[(eq + 1)..].Trim();
            switch (k)
            {
                case "ActiveState": ActiveState = v; break;
                case "SubState": SubState = v; break;
                case "MainPID": Pid = int.TryParse(v, out var pid) && pid > 0 ? pid : null; break;
                case "ExecMainStatus": ExecMainStatus = int.TryParse(v, out var st) ? st : null; break;
                case "ExecMainStartTimestamp": StartedAt = ParseSystemdTime(v); break;
            }
        }
    }

    private static DateTimeOffset? ParseSystemdTime(string v)
    {
        // e.g. "Tue 2026-11-03 14:12:50 MST"
        var m = Regex.Match(v, @"(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})");
        if (!m.Success) return null;
        return DateTime.TryParse(m.Groups[1].Value, out var dt) ? new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt)) : null;
    }

    public ServerState State
    {
        get
        {
            return ActiveState switch
            {
                "active" when !_console.DoneSinceStart => ServerState.Starting,
                "active" when _console.Paused => ServerState.Paused,
                "active" => ServerState.Running,
                "activating" => ServerState.Starting,
                "deactivating" => ServerState.Stopping,
                "failed" => ServerState.Crashed,
                "inactive" => ServerState.Stopped,
                _ => ServerState.Unknown,
            };
        }
    }

    public bool IsUp => ActiveState is "active" or "activating";

    public async Task SystemctlAsync(string verb)
    {
        if (_cfg.ProcessMode) { await ProcessVerbAsync(verb); return; }
        var r = await Shell.RunAsync("sudo", new[] { "-n", "/usr/bin/systemctl", verb, _cfg.ServiceName },
            timeout: TimeSpan.FromMinutes(3));
        if (!r.Ok) throw new InvalidOperationException($"systemctl {verb} failed: {r.Combined}");
        await RefreshAsync();
    }

    /// <summary>Broadcasts a countdown in-game (if anyone is listening) before a stop/restart.</summary>
    public async Task CountdownAsync(int seconds, string verb, CancellationToken ct = default)
    {
        if (seconds <= 0 || !IsUp) return;
        var marks = new[] { 300, 120, 60, 30, 10, 5, 3, 2, 1 }.Where(m => m <= seconds).ToList();
        var remaining = seconds;
        if (!marks.Contains(seconds)) marks.Insert(0, seconds);
        foreach (var mark in marks)
        {
            if (remaining > mark) { await Task.Delay(TimeSpan.FromSeconds(remaining - mark), ct); remaining = mark; }
            var text = mark >= 60 && mark % 60 == 0 ? $"{mark / 60} minute{(mark == 60 ? "" : "s")}" : $"{mark} second{(mark == 1 ? "" : "s")}";
            await _rcon.TrySendAsync($"say Server {verb} in {text}", ct);
        }
        if (remaining > 0) await Task.Delay(TimeSpan.FromSeconds(remaining), ct);
    }

    public async Task StartAsync(string by = "app")
    {
        _console.Agent(_cfg.ProcessMode ? "Starting server" : "Starting server (systemctl start)");
        if (_cfg.ProcessMode) Wanted(true);
        _activity.Add("server", "info", $"Server starting ({by})");
        await SystemctlAsync("start");
    }

    public async Task StopAsync(int countdown = 0, CancellationToken ct = default, string by = "app")
    {
        // ExpectedDowntime stays set until the server is started again (cleared by the monitor on "Done").
        ExpectedDowntime = true;
        await CountdownAsync(countdown, "stopping", ct);
        await _rcon.TrySendAsync("save-all flush", ct);
        _console.Agent(_cfg.ProcessMode ? "Stopping server" : "Stopping server (systemctl stop)");
        if (_cfg.ProcessMode) Wanted(false);
        _activity.Add("server", "warn", $"Server stopped ({by})");
        _rcon.Close();
        await SystemctlAsync("stop");
    }

    public async Task RestartAsync(int countdown = 0, CancellationToken ct = default, string by = "app")
    {
        ExpectedDowntime = true;
        await CountdownAsync(countdown, "restarting", ct);
        await _rcon.TrySendAsync("save-all flush", ct);
        _console.Agent(_cfg.ProcessMode ? "Restarting server" : "Restarting server (systemctl restart)");
        _activity.Add("server", "info", $"Server restarting ({by})");
        _rcon.Close();
        await SystemctlAsync("restart");
    }

    /// <summary>Waits for "Done (" in a fresh latest.log, or returns false on timeout / service death.</summary>
    public async Task<bool> WaitForDoneAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(2000, ct);
            await RefreshAsync();
            if (ActiveState is "failed" or "inactive") return false;
            if (ActiveState == "active" && _console.DoneSinceStart) return true;
        }
        return false;
    }

    // ---------------- host mode: the agent owns the Java process ----------------

    private System.Diagnostics.Process? _proc;
    private bool _stopping;
    private string PidFile => Path.Combine(_cfg.StateDir, "java.pid");
    private string WantedFile => Path.Combine(_cfg.StateDir, "wanted-running");

    /// <summary>Whether the server should come back after the PC (or the agent) restarts.</summary>
    public bool WantedRunning => File.Exists(WantedFile);
    private void Wanted(bool on) { try { if (on) File.WriteAllText(WantedFile, "1"); else File.Delete(WantedFile); } catch { } }

    private void RefreshProcess()
    {
        if (_proc == null && File.Exists(PidFile))
        {
            // The agent restarted while Java kept running: adopt it (commands then go over RCON).
            try
            {
                var p = System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(PidFile).Trim()));
                if (!p.HasExited && p.ProcessName.Contains("java", StringComparison.OrdinalIgnoreCase)) { _proc = p; StartedAt ??= p.StartTime; }
            }
            catch { }
            if (_proc == null) try { File.Delete(PidFile); } catch { }
        }
        if (_proc is { HasExited: false })
        {
            ActiveState = "active"; SubState = "running"; Pid = _proc.Id;
        }
        else
        {
            int? code = null;
            try { code = _proc?.ExitCode; } catch { }
            ActiveState = code is int c && c != 0 && !_stopping ? "failed" : "inactive";
            SubState = ActiveState == "failed" ? "failed" : "dead";
            ExecMainStatus = code; Pid = null;
        }
    }

    private async Task ProcessVerbAsync(string verb)
    {
        RefreshProcess();
        switch (verb)
        {
            case "start": if (!IsUp) Launch(); break;
            case "stop": await StopProcessAsync(); break;
            case "restart": await StopProcessAsync(); Launch(); break;
            default: throw new InvalidOperationException($"unknown verb {verb}");
        }
        RefreshProcess();
    }

    private void Launch()
    {
        // The host rewrites agent.json when the owner changes memory; pick that up on every start.
        try
        {
            var fresh = System.Text.Json.JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(AgentConfig.ConfigPath), Json.Options);
            if (fresh is { JavaArgs.Count: > 0 }) { _cfg.JavaArgs = fresh.JavaArgs; _cfg.JavaPath = fresh.JavaPath; }
        }
        catch { }
        var psi = new System.Diagnostics.ProcessStartInfo(_cfg.JavaPath)
        {
            WorkingDirectory = _cfg.ServerDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in _cfg.JavaArgs) psi.ArgumentList.Add(a);
        var p = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("Java did not start");
        // The console comes from logs/latest.log; drain the pipes so Java never blocks on a full buffer.
        p.OutputDataReceived += (_, _) => { }; p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && !e.Data.StartsWith("SLF4J")) _console.Error(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        _proc = p; _stopping = false; StartedAt = DateTimeOffset.Now; ExecMainStatus = null;
        try { File.WriteAllText(PidFile, p.Id.ToString()); } catch { }
    }

    private async Task StopProcessAsync()
    {
        if (_proc is not { HasExited: false } p) return;
        _stopping = true;
        try
        {
            // stdin when we started it, RCON when we adopted it after an agent restart
            try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); }
            catch { await _rcon.TrySendAsync("stop"); }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { p.Kill(entireProcessTree: true); await p.WaitForExitAsync(); }
        }
        finally { try { File.Delete(PidFile); } catch { } }
    }

    /// <summary>Sends a console command through stdin (host mode only; RCON is used when this returns false).</summary>
    public bool TrySendStdin(string command)
    {
        try { if (_proc is { HasExited: false } p) { p.StandardInput.WriteLine(command); p.StandardInput.Flush(); return true; } } catch { }
        return false;
    }

    /// <summary>On agent shutdown in host mode (PC shutting down): save and stop, but remember it should come back.</summary>
    public async Task ShutdownAsync()
    {
        if (_proc is not { HasExited: false }) return;
        ExpectedDowntime = true;
        _console.Agent("Stopping server (McManager is shutting down)");
        await StopProcessAsync();
    }

    /// <summary>On agent start in host mode: bring the server back if it was running before.</summary>
    public async Task BootAsync()
    {
        RefreshProcess();
        if (!IsUp && WantedRunning) { _console.Agent("Starting server (it was running before)"); await ProcessVerbAsync("start"); }
    }
}
