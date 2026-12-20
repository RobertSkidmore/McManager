using System.Text.RegularExpressions;
using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #9 Backup fire drill: restores a backup into a throwaway copy of the server, checks every chunk
/// in it, boots it, and confirms the world really loads - so you find out a backup is broken now,
/// not on the day you need it. Can run weekly on its own (Schedule &amp; alerts).
/// </summary>
public partial class FireDrillTest(LabServices s) : ILabTest
{
    public LabTestInfo Info
    {
        get
        {
            var backups = s.Backups.List();
            var choices = new List<string> { "latest" };
            var labels = new List<string> { backups.Count > 0 ? $"Newest ({backups[0].Name})" : "Newest" };
            foreach (var b in backups.Take(25))
            {
                choices.Add(b.Name);
                labels.Add($"{b.CreatedAt.LocalDateTime:yyyy-MM-dd HH:mm} - {b.Kind} ({b.SizeBytes / 1048576.0:0} MB)");
            }
            return new LabTestInfo
            {
                Id = "fire-drill", Name = "Backup fire drill", Group = "Safety drills", Icon = "ArchiveArrowBack24", UsesSandbox = true, Heavy = true,
                Duration = "3-8 minutes",
                Description = "Restores a backup into a throwaway copy of the server, checks every chunk in it, starts it and confirms the world really loads - " +
                              "so you find out a backup is broken now, not the day you need it. Your server and backups aren't touched.",
                Options = new()
                {
                    new() { Key = "backup", Label = "Backup to test", Kind = "choice", Default = "latest", Choices = choices, ChoiceLabels = labels },
                    new() { Key = "scan", Label = "Check every chunk in the backup", Kind = "bool", Default = "true" },
                },
            };
        }
    }

    [GeneratedRegex(@"\[(-?\d+)\]")]
    private static partial Regex SeedRx();

    private static readonly string[] ChunkErrors =
    {
        "Couldn't load chunk", "Failed to read chunk", "Couldn't read chunk", "corrupt", "Recreating", "Failed to load", "Exception reading",
        "Unable to read", "Error loading", "Chunk file at", "is missing level data",
    };

    private record Check(string Name, string Sev, string Result);

