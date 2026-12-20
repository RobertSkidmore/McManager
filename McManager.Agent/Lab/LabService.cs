using McManager.Shared;

namespace McManager.Agent.Lab;

/// <summary>
/// The Test lab: runs one test at a time in the background, keeps its live status for the app,
/// stops heavy tests if a real player joins, saves every report, and runs the weekly backup
/// fire drill if enabled.
/// </summary>
public class LabService : BackgroundService
{
    private readonly LabServices _s;
    private readonly List<ILabTest> _tests;
    private readonly object _g = new();
    private LabRun? _current;
    private LabRunStatus? _last;
    private readonly string _dir;
    private readonly string _indexPath;
    private List<LabReportSummary> _index;
    private DateOnly? _lastDrill;

    public LabService(LabServices s)
    {
        _s = s;
        s.Lab = this;
        _tests = new List<ILabTest>
        {
            new RenderDistanceTest(s),
            new ExplorationTest(s),
            new GcTuningTest(s),
            new ModCostTest(s),
            new HotspotTest(s),
            new ConnectivityTest(s),
            new HardwareTest(s),
            new FireDrillTest(s),
            new WorldScanTest(s),
        };
        _dir = Path.Combine(s.Cfg.StateDir, "lab");
        Directory.CreateDirectory(_dir);
        _indexPath = Path.Combine(_dir, "index.json");
        _index = JsonFile.Load<List<LabReportSummary>>(_indexPath);
    }

    public LabOverview Overview()
    {
        var tests = new List<LabTestInfo>();
        foreach (var t in _tests)
        {
            try { tests.Add(t.Info); }
            catch (Exception ex) { Console.Error.WriteLine($"lab info {t.GetType().Name}: {ex.Message}"); }
        }
        lock (_g) return new LabOverview { Tests = tests, Current = CurrentStatus(), History = _index.Take(150).ToList() };
    }

    public LabRunStatus? CurrentStatus()
    {
        lock (_g) return _current?.Snapshot() ?? _last;
    }

    /// <summary>For the status bar: (name, progress, phase) of the running test.</summary>
    public (string Name, double Progress, string Phase)? Running
    {
        get
        {
            lock (_g)
            {
                if (_current == null) return null;
                var st = _current.Snapshot();
                return (st.Name, st.Progress, st.Phase);
            }
        }
    }

    public LabReport? GetReport(string id)
    {
        if (id.Contains('/') || id.Contains('\\') || id.Contains("..")) throw new ArgumentException("Bad report id");
        var path = Path.Combine(_dir, id + ".json");
        return File.Exists(path) ? JsonFile.Load<LabReport>(path) : null;
    }

    public void DeleteReport(string id)
    {
        if (id.Contains('/') || id.Contains('\\') || id.Contains("..")) throw new ArgumentException("Bad report id");
        File.Delete(Path.Combine(_dir, id + ".json"));
        lock (_g)
        {
            _index.RemoveAll(r => r.Id == id);
            JsonFile.Save(_indexPath, _index);
        }
    }

    /// <summary>Most recent report of a test (used by tests that compare with the last run).</summary>
    public LabReport? LatestReport(string testId)
    {
        LabReportSummary? sum;
        lock (_g) sum = _index.FirstOrDefault(r => r.TestId == testId && r.Outcome is not ("failed" or "cancelled"));
        return sum != null ? GetReport(sum.Id) : null;
    }

    public string Start(LabRunRequest req, bool scheduled = false)
    {
        var test = _tests.FirstOrDefault(t => t.Info.Id == req.TestId) ?? throw new ArgumentException($"Unknown test '{req.TestId}'");
        LabRun run;
        lock (_g)
        {
            if (_current != null) throw new InvalidOperationException($"'{_current.Test.Info.Name}' is already running - cancel it or wait for it to finish.");
            var info = test.Info;
            if (info.Heavy || info.UsesSandbox)
            {
                if (_s.Jobs.Current != null) throw new InvalidOperationException($"{_s.Jobs.Current} is running right now - try again when it's done.");
                var online = _s.Players.OnlineNames;
                if (online.Count > 0 && !req.Force)
                    throw new InvalidOperationException($"{online.Count} player{(online.Count == 1 ? " is" : "s are")} online ({string.Join(", ", online)}). " +
                                                        "This test puts a lot of load on the machine - run it when nobody's on, or choose 'Run anyway'.");
            }
            run = new LabRun(_s, test, req) { Scheduled = scheduled };
            _current = run;
        }
        _ = Task.Run(() => ExecuteRunAsync(run));
        return run.Status.RunId;
    }

