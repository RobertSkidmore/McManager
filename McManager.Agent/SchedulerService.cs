namespace McManager.Agent;

/// <summary>Daily restart (with in-game countdown), periodic backups and daily scheduled commands.
/// Times are the server's local time zone.</summary>
public class SchedulerService : BackgroundService
{
    private readonly SettingsStore _settings;
    private readonly ServerControl _server;
    private readonly ConsoleLog _console;
    private readonly BackupService _backups;
    private readonly UpdateService _updates;
    private readonly RconClient _rcon;
    private readonly PlayerService _players;

    private DateOnly? _lastRestart;

    /// <summary>Date of a scheduled restart the user asked to skip (one time).</summary>
    public DateOnly? SkipDate { get; private set; }

    public DateOnly? NextRestartDate()
    {
        var next = StatusBuilder.NextOccurrence(_settings.Current.DailyRestartTime);
        return next is DateTimeOffset n ? DateOnly.FromDateTime(n.LocalDateTime) : null;
    }

    public bool IsNextRestartSkipped => SkipDate != null && SkipDate == NextRestartDate();

    public void SetSkipNextRestart(bool skip) => SkipDate = skip ? NextRestartDate() : null;
    private readonly Dictionary<string, DateOnly> _commandsRun = new();
    private bool _activitySinceBackup = true;

    private readonly Lab.JobGate _jobs;

    public SchedulerService(SettingsStore settings, ServerControl server, ConsoleLog console, BackupService backups,
        UpdateService updates, RconClient rcon, PlayerService players, Lab.JobGate jobs)
    {
        _jobs = jobs;
        _settings = settings;
        _server = server;
        _console = console;
        _backups = backups;
        _updates = updates;
        _rcon = rcon;
        _players = players;
        players.Joined += _ => _activitySinceBackup = true;
        // Don't fire today's restart if the agent starts after the restart time.
        _lastRestart = DateOnly.FromDateTime(DateTime.Now);
        if (TryTime(settings.Current.DailyRestartTime, out var t) && DateTime.Now.TimeOfDay < t) _lastRestart = null;
    }

    private static bool TryTime(string? hhmm, out TimeSpan t) => TimeSpan.TryParse(hhmm, out t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);

    private static bool InWindow(TimeSpan target) =>
        DateTime.Now.TimeOfDay >= target && DateTime.Now.TimeOfDay - target < TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        foreach (var c in _settings.Current.ScheduledCommands)
            if (TryTime(c.Time, out var t) && DateTime.Now.TimeOfDay >= t) _commandsRun[c.Time + c.Command] = DateOnly.FromDateTime(DateTime.Now);

        while (!ct.IsCancellationRequested)
        {
            try { await TickAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _console.Error($"Scheduler: {ex.Message}"); }
            await Task.Delay(TimeSpan.FromSeconds(20), ct);
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var s = _settings.Current;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var ready = _server.ActiveState == "active" && _console.DoneSinceStart && !_updates.IsApplying;

        if (TryTime(s.DailyRestartTime, out var rt) && _lastRestart != today && InWindow(rt))
        {
            _lastRestart = today;
            if (SkipDate == today)
            {
                SkipDate = null;
                _console.Agent("Scheduled daily restart skipped (as requested)");
            }
            else if (_jobs.LiveStoppedByLab)
            {
                _console.Agent("Scheduled daily restart skipped: the Test lab has the server stopped for a test (it restarts it afterwards)");
            }
            else if (ready)
            {
                _console.Agent("Scheduled daily restart");
                await _server.RestartAsync(_players.OnlineNames.Count > 0 ? s.RestartWarningSeconds : 0, ct, "scheduled daily restart");
            }
        }

        if (s.BackupIntervalHours > 0 && ready && !_backups.Running)
        {
            var last = _backups.LastAuto;
            if (last == null || DateTimeOffset.Now - last > TimeSpan.FromHours(s.BackupIntervalHours))
            {
                // Skip if the world can't have changed (nobody joined and the server sat paused).
                if (_activitySinceBackup || _players.OnlineNames.Count > 0 || last == null)
                {
                    _activitySinceBackup = _players.OnlineNames.Count > 0;
                    await _backups.CreateAsync("auto", null, ct);
                }
            }
        }

        foreach (var c in s.ScheduledCommands.Where(c => c.Enabled && !string.IsNullOrWhiteSpace(c.Command)))
        {
            if (!TryTime(c.Time, out var t) || !InWindow(t)) continue;
            var key = c.Time + c.Command;
            if (_commandsRun.TryGetValue(key, out var d) && d == today) continue;
            _commandsRun[key] = today;
            if (!ready) continue;
            var cmd = c.Command.TrimStart('/');
            _console.Add("> " + cmd + "   (scheduled)", "command");
            var output = await _rcon.TrySendAsync(cmd, ct);
            if (!string.IsNullOrEmpty(output)) _console.Add(output, "response");
        }
    }
}
