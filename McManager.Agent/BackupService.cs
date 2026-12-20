using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// World backups as tar.gz in ~/backups. While the server runs, saving is paused with
/// save-off / save-all flush (and always resumed) so the copy is consistent. Only archives this
/// agent created (mcm-*) are subject to retention; older hand-made backups are listed but never
/// auto-deleted.
/// </summary>
public partial class BackupService
{
    private readonly AgentConfig _cfg;
    private readonly RconClient _rcon;
    private readonly ServerControl _server;
    private readonly ConsoleLog _console;
    private readonly SettingsStore _settings;
    private readonly SemaphoreSlim _lock = new(1, 1);

    [GeneratedRegex(@"^mcm-(?<kind>[a-z\-]+?)-(?<stamp>\d{8}-\d{6})")]
    private static partial Regex NameRx();

    public bool Running { get; private set; }

    private readonly ActivityLog _activity;
    private List<BackupInfo>? _cache;
    private DateTime _cacheAt = DateTime.MinValue;

    public BackupService(AgentConfig cfg, RconClient rcon, ServerControl server, ConsoleLog console, SettingsStore settings, ActivityLog activity)
    {
        _activity = activity;
        _cfg = cfg;
        _rcon = rcon;
        _server = server;
        _console = console;
        _settings = settings;
    }

    private string LevelName => PropertiesFile.Load(Path.Combine(_cfg.ServerDir, "server.properties")).Get("level-name") ?? "world";