    public bool Cancel()
    {
        lock (_g)
        {
            if (_current == null) return false;
            _current.AbortReason ??= "Cancelled from the app";
            _current.Cts.Cancel();
            return true;
        }
    }

    private async Task ExecuteRunAsync(LabRun run)
    {
        var heavy = run.NeedsEmptyServer;
        var gateName = $"Test lab: {run.Test.Info.Name}";
        var rep = run.Report;
        var stoppedLive = false;
        using var watchdog = new CancellationTokenSource();
        try
        {
            if (heavy && !_s.Jobs.TryEnter(gateName)) throw new LabAbortException($"{_s.Jobs.Current} started first - try again when it's done.");
            _ = Task.Run(() => WatchdogAsync(run, () => stoppedLive, watchdog.Token));
            _s.Activity.Add("lab", "info", $"Test lab: {run.Test.Info.Name} started", run.Forced ? "Started while players were online" : null);
            Directory.CreateDirectory(run.WorkDir);
            if (run.Test.Info.UsesSandbox && run.OptBool("stopLive") && _s.Server.IsUp)
            {
                run.Phase("Stopping the live server for the duration of the test");
                _s.Jobs.LiveStoppedByLab = true;
                stoppedLive = true;
                await _s.Server.StopAsync(_s.Players.OnlineNames.Count > 0 ? 60 : 0, run.Ct, "Test lab");
            }
            await run.Test.RunAsync(run);
            if (string.IsNullOrEmpty(rep.Outcome)) rep.Outcome = "good";
            run.Status.State = "done";
        }
        catch (Exception ex) when (ex is LabAbortException || (ex is OperationCanceledException && run.AbortReason != null))
        {
            var why = ex is LabAbortException ? ex.Message : run.AbortReason!;
            TryPartial(run);
            rep.Outcome = "cancelled";
            rep.Headline = string.IsNullOrEmpty(rep.Headline) ? $"Stopped: {why}" : $"Stopped early ({why}). Partial result: {rep.Headline}";
            run.Finding("warn", "The test stopped before it finished: " + why);
            run.Status.State = "cancelled";
            run.Log("Stopped: " + why);
        }
        catch (Exception ex)
        {
            TryPartial(run);
            rep.Outcome = "failed";
            rep.Headline = "The test couldn't finish: " + ex.Message.Split('\n')[0];
            run.Finding("bad", "Error: " + ex.Message);
            run.Status.State = "failed";
            run.Log("Failed: " + ex);
        }
        finally
        {
            watchdog.Cancel();
            if (stoppedLive)
            {
                try
                {
                    run.Log("Starting the live server again");
                    await _s.Server.StartAsync("Test lab");
                }
                catch (Exception ex) { run.Log($"Couldn't restart the live server: {ex.Message}"); }
            }
            _s.Jobs.LiveStoppedByLab = false;
            try { await Shell.RemoveAsync(run.WorkDir, CancellationToken.None); } catch { }
            if (heavy) _s.Jobs.Exit(gateName);

            rep.FinishedAt = DateTimeOffset.Now;
            run.Status.ReportId = rep.Id;
            run.Progress(1);
            try { JsonFile.Save(Path.Combine(_dir, rep.Id + ".json"), rep); } catch (Exception ex) { Console.Error.WriteLine($"lab save: {ex.Message}"); }
            lock (_g)
            {
                _index.Insert(0, new LabReportSummary
                {
                    Id = rep.Id, TestId = rep.TestId, Name = rep.Name, StartedAt = rep.StartedAt, FinishedAt = rep.FinishedAt,
                    Outcome = rep.Outcome, Headline = rep.Headline,
                });
                foreach (var old in _index.Skip(150).ToList())
                {
                    try { File.Delete(Path.Combine(_dir, old.Id + ".json")); File.Delete(Path.Combine(_dir, old.Id + ".log")); } catch { }
                }
                if (_index.Count > 150) _index.RemoveRange(150, _index.Count - 150);
                try { JsonFile.Save(_indexPath, _index); } catch { }
                _last = run.Snapshot();
                _current = null;
            }
            var sev = rep.Outcome switch { "good" => "good", "warn" => "warn", "cancelled" => "info", _ => "bad" };
            _s.Activity.Add("lab", sev, $"Test lab: {rep.Name} {(rep.Outcome is "cancelled" ? "stopped" : rep.Outcome is "failed" ? "failed" : "finished")}", rep.Headline);
            var took = rep.FinishedAt - rep.StartedAt;
            var notify = run.Scheduled ? rep.Outcome is not "good" || _s.Settings.Current.LabNotifyOnFinish
                : _s.Settings.Current.LabNotifyOnFinish && took > TimeSpan.FromMinutes(10);
            if (notify)
                _ = _s.Notifier.SendAsync($"Test lab: {rep.Name} {(rep.Outcome is "failed" ? "failed" : rep.Outcome is "cancelled" ? "stopped" : "finished")}",
                    rep.Headline + $"\n\nTook {LabFmt.Dur(took)}. Open the app's Test lab page for the full report.",
                    3, new[] { "test_tube" });
        }
    }

