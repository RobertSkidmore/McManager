using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// The safe auto-updater. Pipeline:
///  1. CHECK   - ask Modrinth, by exact file hash, which build of every installed mod exists for the
///               target Minecraft version + Fabric. Any mod without a compatible build blocks a
///               Minecraft upgrade (the server stays put until all mods catch up).
///  2. STAGE   - copy the whole server (incl. a consistent snapshot of the world) to a staging folder,
///               swap in the new jars there, move it onto spare ports.
///  3. TEST    - boot the staged copy for real and require: "Done", every mod loaded, no crash report,
///               no mixin/incompatibility errors, clean shutdown.
///  4. APPROVE - send a phone notification with Approve/Decline buttons (or approve in the app).
///  5. APPLY   - wait until nobody is online, stop, snapshot everything + back up the world, swap in
///               the tested files, start, and watch it for a few minutes.
///  6. ROLLBACK- if the live boot fails or crashes, restore the snapshot + world and start again.
/// </summary>
public partial class UpdateService : BackgroundService
{
    private readonly AgentConfig _cfg;
    private readonly SettingsStore _settings;
    private readonly ModService _mods;
    private readonly Modrinth _mr;
    private readonly ServerControl _server;
    private readonly RconClient _rcon;
    private readonly ConsoleLog _console;
    private readonly Notifier _notifier;
    private readonly BackupService _backups;
    private readonly PlayerService _players;
    private readonly CrashReports _crashes;

    private readonly string _statePath;
    private readonly object _gate = new();
    private readonly PackService _packs;
    private readonly SemaphoreSlim _op = new(1, 1);
    private PersistedState _st;

    private class PersistedState
    {
        public UpdateStateDto State { get; set; } = new();
        public List<string> DeclinedKeys { get; set; } = new();
        public Dictionary<string, string> FailedKeys { get; set; } = new();
        public List<string> NotifiedBlocked { get; set; } = new();
        public string? LastRollbackBackup { get; set; }
        public string? LastRollbackSummary { get; set; }
    }

    private readonly ActivityLog _activity;
    private readonly Lab.JobGate _jobs;

    public UpdateService(AgentConfig cfg, SettingsStore settings, ModService mods, Modrinth mr, ServerControl server,
        RconClient rcon, ConsoleLog console, Notifier notifier, BackupService backups, PlayerService players, CrashReports crashes,
        ActivityLog activity, Lab.JobGate jobs, PackService packs)
    {
        _packs = packs;
        _activity = activity;
        _jobs = jobs;
        _cfg = cfg;
        _settings = settings;
        _mods = mods;
        _mr = mr;
        _server = server;
        _rcon = rcon;
        _console = console;
        _notifier = notifier;
        _backups = backups;
        _players = players;
        _crashes = crashes;
        _statePath = Path.Combine(cfg.StateDir, "update-state.json");
        _st = JsonFile.Load<PersistedState>(_statePath);

        // An agent restart mid-operation can't resume a half-finished step; surface it honestly.
        if (_st.State.Phase is UpdatePhase.Checking or UpdatePhase.Testing)
            SetPhase(UpdatePhase.Idle, "Interrupted by an agent restart; will re-check.");
        if (_st.State.Phase is UpdatePhase.Applying or UpdatePhase.WaitingForEmpty)
            SetPhase(UpdatePhase.Failed, "The agent restarted while an update was being applied. Check the server; use 'Roll back last update' if it is broken.");

        // Approve / Decline buttons on a notification (desktop or phone app).
        _notifier.ReplyReceived += (verb, arg, source) =>
        {
            if (verb == "approve") _ = ApproveAsync(arg, source);
            else if (verb == "decline") Decline(arg, source);
        };
    }

    public bool IsApplying => _st.State.Phase is UpdatePhase.Applying;

    public UpdateStateDto Snapshot()
    {
        lock (_gate)
        {
            var (mc, loader) = _mods.InstalledVersions();
            _st.State.CurrentMc = mc;
            _st.State.CurrentLoader = loader;
            return System.Text.Json.JsonSerializer.Deserialize<UpdateStateDto>(
                System.Text.Json.JsonSerializer.Serialize(_st.State, Json.Options), Json.Options)!;
        }
    }

    private void Save()
    {
        lock (_gate)
        {
            try { JsonFile.Save(_statePath, _st); } catch (Exception ex) { Console.Error.WriteLine($"update state save: {ex.Message}"); }
        }
    }

    private void SetPhase(UpdatePhase phase, string message)
    {
        lock (_gate)
        {
            _st.State.Phase = phase;
            _st.State.Message = message;
        }
        Log(message);
        Save();
    }

    private void Log(string line)
    {
        lock (_gate)
        {
            _st.State.Log.Add($"{DateTimeOffset.Now:MM-dd HH:mm:ss}  {line}");
            if (_st.State.Log.Count > 400) _st.State.Log.RemoveRange(0, _st.State.Log.Count - 400);
        }
        _console.Agent("[update] " + line);
    }

    private void History(string summary, string outcome)
    {
        lock (_gate)
        {
            _st.State.History.Insert(0, new UpdateHistoryEntry { At = DateTimeOffset.Now, Summary = summary, Outcome = outcome });
            if (_st.State.History.Count > 50) _st.State.History.RemoveRange(50, _st.State.History.Count - 50);
        }
        Save();
        var severity = outcome.StartsWith("Applied") ? "good" : outcome.StartsWith("Declined") ? "info" : "bad";
        _activity.Add("update", severity, $"Update {outcome.Split(':')[0].ToLowerInvariant()}: {summary}", outcome.Contains(':') ? outcome : null);
    }

    private UpdatePlanDto? FindPlan(string id)
    {
        lock (_gate) return _st.State.Plans.FirstOrDefault(p => p.Id == id);
    }