    public List<BackupInfo> List()
    {
        if (!Directory.Exists(_cfg.BackupDir)) return new();
        return new DirectoryInfo(_cfg.BackupDir).GetFiles("*.tar.gz")
            .Select(f =>
            {
                var m = NameRx().Match(f.Name);
                return new BackupInfo
                {
                    Name = f.Name,
                    SizeBytes = f.Length,
                    CreatedAt = m.Success && DateTime.TryParseExact(m.Groups["stamp"].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                        ? dt : f.LastWriteTime,
                    Kind = m.Success ? m.Groups["kind"].Value : "legacy",
                };
            })
            .OrderByDescending(b => b.CreatedAt).ToList();
    }

    public DateTimeOffset? LastAuto => List().FirstOrDefault(b => b.Kind == "auto")?.CreatedAt;

    /// <summary>Newest backup time, cached briefly (the status endpoint asks every couple of seconds).</summary>
    public DateTimeOffset? LastAny
    {
        get
        {
            if (_cache == null || DateTime.UtcNow - _cacheAt > TimeSpan.FromSeconds(30)) { _cache = List(); _cacheAt = DateTime.UtcNow; }
            return _cache.FirstOrDefault()?.CreatedAt;
        }
    }

    /// <summary>Checks the archive is readable end-to-end and really contains a world (level.dat).</summary>
    private async Task VerifyAsync(string path, string level, CancellationToken ct)
    {
        var r = await Shell.RunAsync("tar", new[] { "-tzf", path }, timeout: TimeSpan.FromMinutes(30), ct: ct);
        if (!r.Ok) throw new IOException($"Backup verification failed (archive unreadable): {r.StdErr.Trim()}");
        if (!r.StdOut.Split('\n').Any(l => l.TrimEnd('/') == $"{level}/level.dat"))
            throw new IOException("Backup verification failed: level.dat is missing from the archive");
    }

    public async Task<BackupInfo> CreateAsync(string kind, string? label, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        Running = true;
        try
        {
            var safeLabel = string.IsNullOrWhiteSpace(label) ? "" : "-" + Regex.Replace(label.Trim(), @"[^A-Za-z0-9._\-]+", "_");
            if (safeLabel.Length > 40) safeLabel = safeLabel[..40];
            var name = $"mcm-{kind}-{DateTime.Now:yyyyMMdd-HHmmss}{safeLabel}.tar.gz";
            var dest = Path.Combine(_cfg.BackupDir, name);
            var level = LevelName;

            var members = new List<string> { level };
            foreach (var extra in new[] { "server.properties", "ops.json", "whitelist.json", "banned-players.json", "banned-ips.json", "config", "mods" })
                if (File.Exists(Path.Combine(_cfg.ServerDir, extra)) || Directory.Exists(Path.Combine(_cfg.ServerDir, extra)))
                    members.Add(extra);

            var live = _server.ActiveState == "active" && _console.DoneSinceStart;
            var held = false;
            _console.Agent($"Backup started: {name}");
            try
            {
                if (live)
                {
                    held = await _rcon.TrySendAsync("save-off", ct) != null;
                    if (held)
                    {
                        await _rcon.TrySendAsync("save-all flush", ct);
                        await Task.Delay(1500, ct);
                    }
                    else _console.Error("Backup: RCON unavailable, copying a live world without pausing saves (may be slightly inconsistent)");
                }
                var args = new List<string> { "-czf", dest + ".partial", "--warning=no-file-changed", "-C", _cfg.ServerDir };
                args.AddRange(members);
                var r = await Shell.RunAsync("tar", args, timeout: TimeSpan.FromHours(2), ct: ct);
                // tar exit 1 = "some files changed while reading" - acceptable for a live copy.
                if (r.ExitCode > 1) throw new IOException($"tar failed: {r.Combined}");
            }
            finally
            {
                if (held) await _rcon.TrySendAsync("save-on", CancellationToken.None);
            }
            await VerifyAsync(dest + ".partial", level, ct);
            File.Move(dest + ".partial", dest, overwrite: true);
            var info = new FileInfo(dest);
            _console.Agent($"Backup finished and verified: {name} ({info.Length / 1048576.0:0} MB)");
            _activity.Add("backup", "good", $"Backup created ({kind})", $"{name} - {info.Length / 1048576.0:0} MB, verified");
            _cache = null;
            ApplyRetention();
            return new BackupInfo { Name = name, SizeBytes = info.Length, CreatedAt = DateTimeOffset.Now, Kind = kind };
        }
        catch (Exception ex)
        {
            foreach (var partial in Directory.GetFiles(_cfg.BackupDir, "*.partial"))
                try { File.Delete(partial); } catch { }
            _activity.Add("backup", "bad", $"Backup failed ({kind})", ex.Message);
            throw;
        }
        finally
        {
            Running = false;
            _lock.Release();
        }
    }

    /// <summary>
    /// Automatic and manual backups follow the tiered plan in <see cref="PickKeep"/>; safety backups
    /// (pre-update / pre-restore / pre-switch) keep their newest 3 each. Hand-made archives that weren't
    /// created by this agent (no mcm- prefix) are never touched.
    /// </summary>
    private void ApplyRetention()
    {
        var s = _settings.Current;
        var all = List();
        var regular = all.Where(b => b.Kind is "auto" or "manual").ToList();
        var keep = PickKeep(regular.Select(b => (b.Name, b.CreatedAt.LocalDateTime)), DateTime.Now,
            s.BackupKeep, s.BackupKeepRecent, s.BackupKeepDailyDays, s.BackupKeepSpacingDays);
        var doomed = regular.Where(b => !keep.Contains(b.Name)).ToList();
        foreach (var kind in new[] { "pre-update", "pre-restore", "pre-switch" })
            doomed.AddRange(all.Where(b => b.Kind == kind).Skip(3));
        foreach (var old in doomed)
        {
            try
            {
                File.Delete(Path.Combine(_cfg.BackupDir, old.Name));
                _console.Agent($"Retention: deleted old backup {old.Name}");
            }
            catch { }
        }
        if (doomed.Count > 0) _cache = null;
    }

    /// <summary>
    /// Which backups to keep, newest first:
    /// 1. the <paramref name="recent"/> newest;
    /// 2. one per day for the last <paramref name="dailyDays"/> days (today counts as day 1; days already
    ///    covered by step 1 need nothing more);
    /// 3. then one every <paramref name="spacingDays"/> days going back, until <paramref name="total"/> are kept.
    /// A slot whose day has no backup (nobody played, so none was made) takes the next older backup
    /// instead, so the full total is kept whenever enough backups exist.
    /// </summary>
    public static HashSet<string> PickKeep(IEnumerable<(string name, DateTime at)> backups, DateTime now,
        int total, int recent, int dailyDays, int spacingDays)
    {
        var list = backups.OrderByDescending(b => b.at).ToList();
        var keep = new List<(string name, DateTime at)>();
        foreach (var b in list.Take(Math.Min(recent, total))) keep.Add(b);

        // Newest backup on or before the given day that is older than everything kept so far.
        (string name, DateTime at)? Pick(DateTime day)
        {
            var oldest = keep.Count > 0 ? keep[^1].at : DateTime.MaxValue;
            foreach (var b in list)
                if (b.at < oldest && b.at.Date <= day) return b;
            return null;
        }

        var today = now.Date;
        DateTime lastDay = keep.Count > 0 ? keep[^1].at.Date : today;
        for (var d = 0; d < dailyDays && keep.Count < total; d++)
        {
            var day = today.AddDays(-d);
            if (keep.Any(k => k.at.Date == day) || day > lastDay) continue;
            if (Pick(day) is not { } b) break;
            keep.Add(b);
            lastDay = b.at.Date;
        }

        var slot = today.AddDays(-(Math.Max(dailyDays, 1) - 1));
        while (keep.Count < total)
        {
            slot = (keep.Count > 0 && keep[^1].at.Date < slot ? keep[^1].at.Date : slot).AddDays(-Math.Max(spacingDays, 1));
            if (Pick(slot) is not { } b) break;
            keep.Add(b);
        }
        // Ran out of older days before reaching the total (backups are close together or recent): never
        // drop below the total while backups exist. Leftovers from days not yet represented go first, then the newest others.
        var names = keep.Select(k => k.name).ToHashSet();
        var days = keep.Select(k => k.at.Date).ToHashSet();
        foreach (var b in list)
        {
            if (names.Count >= total) break;
            if (!names.Contains(b.name) && days.Add(b.at.Date)) names.Add(b.name);
        }
        foreach (var b in list)
        {
            if (names.Count >= total) break;
            names.Add(b.name);
        }
        return names;
    }

    /// <summary>Reads a saved backup end to end and reports whether a world is inside (any folder's level.dat).</summary>
    public async Task<object> CheckAsync(string name, CancellationToken ct)
    {
        var path = SafePath(name);
        if (!File.Exists(path)) throw new FileNotFoundException("That backup is gone");
        var r = await Shell.RunAsync("tar", new[] { "-tzf", path }, timeout: TimeSpan.FromMinutes(30), ct: ct);
        if (!r.Ok)
        {
            _activity.Add("backup", "bad", "Backup check failed", $"{name}: can't be read");
            return new { ok = false, files = 0, world = (string?)null, message = "This backup can't be read. Make a fresh backup and delete this one." };
        }
        var lines = r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var world = lines.Select(l => l.TrimEnd('/').Split('/')).FirstOrDefault(p => p.Length == 2 && p[1] == "level.dat")?[0];
        _activity.Add("backup", world != null ? "good" : "bad", world != null ? "Backup checked" : "Backup check failed", name);
        return world != null
            ? new { ok = true, files = lines.Length, world, message = $"Readable, {lines.Length:N0} files, world “{world}” is inside" }
            : new { ok = false, files = lines.Length, world = (string?)null, message = "Readable, but no world is inside. Make a fresh backup." };
    }

    public void Delete(string name)
    {
        var path = SafePath(name);
        File.Delete(path);
        _cache = null;
        _console.Agent($"Deleted backup {name}");
        _activity.Add("backup", "warn", "Backup deleted", name);
    }

    private string SafePath(string name)
    {
        if (name.Contains('/') || name.Contains('\\') || name.Contains("..") || !name.EndsWith(".tar.gz"))
            throw new ArgumentException("Bad backup name");
        var path = Path.Combine(_cfg.BackupDir, name);
        if (!File.Exists(path)) throw new FileNotFoundException(name);
        return path;
    }

    /// <summary>Full restore flow for the app: back up current world, stop, restore, start again.</summary>
    public async Task RestoreAsync(string name, CancellationToken ct)
    {
        SafePath(name);
        var wasUp = _server.IsUp;
        await CreateAsync("pre-restore", null, ct);
        if (wasUp) await _server.StopAsync(_settings.Current.RestartWarningSeconds > 0 ? 10 : 0, ct);
        await RestoreWorldOfflineAsync(name, ct);
        if (wasUp) await _server.StartAsync();
    }

    /// <summary>Replaces the world folder from an archive. Server must be stopped.</summary>
    public async Task RestoreWorldOfflineAsync(string name, CancellationToken ct)
    {
        var path = SafePath(name);
        await _server.RefreshAsync();
        if (_server.IsUp) throw new InvalidOperationException("Stop the server before restoring a world");

        var level = LevelName;
        // Find the world folder name inside the archive (it may differ from the current level-name).
        var list = await Shell.RunAsync("tar", new[] { "-tzf", path }, timeout: TimeSpan.FromMinutes(20), ct: ct);
        var top = list.StdOut.Split('\n').Select(l => l.Split('/')[0]).Where(s => s.Length > 0).Distinct().ToList();
        var archived = top.Contains(level) ? level : top.FirstOrDefault(t => list.StdOut.Contains(t + "/level.dat"));
        if (archived == null) throw new InvalidOperationException("No world folder (level.dat) found in that backup");

        var worldDir = Path.Combine(_cfg.ServerDir, level);
        var aside = worldDir + ".restoring-old";
        await Shell.RemoveAsync(aside, ct);
        if (Directory.Exists(worldDir)) Directory.Move(worldDir, aside);
        try
        {
            var tmp = Path.Combine(_cfg.ServerDir, ".restore-tmp");
            await Shell.RemoveAsync(tmp, ct);
            Directory.CreateDirectory(tmp);
            var r = await Shell.RunAsync("tar", new[] { "-xzf", path, "-C", tmp, archived }, timeout: TimeSpan.FromHours(1), ct: ct);
            if (!r.Ok) throw new IOException($"tar extract failed: {r.Combined}");
            Directory.Move(Path.Combine(tmp, archived), worldDir);
            await Shell.RemoveAsync(tmp, ct);
            await Shell.RemoveAsync(aside, ct);
            _console.Agent($"World restored from {name}");
            _activity.Add("backup", "warn", "World restored from backup", name);
        }
        catch
        {
            // Put the original world back if anything went wrong.
            if (Directory.Exists(aside))
            {
                await Shell.RemoveAsync(worldDir, CancellationToken.None);
                Directory.Move(aside, worldDir);
            }
            throw;
        }
    }
}