    private static void TryPartial(LabRun run)
    {
        try { run.PartialReport?.Invoke(); }
        catch (Exception ex) { run.Log($"Couldn't build a partial report: {ex.Message}"); }
    }

    /// <summary>Stops heavy runs when someone joins the live server or the disk runs low.</summary>
    private async Task WatchdogAsync(LabRun run, Func<bool> liveStopped, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                if (run.NeedsEmptyServer && !run.Forced && !liveStopped())
                {
                    var online = _s.Players.OnlineNames;
                    if (online.Count > 0)
                    {
                        run.AbortReason = $"{string.Join(", ", online)} joined the server, so the test stopped to keep the game smooth for them";
                        run.Cts.Cancel();
                        return;
                    }
                }
                if (Directory.Exists(run.WorkDir) && LabRun.DiskFreeGb(AgentConfig.DataDir) < 6)
                {
                    run.AbortReason = "the disk is almost full";
                    run.Cts.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    // ---------------------------------------------------------------- background: cleanup + weekly drill

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Leftovers from an agent restart mid-test (the child servers died with the agent).
        try { await Shell.RemoveAsync(Path.Combine(AgentConfig.DataDir, "lab"), ct); } catch { }
        await Task.Delay(TimeSpan.FromMinutes(1), ct);
        while (!ct.IsCancellationRequested)
        {
            try { TryScheduledDrill(); }
            catch (Exception ex) { Console.Error.WriteLine($"lab schedule: {ex.Message}"); }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    private void TryScheduledDrill()
    {
        var st = _s.Settings.Current;
        if (!st.LabWeeklyDrill) return;
        if (!Enum.TryParse<DayOfWeek>(st.LabWeeklyDay, true, out var day) || DateTime.Now.DayOfWeek != day) return;
        if (!TimeSpan.TryParse(st.LabWeeklyTime, out var at) || DateTime.Now.TimeOfDay < at) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (_lastDrill == today) return;
        lock (_g) if (_current != null) return;
        if (_s.Jobs.Current != null || _s.Players.OnlineNames.Count > 0) return; // try again in a minute (until midnight)
        _lastDrill = today;
        try { Start(new LabRunRequest { TestId = "fire-drill" }, scheduled: true); }
        catch (Exception ex) { _s.Console.Error($"Weekly fire drill couldn't start: {ex.Message}"); }
    }
}