    public async Task RunAsync(LabRun run)
    {
        var all = s.Backups.List();
        if (all.Count == 0) throw new LabAbortException("There are no backups yet - make one on the Backups page first.");
        var pick = run.Opt("backup") is { Length: > 0 } b && b != "latest" ? all.FirstOrDefault(x => x.Name == b) : all[0];
        if (pick == null) throw new LabAbortException($"Backup '{run.Opt("backup")}' doesn't exist any more.");
        var checks = new List<Check>();
        var path = Path.Combine(s.Cfg.BackupDir, pick.Name);
        var age = DateTimeOffset.Now - pick.CreatedAt;
        var interval = s.Settings.Current.BackupIntervalHours;
        checks.Add(new("Backup age", interval > 0 && age > TimeSpan.FromHours(interval * 2 + 1) ? "warn" : "good",
            $"{Dur(age)} old" + (interval > 0 ? $" (backups are set to run every {interval} h)" : "")));

        // ---- 1. restore into a copy
        await using var sb = await Sandbox.CreateAsync(run, new Sandbox.Spec { CopyWorld = false, WorldFromBackup = path, ExtraDiskGb = 2 });
        checks.Add(new("Archive opens and has a world", "good", $"{pick.Name} ({pick.SizeBytes / 1048576.0:0} MB)"));
        run.Progress(0.25);

        // ---- 2. every chunk
        ScanResult? scan = null;
        List<ScanIssue> issues = new();
        if (run.OptBool("scan"))
        {
            run.Phase("Checking every chunk in the backup");
            scan = await Task.Run(() => WorldScanner.Scan(sb.WorldDir, true, true, Math.Max(2, Environment.ProcessorCount / 2), null, p => run.Progress(0.25 + 0.35 * p), run.Ct));
            issues = scan.Issues;
            checks.Add(new("Chunks readable", issues.Count == 0 ? "good" : "bad",
                issues.Count == 0 ? $"all {scan.Chunks:N0} chunk records verified" : $"{issues.Count} damaged of {scan.Chunks:N0}"));
        }

        // ---- 3. players
        var backupPlayers = CountPlayers(sb.WorldDir);
        var livePlayers = CountPlayers(Path.Combine(s.ServerDir, s.LevelName));
        checks.Add(new("Player data", backupPlayers == 0 && livePlayers > 0 ? "bad" : backupPlayers < livePlayers ? "info" : "good",
            $"{backupPlayers} player file{(backupPlayers == 1 ? "" : "s")} (the live world has {livePlayers}" + (backupPlayers < livePlayers ? " - players who joined since the backup aren't in it" : "") + ")"));

        // ---- 4. boot it
        var (jvm, _, _) = run.SandboxJvm(run.LiveJvmArgs());
        sb.JvmArgs = jvm;
        run.Phase("Starting the restored copy");
        double boot;
        try { boot = await sb.StartAsync(nice: run.Nice); }
        catch (IOException ex)
        {
            checks.Add(new("Server starts with this world", "bad", ex.Message.Split('\n')[0]));
            Report(run, pick, checks, issues, scan);
            return;
        }
        checks.Add(new("Server starts with this world", "good", $"ready in {boot:0} s"));
        run.Progress(0.75);

        // ---- 5. world really loads: force-load the spawn chunk and check it's live
        var spawn = Sandbox.WorldSpawn(sb.WorldDir);
        await sb.TryCmdAsync($"forceload add {spawn.X} {spawn.Z}");
        await run.Delay(TimeSpan.FromSeconds(4));
        var loaded = WorldService.ParseCount(await sb.TryCmdAsync($"execute if loaded {spawn.X} 64 {spawn.Z}")) > 0;
        await sb.TryCmdAsync($"forceload remove {spawn.X} {spawn.Z}");
        checks.Add(new("Spawn area loads", loaded ? "good" : "bad", loaded ? $"chunk at {spawn.X}, {spawn.Z} loaded fine" : "the spawn chunk didn't load"));

        // ---- 6. same world as the live one?
        var seedB = SeedRx().Match(await sb.TryCmdAsync("seed") ?? "") is { Success: true } mb ? mb.Groups[1].Value : null;
        var seedL = s.LiveReady && SeedRx().Match(await s.Rcon.TrySendAsync("seed", run.Ct) ?? "") is { Success: true } ml ? ml.Groups[1].Value : null;
        if (seedB != null && seedL != null)
            checks.Add(new("Same world as the live server", seedB == seedL ? "good" : "warn", seedB == seedL ? "seed matches" : $"different seed ({seedB} vs {seedL})"));

        // ---- 7. errors while loading
        await run.Delay(TimeSpan.FromSeconds(5));
        var lines = sb.LinesSinceBoot();
        var bad = lines.Where(l => ChunkErrors.Any(e => l.Contains(e, StringComparison.OrdinalIgnoreCase)) && CrashReports.ErrorLine.IsMatch(l)).Distinct().Take(10).ToList();
        checks.Add(new("No world errors while loading", bad.Count == 0 ? "good" : "bad", bad.Count == 0 ? "clean" : string.Join("\n", bad.Select(l => l.Length > 200 ? l[..200] + "…" : l))));

        run.Phase("Stopping the restored copy");
        await sb.StopAsync();
        checks.Add(new("Stops cleanly", sb.Running ? "warn" : "good", sb.Running ? "had to be killed" : "yes"));
        Report(run, pick, checks, issues, scan);
    }

    private static int CountPlayers(string world)
    {
        foreach (var dir in new[] { Path.Combine(world, "players", "data"), Path.Combine(world, "playerdata") })
            if (Directory.Exists(dir)) return Directory.GetFiles(dir, "*.dat").Length;
        return 0;
    }

    private static void Report(LabRun run, BackupInfo pick, List<Check> checks, List<ScanIssue> issues, ScanResult? scan)
    {
        var rep = run.Report;
        var t = new LabTable { Title = $"Drill: {pick.Name}", Columns = new() { "Check", "Result" } };
        foreach (var c in checks) t.Rows.Add(new() { C(c.Name, c.Sev == "info" ? null : c.Sev), C(c.Result, c.Sev == "info" ? null : c.Sev) });
        rep.Tables.Add(t);
        if (issues.Count > 0) rep.Tables.Add(WorldScanner.IssueTable(issues, "Damaged chunks in the backup"));
        var failed = checks.Where(c => c.Sev == "bad").ToList();
        var warned = checks.Where(c => c.Sev == "warn").ToList();
        rep.Outcome = failed.Count > 0 ? "bad" : warned.Count > 0 ? "warn" : "good";
        rep.Headline = failed.Count > 0
            ? $"The backup from {pick.CreatedAt.LocalDateTime:MMM d, HH:mm} failed the drill: {failed[0].Name.ToLowerInvariant()} - {failed[0].Result.Split('\n')[0]}"
            : $"The backup from {pick.CreatedAt.LocalDateTime:MMM d, HH:mm} restores and runs fine" + (scan != null ? $" ({scan.Chunks:N0} chunks verified)." : ".");
        if (failed.Count > 0)
            run.Finding("bad", rep.Headline, "Make a fresh backup now (Backups page) and run the drill on it. If that one fails too, the live world may have the same problem - run the World corruption scan.");
        else run.Finding(rep.Outcome, rep.Headline);
        foreach (var w in warned) run.Finding("warn", $"{w.Name}: {w.Result}");
        rep.Metrics["passed"] = failed.Count == 0 ? 1 : 0;
    }
}