    private static string ContentKey(UpdatePlanDto p)
    {
        var sb = new StringBuilder($"{p.ToMc}|{p.ToLoader}|");
        foreach (var c in p.Changes.Where(c => c.Status == "update").OrderBy(c => c.FileName))
        {
            sb.Append(c.FileName).Append('=').Append(c.Sha1).Append(';');
            // Vanilla Tweaks updates have no checksum up front: the version identifies them.
            if (c.Kind == "datapack") sb.Append(c.ToVersion).Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    // =====================================================================================
    // Background loop: periodic automatic check -> test -> ask for approval
    // =====================================================================================

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), ct); // let the monitor settle after agent start
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var s = _settings.Current;
                var st = _st.State;
                var due = s.UpdateCheckHours > 0 && (st.LastCheck == null || DateTimeOffset.Now - st.LastCheck > TimeSpan.FromHours(s.UpdateCheckHours));
                // A Test lab run owns the machine for now; check again once it's done.
                if (due && _jobs.Current == null && st.Phase is UpdatePhase.Idle or UpdatePhase.Succeeded or UpdatePhase.Failed or UpdatePhase.Blocked)
                    await AutoCycleAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                SetPhase(UpdatePhase.Failed, $"Automatic update check failed: {ex.Message}");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
        }
    }

    /// <summary>Check, pick the best plan, and (if enabled) test it and ask for approval.</summary>
    public async Task AutoCycleAsync(CancellationToken ct)
    {
        var plans = await CheckAsync(null, ct);
        var s = _settings.Current;

        var upgrade = plans.FirstOrDefault(p => p.Kind == "upgrade");
        var mods = plans.FirstOrDefault(p => p.Kind == "mods");

        if (upgrade is { Compatible: false })
        {
            var key = upgrade.ToMc + "|" + string.Join(",", upgrade.Blockers);
            if (!_st.NotifiedBlocked.Contains(key))
            {
                _st.NotifiedBlocked.Add(key);
                Save();
                await _notifier.SendAsync($"Minecraft {upgrade.ToMc} is out (waiting on mods)",
                    $"Not upgrading yet - these mods have no {upgrade.ToMc} build:\n- " + string.Join("\n- ", upgrade.Blockers.Take(10)) +
                    "\n\nThe manager re-checks automatically and will ask you once everything is compatible.", 3, new[] { "hourglass" });
            }
        }

        UpdatePlanDto? chosen = null;
        if (upgrade is { Compatible: true, HasChanges: true } && s.AllowVersionUpgrades) chosen = upgrade;
        else if (mods is { Compatible: true, HasChanges: true }) chosen = mods;

        if (chosen == null)
        {
            var msg = upgrade is { Compatible: false }
                ? $"Up to date for {mods?.FromMc}. Minecraft {upgrade.ToMc} is blocked by {upgrade.Blockers.Count} mod(s)."
                : "Everything is up to date.";
            SetPhase(upgrade is { Compatible: false } ? UpdatePhase.Blocked : UpdatePhase.Idle, msg);
            return;
        }

        var ck = ContentKey(chosen);
        if (_st.DeclinedKeys.Contains(ck))
        {
            SetPhase(UpdatePhase.Idle, $"An update is available ({chosen.Summary}) but you declined this exact set before. Use 'Test' in the app to try it anyway.");
            return;
        }
        if (_st.FailedKeys.TryGetValue(ck, out var why))
        {
            SetPhase(UpdatePhase.Failed, $"Skipping: this exact update already failed its test ({why}). Waiting for newer mod builds.");
            return;
        }

        if (!s.AutoTestUpdates)
        {
            SetPhase(UpdatePhase.Idle, $"Update available: {chosen.Summary}. Auto-testing is off - test it from the app.");
            await _notifier.SendAsync("Minecraft server update available", chosen.Summary + "\n\nOpen the manager app to test it.", 3, new[] { "package" });
            return;
        }

        await TestAsync(chosen.Id, ct);
    }

    // =====================================================================================
    // 1. CHECK
    // =====================================================================================

    public async Task<List<UpdatePlanDto>> CheckAsync(string? targetMc, CancellationToken ct)
    {
        await _op.WaitAsync(ct);
        try
        {
            SetPhase(UpdatePhase.Checking, targetMc == null ? "Checking for updates..." : $"Checking compatibility with Minecraft {targetMc}...");
            var (mc, loader) = _mods.InstalledVersions();
            var stable = await _mr.FabricStableGameVersionsAsync(ct);
            var latestLoader = await _mr.FabricLatestLoaderAsync(ct) ?? loader;

            var plans = new List<UpdatePlanDto>();
            var targetLoader = await _mr.FabricSupportsAsync(mc, latestLoader, ct) ? latestLoader : loader;
            plans.Add(await BuildPlanAsync("mods", mc, loader, mc, targetLoader, ct));

            // Newest stable version above the current one (Fabric meta lists newest first).
            var idx = stable.IndexOf(mc);
            var newer = idx > 0 ? stable.Take(idx).ToList() : idx < 0 ? stable.Take(1).ToList() : new List<string>();
            var upgradeTarget = targetMc ?? newer.FirstOrDefault();
            if (upgradeTarget != null && upgradeTarget != mc)
                plans.Add(await BuildPlanAsync("upgrade", mc, loader, upgradeTarget, latestLoader, ct));

            lock (_gate)
            {
                // Keep a plan that is mid-flight (awaiting approval) rather than replacing it.
                var active = _st.State.ActivePlanId != null ? _st.State.Plans.FirstOrDefault(p => p.Id == _st.State.ActivePlanId) : null;
                _st.State.Plans = plans;
                if (active != null && _st.State.Phase is UpdatePhase.AwaitingApproval or UpdatePhase.WaitingForEmpty)
                {
                    var same = plans.FirstOrDefault(p => ContentKey(p) == ContentKey(active));
                    if (same != null) { _st.State.Plans.Remove(same); }
                    _st.State.Plans.Insert(0, active);
                }
                _st.State.LastCheck = DateTimeOffset.Now;
                _st.State.CurrentMc = mc;
                _st.State.CurrentLoader = loader;
                _st.State.LatestStableMc = stable.FirstOrDefault();
                _st.State.LatestLoader = latestLoader;
            }

            var summary = string.Join("; ", plans.Select(p => $"{p.Kind}: {p.Summary}"));
            SetPhase(UpdatePhase.Idle, "Check complete. " + summary);
            return plans;
        }
        catch (Exception ex)
        {
            SetPhase(UpdatePhase.Failed, $"Update check failed: {ex.Message}");
            throw;
        }
        finally { _op.Release(); }
    }

    private async Task<UpdatePlanDto> BuildPlanAsync(string kind, string fromMc, string fromLoader, string toMc, string toLoader, CancellationToken ct)
    {
        var s = _settings.Current;
        var plan = new UpdatePlanDto
        {
            Id = AgentConfig.RandomToken(9),
            Kind = kind,
            FromMc = fromMc, ToMc = toMc,
            FromLoader = fromLoader, ToLoader = toLoader,
            CreatedAt = DateTimeOffset.Now,
            LiveSignature = _mods.LiveSignature(),
        };

        if (toMc != fromMc && !await _mr.FabricSupportsAsync(toMc, toLoader, ct))
            plan.Blockers.Add($"Fabric loader {toLoader} does not support Minecraft {toMc} yet");

        var mods = await _mods.ScanAsync(ct);
        var installedVersions = await _mr.VersionsFromHashesAsync(mods.Select(m => m.Info.Sha1), ct);

        foreach (var m in mods)
        {
            var info = m.Info;
            var change = new ModChange
            {
                FileName = info.FileName, ModId = info.ModId, Name = info.ModrinthTitle ?? info.Name,
                FromVersion = info.Version, ToVersion = info.Version,
            };
            plan.Changes.Add(change);

            if (!info.Enabled) { change.Status = "disabled"; change.Note = "Disabled - not checked and left as is"; continue; }

            installedVersions.TryGetValue(info.Sha1, out var installed);
            var supportsTargetNow = installed != null && installed.GameVersions.Contains(toMc) && installed.Loaders.Contains("fabric");

            if (info.ModrinthProjectId == null)
            {
                change.Status = "unknown";
                change.Note = "Not found on Modrinth - can't be checked automatically";
                if (kind == "upgrade")
                {
                    if (s.AllowUnverifiedModsOnUpgrade) change.Note += "; relying on the test boot";
                    else plan.Blockers.Add($"{change.Name}: not on Modrinth, so {toMc} support can't be verified (set a Modrinth project for it, or allow unverified mods)");
                }
                continue;
            }

            if (info.Pinned)
            {
                change.Status = "pinned";
                if (kind == "upgrade" && !supportsTargetNow)
                {
                    if (s.AllowUnverifiedModsOnUpgrade) change.Note = $"Pinned; its version doesn't list {toMc} - relying on the test boot";
                    else plan.Blockers.Add($"{change.Name} is pinned, and the pinned version doesn't list Minecraft {toMc}");
                }
                else change.Note = "Pinned - kept exactly as is";
                continue;
            }

            var candidates = await _mr.ProjectVersionsAsync(info.ModrinthProjectId, "fabric", toMc, ct);
            // Don't move a stable mod onto a beta unless betas are allowed; a mod that is already a
            // pre-release (hash-matched beta/alpha, or a -SNAPSHOT build) may follow newer betas.
            var installedIsPreRelease = installed != null
                ? installed.VersionType != "release"
                : info.Version.Contains("SNAPSHOT", StringComparison.OrdinalIgnoreCase) || info.Version.Contains("beta", StringComparison.OrdinalIgnoreCase);
            var pick = _mods.PickVersion(candidates, allowBetaFallback: installedIsPreRelease);
            var file = pick?.PrimaryFile;
            if (pick == null || file == null)
            {
                var onlyBetas = candidates.Any(c => c.VersionType == "beta") ? " (only beta builds exist - allow betas in Schedule & Alerts to use them)" : "";
                if (kind == "upgrade")
                {
                    change.Status = "incompatible";
                    change.Note = $"No Fabric release for {toMc} yet{onlyBetas}";
                    plan.Blockers.Add($"{change.Name}: no Fabric release for Minecraft {toMc} yet{onlyBetas}");
                }
                else
                {
                    change.Status = "current";
                    change.Note = $"No newer {toMc} release on Modrinth{onlyBetas}; keeping the installed jar";
                }
                continue;
            }

            var pickSha1 = file.Hashes.GetValueOrDefault("sha1", "");
            var isSame = pickSha1.Equals(info.Sha1, StringComparison.OrdinalIgnoreCase);
            // Never "update" to something older than what's installed (e.g. installed a newer beta).
            var installedIsNewer = installed != null && candidates.Any(c => c.Id == installed.Id) && installed.DatePublished >= pick.DatePublished;
            var unknownInstalledSameVersion = installed == null && string.Equals(pick.VersionNumber, info.Version, StringComparison.OrdinalIgnoreCase);

            if (isSame || installedIsNewer || unknownInstalledSameVersion)
            {
                change.Status = "current";
                change.Note = isSame ? "Up to date" : "Installed build is already the newest";
                continue;
            }

            change.Status = "update";
            change.ToVersion = pick.VersionNumber;
            change.Url = file.Url;
            change.Sha1 = pickSha1;
            change.Sha512 = file.Hashes.GetValueOrDefault("sha512");
            change.Size = file.Size;
            change.Changelog = string.IsNullOrWhiteSpace(pick.Changelog) ? null : pick.Changelog.Length > 6000 ? pick.Changelog[..6000] + "\n..." : pick.Changelog;
            change.ChangelogUrl = $"https://modrinth.com/mod/{info.ModrinthSlug ?? info.ModrinthProjectId}/version/{pick.Id}";
            change.Note = $"{pick.VersionType}, published {pick.DatePublished:yyyy-MM-dd}" + (info.MatchedBy == "hash" ? "" : $" (matched by {info.MatchedBy})");
        }

        // Data packs of the active world (Modrinth and Vanilla Tweaks). A lookup failure doesn't stop the mod plan.
        try { await _packs.AddPlanChangesAsync(plan, s.AllowUnverifiedModsOnUpgrade, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log($"Data packs not checked: {ex.Message}"); }

        var updates = plan.Changes.Count(c => c.Status == "update" && c.Kind == "mod");
        var packUpdates = plan.Changes.Count(c => c.Status == "update" && c.Kind == "datapack");
        var parts = new List<string>();
        if (toMc != fromMc) parts.Add($"Minecraft {fromMc} -> {toMc}");
        if (toLoader != fromLoader) parts.Add($"Fabric loader {fromLoader} -> {toLoader}");
        if (updates > 0) parts.Add($"{updates} mod update{(updates == 1 ? "" : "s")}");
        if (packUpdates > 0) parts.Add($"{packUpdates} data pack update{(packUpdates == 1 ? "" : "s")}");
        if (plan.Blockers.Count > 0) parts.Add($"BLOCKED by {plan.Blockers.Count}");
        plan.Summary = parts.Count > 0 ? string.Join(", ", parts) : "nothing to update";
        return plan;
    }

    // =====================================================================================
    // 2+3. STAGE & TEST
    // =====================================================================================

    public async Task TestAsync(string planId, CancellationToken ct)
    {
        var plan = FindPlan(planId) ?? throw new InvalidOperationException("Unknown plan - run a check first");
        if (!plan.Compatible) throw new InvalidOperationException("This plan has blockers: " + string.Join("; ", plan.Blockers));
        if (!_op.Wait(0)) throw new InvalidOperationException("Another update operation is running");
        if (!_jobs.TryEnter("Update test"))
        {
            _op.Release();
            throw new InvalidOperationException($"{_jobs.Current} is running - try again when it's finished");
        }
        try
        {
            lock (_gate) _st.State.ActivePlanId = plan.Id;
            SetPhase(UpdatePhase.Testing, $"Testing: {plan.Summary}");
            var result = await StageAndTestAsync(plan, ct);
            lock (_gate) plan.Test = result;
            Save();

            if (result.Passed)
            {
                _st.FailedKeys.Remove(ContentKey(plan));
                SetPhase(UpdatePhase.AwaitingApproval, $"Test passed in {result.BootSeconds:0}s. Waiting for your approval: {plan.Summary}");
                _activity.Add("update", "warn", $"Update ready for approval: {plan.Summary}", $"Test boot passed in {result.BootSeconds:0} s with {result.LoadedMods.Count} mods loaded");
                await RequestApprovalAsync(plan);
            }
            else
            {
                _st.FailedKeys[ContentKey(plan)] = result.Problems.FirstOrDefault() ?? "test failed";
                SetPhase(UpdatePhase.Failed, "Test FAILED - live server untouched. " + string.Join(" | ", result.Problems.Take(3)));
                History(plan.Summary, "Test failed: " + string.Join("; ", result.Problems.Take(3)));
                await _notifier.SendAsync("Update test failed (server untouched)",
                    $"{plan.Summary}\n\nProblems:\n- " + string.Join("\n- ", result.Problems.Take(6)) + "\n\nNothing was changed on the live server.",
                    3, new[] { "warning" });
            }
        }
        catch (Exception ex)
        {
            SetPhase(UpdatePhase.Failed, $"Testing aborted: {ex.Message} (live server untouched)");
        }
        finally
        {
            _jobs.Exit("Update test");
            _op.Release();
        }
    }

    private string StageRoot(UpdatePlanDto plan) => Path.Combine(_cfg.StagingDir, plan.Id);
    private string StageServer(UpdatePlanDto plan) => Path.Combine(StageRoot(plan), "server");

    internal static readonly HashSet<string> SkipTopLevel = new(StringComparer.Ordinal)
    {
        "logs", "crash-reports", "staging", "tools", "www", "debug", "backups", ".restore-tmp",
    };

    private async Task<TestResultDto> StageAndTestAsync(UpdatePlanDto plan, CancellationToken ct)
    {
        var result = new TestResultDto { At = DateTimeOffset.Now };
        var src = _cfg.ServerDir;
        var stage = StageServer(plan);
        var props = PropertiesFile.Load(Path.Combine(src, "server.properties"));
        var levelName = props.Get("level-name") ?? "world";

        // ---- space check
        var worldBytes = DirSize(Path.Combine(src, levelName));
        var free = new DriveInfo(_cfg.StagingDir.Length > 0 ? Path.GetPathRoot(Path.GetFullPath(AgentConfig.DataDir))! : "/").AvailableFreeSpace;
        if (free < worldBytes * 2 + 2L * 1024 * 1024 * 1024)
        {
            result.Problems.Add($"Not enough disk space to stage a test copy (need ~{(worldBytes * 2) / 1073741824.0 + 2:0.0} GB)");
            return result;
        }

        // ---- copy server
        Log("Staging: copying server files...");
        await Shell.RemoveAsync(_cfg.StagingDir, ct);
        Directory.CreateDirectory(stage);
        foreach (var entry in Directory.EnumerateFileSystemEntries(src))
        {
            var name = Path.GetFileName(entry);
            if (SkipTopLevel.Contains(name) || name == levelName || name.EndsWith(".tmp")) continue;
            await Shell.CopyAsync(entry, Path.Combine(stage, name), ct);
        }

        Log($"Staging: snapshotting world '{levelName}' ({worldBytes / 1048576.0:0} MB)...");
        var heldSaves = false;
        try
        {
            if (_server.ActiveState == "active" && _console.DoneSinceStart)
            {
                heldSaves = await _rcon.TrySendAsync("save-off", ct) != null;
                await _rcon.TrySendAsync("save-all flush", ct);
                await Task.Delay(1500, ct);
            }
            await Shell.CopyAsync(Path.Combine(src, levelName), Path.Combine(stage, levelName), ct);
        }
        finally
        {
            if (heldSaves) await _rcon.TrySendAsync("save-on", CancellationToken.None);
        }
        // A copied session.lock from a running server would block the test boot.
        File.Delete(Path.Combine(stage, levelName, "session.lock"));

        // ---- apply changes in staging
        var stageMods = Path.Combine(stage, "mods");
        foreach (var c in plan.Changes.Where(c => c.Status == "update" && c.Kind == "mod"))
        {
            Log($"Staging: {c.Name} {c.FromVersion} -> {c.ToVersion}");
            var dest = Path.Combine(stageMods, c.FileName);
            await _mods.DownloadVerifiedAsync(new Modrinth.MrFile
            {
                Url = c.Url!, Filename = c.FileName,
                Hashes = new Dictionary<string, string> { ["sha1"] = c.Sha1 ?? "", ["sha512"] = c.Sha512 ?? "" }
                    .Where(kv => kv.Value.Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value),
            }, dest, ct);
        }

        // Safety: every swapped jar must still be the same mod (guards against a wrong slug match).
        var stagePacks = Path.Combine(stage, levelName, "datapacks");
        foreach (var c in plan.Changes.Where(c => c.Status == "update" && c.Kind == "datapack"))
        {
            Log($"Staging: data pack {c.Name} {c.FromVersion} -> {c.ToVersion}");
            Directory.CreateDirectory(stagePacks);
            await _packs.StageChangeAsync(c, stagePacks, plan.ToMc, ct);
        }
        Save(); // keeps the new data pack file names for the install step

        var staged = _mods.ScanLocal(stageMods);
        foreach (var c in plan.Changes.Where(c => c.Status == "update" && c.Kind == "mod"))
        {
            var m = staged.FirstOrDefault(x => x.Info.FileName == c.FileName);
            if (m == null || !m.Info.ModId.Equals(c.ModId, StringComparison.OrdinalIgnoreCase))
                result.Problems.Add($"{c.FileName}: the downloaded jar is mod '{m?.Info.ModId}', expected '{c.ModId}' - wrong Modrinth project? Set the correct one in the Mods tab.");
        }
        if (result.Problems.Count > 0) return result;

        if (plan.ToMc != plan.FromMc || plan.ToLoader != plan.FromLoader)
        {
            Log($"Staging: Fabric server launcher for Minecraft {plan.ToMc} / loader {plan.ToLoader}");
            var installer = await _mr.FabricLatestInstallerAsync(ct) ?? throw new IOException("Could not determine Fabric installer version");
            var jar = await _mr.FabricServerLauncherAsync(plan.ToMc, plan.ToLoader, installer, ct);
            var launcher = Path.Combine(stage, "fabric-server-launch.jar");
            await File.WriteAllBytesAsync(launcher, jar, ct);
            var (gotMc, gotLoader) = ModService.ReadInstallInfo(launcher);
            if (gotMc != plan.ToMc || gotLoader != plan.ToLoader)
            {
                result.Problems.Add($"Downloaded launcher reports {gotMc}/{gotLoader}, expected {plan.ToMc}/{plan.ToLoader}");
                return result;
            }
        }

        // ---- isolate the test server from the live one (ports, rcon, management API)
        var livePort = int.TryParse(props.Get("server-port"), out var lp) ? lp : 25565;
        var testPort = FreeTcpPort(25566, livePort);
        var testBedrock = FreeUdpPort(19142);
        var sp = PropertiesFile.Load(Path.Combine(stage, "server.properties"));
        sp.Set("server-port", testPort.ToString());
        sp.Set("query.port", testPort.ToString());
        sp.Set("enable-rcon", "false");
        sp.Set("enable-query", "false");
        sp.Set("management-server-enabled", "false");
        sp.Set("motd", "[update test - not the real server]");
        sp.Save();
        RewritePorts(Path.Combine(stage, "config"), livePort, testPort, testBedrock);
        Log($"Staging: test server on TCP {testPort}, Bedrock UDP {testBedrock}");

        // ---- boot
        await BootTestAsync(stage, levelName, result, ct);

        // The world copy is only needed for the test; free the space now.
        try { await Shell.RemoveAsync(Path.Combine(stage, levelName), ct); } catch { }
        return result;
    }

    internal static long DirSize(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            try { total += f.Length; } catch { }
        }
        return total;
    }

    internal static int FreeTcpPort(int start, int avoid)
    {
        for (var p = start; p < start + 50; p++)
        {
            if (p == avoid) continue;
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch (SocketException) { }
        }
        throw new IOException("No free TCP port for the test server");
    }

    internal static int FreeUdpPort(int start)
    {
        for (var p = start; p < start + 50; p++)
        {
            try
            {
                using var u = new UdpClient(p);
                return p;
            }
            catch (SocketException) { }
        }
        throw new IOException("No free UDP port for the test server");
    }

    /// <summary>Rewrites the live Java/Bedrock ports inside mod configs (Geyser etc.) in the staged copy.</summary>
    internal static void RewritePorts(string configDir, int livePort, int testPort, int testBedrock)
    {
        if (!Directory.Exists(configDir)) return;
        var exts = new[] { ".yml", ".yaml", ".json", ".json5", ".toml", ".properties", ".conf", ".cfg" };
        foreach (var f in Directory.EnumerateFiles(configDir, "*", SearchOption.AllDirectories))
        {
            if (!exts.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            try
            {
                var text = File.ReadAllText(f);
                var updated = Regex.Replace(text, @"(?<![\d.])19132(?![\d])", testBedrock.ToString());
                updated = Regex.Replace(updated, $@"(?<![\d.]){livePort}(?![\d])", testPort.ToString());
                if (updated != text) File.WriteAllText(f, updated);
            }
            catch { }
        }
    }

    [GeneratedRegex(@"\]: Done \(([\d.,]+)s\)!")]
    private static partial Regex DoneRx();
    [GeneratedRegex(@"Loading (\d+) mods:")]
    private static partial Regex LoadingModsRx();
    // Fabric prints a tree: "\t- id ver", "\t   |-- id ver", "\t   |    \-- id ver"
    [GeneratedRegex(@"^\s+[\s|\\\-]*-\s*([A-Za-z0-9_.\-]+) (\S+)\s*$")]
    private static partial Regex ModLineRx();

    private static readonly string[] FatalPatterns =
    {
        "Incompatible mods found", "Incompatible mod set", "Mixin apply failed", "MixinApplyError",
        "MixinTransformerError", "Failed to start the minecraft server", "Encountered an unexpected exception",
        "This crash report has been saved", "UnsupportedClassVersionError", "Could not find required mod",
        "requires version", "Failed to load", "java.lang.NoSuchMethodError", "java.lang.NoClassDefFoundError",
        "Exception in thread \"main\"",
    };

    private async Task BootTestAsync(string stage, string levelName, TestResultDto result, CancellationToken ct)
    {
        var s = _settings.Current;
        var psi = new ProcessStartInfo("java")
        {
            WorkingDirectory = stage,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in s.TestJvmArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add("fabric-server-launch.jar");
        psi.ArgumentList.Add("nogui");

        var lines = new List<string>();
        var logPath = Path.Combine(Path.GetDirectoryName(stage)!, "test-boot.log");
        await using var logFile = new StreamWriter(logPath) { AutoFlush = true };
        var done = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sw = Stopwatch.StartNew();

        void OnLine(string? line)
        {
            if (line == null) return;
            lock (lines)
            {
                lines.Add(line);
                logFile.WriteLine(line);
            }
            var m = DoneRx().Match(line);
            if (m.Success) done.TrySetResult(sw.Elapsed.TotalSeconds);
        }

        Log("Test boot: starting staged server (this can take several minutes for a version upgrade)...");
        using var proc = Process.Start(psi) ?? throw new IOException("Could not start java");
        proc.OutputDataReceived += (_, e) => OnLine(e.Data);
        proc.ErrorDataReceived += (_, e) => OnLine(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        var exited = proc.WaitForExitAsync(ct);
        var timeout = Task.Delay(TimeSpan.FromSeconds(s.TestBootTimeoutSeconds), ct);
        var first = await Task.WhenAny(done.Task, exited, timeout);

        if (first == done.Task)
        {
            result.BootSeconds = sw.Elapsed.TotalSeconds;
            Log($"Test boot: reached Done after {result.BootSeconds:0}s; letting it run 45s to catch late errors...");
            await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(45), ct));
            if (proc.HasExited)
                result.Problems.Add($"Test server exited by itself shortly after starting (exit code {proc.ExitCode})");
            else
            {
                await proc.StandardInput.WriteLineAsync("stop");
                await proc.StandardInput.FlushAsync();
                var stopped = await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(120), ct));
                if (stopped != exited)
                {
                    result.Warnings.Add("Test server didn't stop within 2 minutes of 'stop' and was killed");
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
                else if (proc.ExitCode != 0)
                    result.Warnings.Add($"Test server exit code {proc.ExitCode} after stop");
            }
        }
        else if (first == exited)
        {
            result.Problems.Add($"Test server exited before finishing startup (exit code {proc.ExitCode})");
        }
        else
        {
            result.Problems.Add($"Test server didn't finish starting within {s.TestBootTimeoutSeconds}s");
            try { proc.Kill(entireProcessTree: true); } catch { }
        }
        try { await proc.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)); } catch { }

        List<string> all;
        lock (lines) all = lines.ToList();

        // ---- analyse output
        // Lines the live server already logs today are pre-existing noise, not caused by the update.
        var baseline = LiveBaseline();
        bool IsNew(string l) => !baseline.Contains(Normalize(l));

        foreach (var pat in FatalPatterns)
        {
            var hit = all.FirstOrDefault(l => l.Contains(pat, StringComparison.OrdinalIgnoreCase) && IsNew(l));
            if (hit == null) continue;
            // Generic phrases only count when logged at ERROR/FATAL level.
            if (pat is "Failed to load" or "requires version" && !CrashReports.ErrorLine.IsMatch(hit)) continue;
            result.Problems.Add("Log: " + Trim(hit));
        }
        var crashDir = Path.Combine(stage, "crash-reports");
        if (Directory.Exists(crashDir))
            foreach (var f in Directory.GetFiles(crashDir))
                result.Problems.Add($"Crash report {Path.GetFileName(f)}: {CrashReports.Summarize(File.ReadAllText(f))}");

        foreach (var l in all.Where(l => CrashReports.ErrorLine.IsMatch(l) && IsNew(l)).Distinct().Take(20))
            result.Warnings.Add(Trim(l));

        // Every enabled mod must appear in Fabric's "Loading N mods:" listing.
        var loadIdx = all.FindIndex(l => LoadingModsRx().IsMatch(l));
        if (loadIdx >= 0)
        {
            for (var i = loadIdx + 1; i < all.Count; i++)
            {
                var m = ModLineRx().Match(all[i]);
                if (!m.Success) break;
                result.LoadedMods.Add($"{m.Groups[1].Value} {m.Groups[2].Value}");
            }
            var loadedIds = result.LoadedMods.Select(x => x.Split(' ')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in _mods.ScanLocal(Path.Combine(stage, "mods")).Where(m => m.Info.Enabled && m.HasFabricMeta))
                if (!loadedIds.Contains(mod.Info.ModId))
                    result.Problems.Add($"Mod {mod.Info.Name} ({mod.Info.ModId}) did not load");
        }
        else if (result.Problems.Count == 0)
        {
            result.Warnings.Add("Couldn't find Fabric's mod list in the output, so per-mod loading wasn't verified");
        }

        result.Problems = result.Problems.Distinct().ToList();
        result.Passed = result.Problems.Count == 0 && result.BootSeconds > 0;
        result.LogTail = string.Join("\n", all.TakeLast(80));
        Log(result.Passed ? "Test boot PASSED" : "Test boot FAILED: " + string.Join(" | ", result.Problems.Take(3)));
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] + "..." : s;

    /// <summary>Message part of a log line (drops the timestamp and thread name).</summary>
    private static string Normalize(string line)
    {
        var i = line.IndexOf("]: ", StringComparison.Ordinal);
        return (i >= 0 ? line[(i + 3)..] : line).Trim();
    }

    private HashSet<string> LiveBaseline()
    {
        var set = new HashSet<string>();
        try
        {
            var path = Path.Combine(_cfg.ServerDir, "logs", "latest.log");
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            while (r.ReadLine() is { } l) set.Add(Normalize(l));
        }
        catch { }
        return set;
    }

    // =====================================================================================
    // 4. APPROVAL
    // =====================================================================================

    private async Task RequestApprovalAsync(UpdatePlanDto plan)
    {
        var lines = new List<string> { plan.Summary, "" };
        lines.AddRange(plan.Changes.Where(c => c.Status == "update").Take(14).Select(c => $"- {c.Name}: {c.FromVersion} -> {c.ToVersion}"));
        lines.Add("");
        lines.Add($"Tested OK on a copy of your world (booted in {plan.Test?.BootSeconds:0}s, {plan.Test?.LoadedMods.Count} mods loaded).");
        lines.Add(_settings.Current.ApplyOnlyWhenEmpty
            ? "If approved, it installs the next time nobody is online (backup first, automatic rollback if anything breaks)."
            : "If approved, it installs right away after an in-game countdown (backup first, automatic rollback if anything breaks).");
        await _notifier.SendAsync(plan.Kind == "upgrade" ? $"Approve Minecraft {plan.ToMc} upgrade?" : plan.Changes.Any(c => c.Status == "update" && c.Kind == "mod") ? "Approve server mod updates?" : "Approve data pack updates?",
            string.Join("\n", lines), 3, new[] { "arrow_up" },
            new[] { new Notifier.NtfyAction("Approve", $"approve {plan.Id}"), new Notifier.NtfyAction("Decline", $"decline {plan.Id}") });
    }

    public void Decline(string planId, string source)
    {
        var plan = FindPlan(planId);
        if (plan == null || _st.State.ActivePlanId != planId || _st.State.Phase != UpdatePhase.AwaitingApproval)
        {
            Log($"Ignored decline from {source} for plan {planId} (not awaiting approval)");
            return;
        }
        _st.DeclinedKeys.Add(ContentKey(plan));
        _notifier.Resolve(planId, $"Declined ({source})");
        lock (_gate) _st.State.ActivePlanId = null;
        History(plan.Summary, $"Declined ({source})");
        SetPhase(UpdatePhase.Idle, $"Update declined ({source}). It won't be offered again until something newer comes out.");
        _ = Shell.RemoveAsync(_cfg.StagingDir);
    }

    public async Task ApproveAsync(string planId, string source)
    {
        var plan = FindPlan(planId);
        if (plan == null || _st.State.ActivePlanId != planId || _st.State.Phase != UpdatePhase.AwaitingApproval)
        {
            Log($"Ignored approval from {source} for plan {planId} (not awaiting approval)");
            return;
        }
        Log($"Approved via {source}");
        _notifier.Resolve(planId, $"Approved ({source})");
        await _notifier.SendAsync("Update approved", $"{plan.Summary}\nWill install " +
            (_settings.Current.ApplyOnlyWhenEmpty ? "as soon as the server is empty." : "now."), 2, new[] { "white_check_mark" });
        _ = Task.Run(() => ApplyAsync(plan, CancellationToken.None));
    }

    // =====================================================================================
    // 5+6. APPLY & ROLLBACK
    // =====================================================================================

    private async Task ApplyAsync(UpdatePlanDto plan, CancellationToken ct)
    {
        if (!_op.Wait(0)) { Log("Apply skipped: another update operation is running"); return; }
        var holdsJob = false;
        try
        {
            // An approved update waits for a running Test lab test rather than fighting it for the server.
            await _jobs.EnterAsync("Update install", busy => SetPhase(UpdatePhase.WaitingForEmpty, $"Approved. Waiting for '{busy}' to finish..."), ct);
            holdsJob = true;
            var s = _settings.Current;
            if (_mods.LiveSignature() != plan.LiveSignature)
            {
                SetPhase(UpdatePhase.Failed, "Mods or launcher changed since this update was tested - not applying. Re-check to test again.");
                return;
            }
            if (!Directory.Exists(StageServer(plan)))
            {
                SetPhase(UpdatePhase.Failed, "Staged files are gone (agent restarted?). Re-check and test again.");
                return;
            }

            // Wait for an empty server.
            if (s.ApplyOnlyWhenEmpty && _players.OnlineNames.Count > 0)
            {
                SetPhase(UpdatePhase.WaitingForEmpty, $"Approved. Waiting for players to log off ({string.Join(", ", _players.OnlineNames)})...");
                var until = DateTime.UtcNow + TimeSpan.FromHours(Math.Max(1, s.MaxWaitForEmptyHours));
                while (_players.OnlineNames.Count > 0 && DateTime.UtcNow < until)
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                if (_players.OnlineNames.Count > 0)
                    Log($"Still not empty after {s.MaxWaitForEmptyHours}h; applying with a 5 minute warning");
            }

            SetPhase(UpdatePhase.Applying, $"Applying: {plan.Summary}");
            var wasRunning = _server.IsUp;
            var countdown = _players.OnlineNames.Count > 0 ? Math.Max(300, s.RestartWarningSeconds) : 0;
            if (wasRunning) await _server.StopAsync(countdown, ct);

            // Snapshot everything the swap touches + a world backup.
            var rb = _cfg.RollbackDir;
            await Shell.RemoveAsync(rb, ct);
            Directory.CreateDirectory(rb);
            foreach (var name in SwapTargets)
            {
                var p = Path.Combine(_cfg.ServerDir, name);
                if (File.Exists(p) || Directory.Exists(p)) await Shell.CopyAsync(p, Path.Combine(rb, name), ct);
            }
            Log("Snapshot of mods/config/launcher/libraries saved for rollback");
            var backup = await _backups.CreateAsync("pre-update", plan.Kind == "upgrade" ? $"before-{plan.ToMc}" : "before-mods", ct);
            lock (_gate)
            {
                _st.LastRollbackBackup = backup.Name;
                _st.LastRollbackSummary = plan.Summary;
            }
            Save();
            Log($"World backed up: {backup.Name}");

            // Swap in the tested files (config/ stays live - the staged one has test ports in it).
            var stage = StageServer(plan);
            foreach (var name in new[] { "mods", "fabric-server-launch.jar", "versions", "libraries", ".fabric" })
            {
                var from = Path.Combine(stage, name);
                if (!File.Exists(from) && !Directory.Exists(from)) continue;
                var to = Path.Combine(_cfg.ServerDir, name);
                await Shell.RemoveAsync(to, ct);
                await Shell.CopyAsync(from, to, ct);
            }
            // Tested data packs into the live world (the pre-update backup above covers a rollback).
            var livePacks = _packs.DatapacksDir;
            foreach (var c in plan.Changes.Where(c => c.Status == "update" && c.Kind == "datapack" && c.ToFileName != null))
            {
                var from = Path.Combine(stage, _packs.LevelName, "datapacks", c.ToFileName!);
                if (!File.Exists(from)) continue;
                var old = Path.Combine(livePacks, c.FileName);
                if (File.Exists(old)) File.Delete(old); else if (Directory.Exists(old)) Directory.Delete(old, true);
                File.Copy(from, Path.Combine(livePacks, c.ToFileName!), overwrite: true);
            }
            Log("Tested files installed; starting server");

            var problem = await StartAndVerifyAsync(ct);
            if (problem == null)
            {
                lock (_gate) _st.State.ActivePlanId = null;
                SetPhase(UpdatePhase.Succeeded, $"Update applied successfully: {plan.Summary}");
                History(plan.Summary, "Applied");
                _st.NotifiedBlocked.Clear();
                Save();
                await _notifier.SendAsync("Server updated", $"{plan.Summary}\nThe server is back up and healthy.", 3, new[] { "tada" });
                await Shell.RemoveAsync(_cfg.StagingDir, ct);
                if (!wasRunning) await _server.StopAsync(0, ct);
                return;
            }

            Log($"Live start failed: {problem}. Rolling back...");
            await RollbackAsync(ct);
            _st.FailedKeys[ContentKey(plan)] = problem;
            SetPhase(UpdatePhase.Failed, $"Update failed on the live server ({problem}) and was rolled back.");
            History(plan.Summary, $"Rolled back: {problem}");
            await _notifier.SendAsync("Update failed - rolled back",
                $"{plan.Summary}\n\nProblem: {problem}\n\nThe previous mods, launcher and world were restored and the server restarted.", 5, new[] { "rotating_light" });
        }
        catch (Exception ex)
        {
            SetPhase(UpdatePhase.Failed, $"Apply failed: {ex.Message}. Attempting rollback...");
            try
            {
                await RollbackAsync(CancellationToken.None);
                Log("Rollback complete");
            }
            catch (Exception rex)
            {
                Log($"ROLLBACK FAILED: {rex.Message}. Manual attention needed: snapshot is in {_cfg.RollbackDir}");
            }
            await _notifier.SendAsync("Update failed", $"{ex.Message}\nA rollback was attempted - please check the server.", 5, new[] { "rotating_light" });
        }
        finally
        {
            if (holdsJob) _jobs.Exit("Update install");
            _op.Release();
        }
    }

    private static readonly string[] SwapTargets = { "mods", "config", "fabric-server-launch.jar", "versions", "libraries", ".fabric", "server.properties" };

    /// <summary>Returns null if the server came up and stayed healthy, or a description of what went wrong.</summary>
    private async Task<string?> StartAndVerifyAsync(CancellationToken ct)
    {
        var crashBefore = _crashes.ListCrashes().FirstOrDefault()?.Name;
        await _server.StartAsync();
        if (!await _server.WaitForDoneAsync(TimeSpan.FromSeconds(Math.Max(600, _settings.Current.TestBootTimeoutSeconds)), ct))
            return "server did not finish starting";
        Log("Server reached Done; watching it for 3 minutes...");
        for (var i = 0; i < 18; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            await _server.RefreshAsync();
            if (_server.ActiveState != "active") return $"server stopped after starting (systemd: {_server.ActiveState})";
            var newest = _crashes.ListCrashes().FirstOrDefault();
            if (newest != null && newest.Name != crashBefore) return $"crash report {newest.Name}: {newest.Summary}";
        }
        return null;
    }

    private async Task RollbackAsync(CancellationToken ct)
    {
        var rb = _cfg.RollbackDir;
        if (!Directory.Exists(rb) || !Directory.EnumerateFileSystemEntries(rb).Any())
            throw new InvalidOperationException("No rollback snapshot available");

        _server.ExpectedDowntime = true;
        await _server.RefreshAsync();
        if (_server.IsUp) await _server.StopAsync(0, ct);

        foreach (var name in SwapTargets)
        {
            var from = Path.Combine(rb, name);
            if (!File.Exists(from) && !Directory.Exists(from)) continue;
            var to = Path.Combine(_cfg.ServerDir, name);
            await Shell.RemoveAsync(to, ct);
            await Shell.CopyAsync(from, to, ct);
        }
        if (_st.LastRollbackBackup != null)
        {
            Log($"Restoring world from {_st.LastRollbackBackup}");
            await _backups.RestoreWorldOfflineAsync(_st.LastRollbackBackup, ct);
        }
        await _server.StartAsync();
        var ok = await _server.WaitForDoneAsync(TimeSpan.FromMinutes(10), ct);
        Log(ok ? "Rolled-back server is up" : "Rolled-back server did not report Done - check the console");
    }

    /// <summary>Manual "undo the last update" from the app.</summary>
    public async Task RollbackLastAsync(CancellationToken ct)
    {
        if (!_op.Wait(0)) throw new InvalidOperationException("Another update operation is running");
        if (!_jobs.TryEnter("Update rollback"))
        {
            _op.Release();
            throw new InvalidOperationException($"{_jobs.Current} is running - try again when it's finished");
        }
        try
        {
            SetPhase(UpdatePhase.Applying, $"Rolling back: {_st.LastRollbackSummary}");
            await RollbackAsync(ct);
            History(_st.LastRollbackSummary ?? "last update", "Manually rolled back");
            SetPhase(UpdatePhase.Idle, "Rolled back to the state before the last update.");
        }
        catch (Exception ex)
        {
            SetPhase(UpdatePhase.Failed, $"Rollback failed: {ex.Message}");
            throw;
        }
        finally
        {
            _jobs.Exit("Update rollback");
            _op.Release();
        }
    }

    public bool CanRollback => Directory.Exists(_cfg.RollbackDir) && _st.LastRollbackBackup != null;

    public void Cancel()
    {
        lock (_gate)
        {
            if (_st.State.Phase is UpdatePhase.AwaitingApproval or UpdatePhase.Blocked or UpdatePhase.Failed or UpdatePhase.Succeeded)
            {
                _st.State.ActivePlanId = null;
                _st.State.Phase = UpdatePhase.Idle;
                _st.State.Message = "Dismissed";
            }
        }
        Save();
    }
}
