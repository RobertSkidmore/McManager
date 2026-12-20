using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>A repeatable "normal busy evening" load: N players circling in pre-generated terrain.</summary>
public static class StandardLoad
{
    public const double LoopRadius = 96;

    public static List<Layout.Home> Homes(Sandbox sb, int n, int rd)
    {
        var spawn = Sandbox.WorldSpawn(sb.WorldDir);
        return Layout.Ring(spawn.X, spawn.Z, n, 2 * (rd * 16 + LoopRadius) + 64);
    }

    public static async Task PregenAsync(LabRun run, Sandbox sb, List<Layout.Home> homes, int rd, double progressFrom, double progressTo)
    {
        var radius = 2 * LoopRadius + rd * 16 + 48;
        run.Phase($"Pre-generating the test area ({homes.Count} areas; existing chunks are skipped)");
        await SandboxChunky.PregenAsync(run, sb, homes.Select(h => (h.X, h.Z, radius)).ToList(),
            p => run.Progress(progressFrom + (progressTo - progressFrom) * p));
    }

    public static async Task<BotFleet> StartAsync(LabRun run, Sandbox sb, List<Layout.Home> homes, double speed = 8)
    {
        var fleet = new BotFleet(run, sb) { Speed = speed, LoopRadius = LoopRadius };
        foreach (var h in homes) await fleet.SpawnAsync("loop", h.X, h.Z, h.Yaw + 90);
        fleet.StartMoving();
        return fleet;
    }

    public static int DefaultPlayers(LabRun run) => Math.Clamp(Math.Max(4, run.PlayerHistory().Peak), 2, 24);
}

/// <summary>
/// #4 Memory & garbage collection tuning: the same load is run with different Java settings
/// (your current ones, tuned G1 "Aikar's flags", ZGC, generational Shenandoah, smaller heaps) and
/// compared on tick time, lag spikes and GC pauses. Your current settings run twice (first and
/// last) so run-to-run noise is visible.
/// </summary>
public class GcTuningTest(LabServices s) : ILabTest
{
    public LabTestInfo Info => new()
    {
        Id = "gc-tuning", Name = "Memory & GC tuning", Group = "Performance tuning", Icon = "Memory16",
        UsesSandbox = true, Heavy = true, Duration = "30-60 min",
        Description = "Runs the same simulated busy evening with different Java memory settings - your current ones, tuned G1 (Aikar's flags), ZGC, Shenandoah " +
                      "and smaller heaps - and compares tick time, lag spikes and garbage-collection pauses. Recommends the best Java command line.",
        Options = new()
        {
            new() { Key = "players", Label = "Simulated players", Kind = "int", Default = "0", Min = 0, Max = 32, Help = "0 = your busiest recent player count (at least 4)." },
            new() { Key = "rd", Label = "Render distance (0 = yours)", Kind = "int", Default = "0", Min = 0, Max = 64 },
            new() { Key = "collectors", Label = "Also try other garbage collectors (ZGC, Shenandoah)", Kind = "bool", Default = "true" },
            new() { Key = "heaps", Label = "Also try smaller heap sizes", Kind = "bool", Default = "true",
                Help = "Shows whether the server really needs all the memory it's given." },
            new() { Key = "precision", Label = "Measurement per setting", Kind = "choice", Default = "normal",
                Choices = new() { "quick", "normal", "thorough" }, ChoiceLabels = new() { "Quick (90 s)", "Normal (3 min)", "Thorough (6 min)" } },
            CommonOptions.PauseBackgroundGen,
            CommonOptions.StopLive,
        },
    };

    private sealed record Config(string Name, List<string> Args, string Note);

    private sealed class Outcome
    {
        public Config Cfg = null!;
        public CellResult? R;
        public int Gcs;
        public double PauseTotalMs, LongestPauseMs, LiveAfterGcMb, BootS;
        public double Minutes;
        public string? Error;
        public double Score => R == null ? double.MaxValue : R.AvgMspt + 0.3 * R.P99Max + 0.2 * LongestPauseMs;
    }

    private static readonly string[] AikarCommon =
    {
        "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=200", "-XX:+UnlockExperimentalVMOptions", "-XX:+DisableExplicitGC",
        "-XX:G1HeapWastePercent=5", "-XX:G1MixedGCCountTarget=4", "-XX:G1MixedGCLiveThresholdPercent=90", "-XX:G1RSetUpdatingPauseTimePercent=5",
        "-XX:SurvivorRatio=32", "-XX:+PerfDisableSharedMem", "-XX:MaxTenuringThreshold=1",
    };

    /// <summary>Aikar's flags. The starting heap stays like yours (not -Xms = -Xmx) so memory use is compared fairly.</summary>
    private static List<string> Aikar(double heapMb, double startMb)
    {
        var big = heapMb >= 12 * 1024;
        var a = new List<string> { $"-Xms{(int)Math.Min(startMb, heapMb)}M", $"-Xmx{(int)heapMb}M" };
        a.AddRange(AikarCommon);
        a.AddRange(big
            ? new[] { "-XX:G1NewSizePercent=40", "-XX:G1MaxNewSizePercent=50", "-XX:G1HeapRegionSize=16M", "-XX:G1ReservePercent=15", "-XX:InitiatingHeapOccupancyPercent=20" }
            : new[] { "-XX:G1NewSizePercent=30", "-XX:G1MaxNewSizePercent=40", "-XX:G1HeapRegionSize=8M", "-XX:G1ReservePercent=20", "-XX:InitiatingHeapOccupancyPercent=15" });
        return a;
    }

    private static async Task<bool> JvmSupports(params string[] flags)
    {
        try
        {
            var args = flags.ToList();
            args.Add("-version");
            return (await Shell.RunAsync("java", args, timeout: TimeSpan.FromSeconds(20))).Ok;
        }
        catch { return false; }
    }

    public async Task RunAsync(LabRun run)
    {
        var live = s.LiveProps;
        var liveRd = int.TryParse(live.Get("view-distance"), out var lv) ? lv : 10;
        var rd = run.OptInt("rd", 0, 0, 64) is var r0 && r0 > 0 ? r0 : liveRd;
        var players = run.OptInt("players", 0, 0, 32) is var p0 && p0 > 0 ? p0 : StandardLoad.DefaultPlayers(run);
        var measure = TimeSpan.FromSeconds(run.Opt("precision") switch { "quick" => 90, "thorough" => 360, _ => 180 });
        var warm = TimeSpan.FromSeconds(run.Opt("precision") == "quick" ? 40 : 60);

        // ---- configurations
        var liveArgs = run.LiveJvmArgs();
        var (current, heap, memNote) = run.SandboxJvm(liveArgs);
        if (memNote != null) run.Finding("info", memNote);
        var others = liveArgs.Where(a => !a.StartsWith("-Xm") && !a.StartsWith("-XX:") && a != "-XX:+AlwaysPreTouch").ToList(); // e.g. -D properties
        List<string> With(IEnumerable<string> a) { var l = a.ToList(); l.AddRange(others); return l; }
        var start = Math.Min(LabRun.ParseHeapMb(current, "-Xms") ?? 1024, heap);
        var configs = new List<Config>
        {
            new("Your current settings", current, string.Join(' ', liveArgs)),
            new("G1 tuned (Aikar's flags)", With(Aikar(heap, start)), "The widely used Minecraft-tuned G1 settings, same heap size"),
        };
        if (run.OptBool("collectors"))
        {
            if (await JvmSupports("-XX:+UseZGC"))
                configs.Add(new("ZGC", With(new[] { $"-Xms{(int)start}M", $"-Xmx{(int)heap}M", "-XX:+UseZGC" }), "Low-pause collector (generational in Java 21+)"));
            if (await JvmSupports("-XX:+UseShenandoahGC", "-XX:ShenandoahGCMode=generational"))
                configs.Add(new("Shenandoah (generational)", With(new[] { $"-Xms{(int)start}M", $"-Xmx{(int)heap}M", "-XX:+UseShenandoahGC", "-XX:ShenandoahGCMode=generational" }), "Low-pause collector"));
        }
        if (run.OptBool("heaps"))
            foreach (var frac in new[] { 0.5, 0.75 })
            {
                var h = Math.Floor(heap * frac / 512) * 512;
                if (h >= 3072) configs.Add(new($"G1 tuned, {h / 1024:0.#} GB heap", With(Aikar(h, start)), $"{frac:P0} of the current heap"));
            }
        configs.Add(new("Your current settings (again)", current, "Repeat of the first run, to show how much results vary between identical runs"));

        // ---- sandbox + load area
        await using var sb = await Sandbox.CreateAsync(run, new Sandbox.Spec
        {
            EnsureCarpet = true, EnsureChunky = true, DisableModIds = CommonOptions.Disabled(run), ExtraDiskGb = 6,
        });
        sb.JvmArgs = current;
        sb.SetProperties(new() { ["view-distance"] = rd.ToString() });
        run.Phase("Starting the test server");
        await sb.StartAsync(nice: run.Nice);
        var homes = StandardLoad.Homes(sb, players, rd);
        await StandardLoad.PregenAsync(run, sb, homes, rd, 0, 0.08);
        await sb.StopAsync();

        // ---- run each configuration
        var outcomes = new List<Outcome>();
        for (var i = 0; i < configs.Count; i++)
        {
            var cfg = configs[i];
            var o = new Outcome { Cfg = cfg, Minutes = measure.TotalMinutes };
            outcomes.Add(o);
            try
            {
                run.Phase($"{cfg.Name}: starting ({i + 1}/{configs.Count})");
                sb.JvmArgs = cfg.Args;
                o.BootS = await sb.StartAsync(nice: run.Nice);
                await using var fleet = await StandardLoad.StartAsync(run, sb, homes);
                run.Phase($"{cfg.Name}: warming up with {players} players");
                await run.Delay(warm);
                var jfr = Path.Combine(sb.Root, $"gc-{i}.jfr");
                await Jfr.StartAsync(sb.Pid!.Value, "mcmgc", "default", run.Ct);
                run.Phase($"{cfg.Name}: measuring for {measure.TotalMinutes:0.#} min");
                o.R = await Sampler.MeasureAsync(run, sb, fleet, measure);
                if (sb.Running)
                {
                    await Jfr.StopAsync(sb.Pid!.Value, "mcmgc", jfr, run.Ct);
                    var after = new List<double>();
                    await Jfr.ReadAsync(jfr, "jdk.GarbageCollection,jdk.GCHeapSummary", 0, e =>
                    {
                        if (e.Type == "jdk.GarbageCollection")
                        {
                            o.Gcs++;
                            o.PauseTotalMs += Jfr.Ms(e.Fields.GetValueOrDefault("sumOfPauses")) ?? 0;
                            o.LongestPauseMs = Math.Max(o.LongestPauseMs, Jfr.Ms(e.Fields.GetValueOrDefault("longestPause")) ?? 0);
                        }
                        else if (e.Type == "jdk.GCHeapSummary" && Jfr.Unquote(e.Fields.GetValueOrDefault("when") ?? "") == "After GC" &&
                                 Jfr.Mb(e.Fields.GetValueOrDefault("heapUsed")) is double mb)
                            after.Add(mb);
                    }, run.Ct);
                    o.LiveAfterGcMb = after.Count > 0 ? after.Average() : 0;
                    File.Delete(jfr);
                }
                run.Log($"{cfg.Name}: {o.R.AvgMspt:0.0} ms avg, worst P99 {o.R.P99Max:0.0} ms, {o.Gcs} GCs, longest pause {o.LongestPauseMs:0.0} ms");
                await fleet.KillAllAsync();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                o.Error = ex.Message.Split('\n')[0];
                run.Log($"{cfg.Name} failed: {o.Error}");
            }
            await sb.StopAsync();
            run.Progress(0.08 + 0.92 * (i + 1) / configs.Count);
        }

        Report(run, outcomes, players, rd, heap, LabRun.ParseHeapMb(liveArgs, "-Xmx") ?? 0, LabRun.ParseHeapMb(liveArgs, "-Xms") ?? 1024);
    }

    private static void Report(LabRun run, List<Outcome> outs, int players, int rd, double heap, double liveMaxMb, double liveMinMb)
    {
        var rep = run.Report;
        var table = new LabTable
        {
            Title = $"{players} simulated players at render distance {rd}",
            Columns = new() { "Settings", "Avg ms/tick", "P95", "Worst P99", "GC pauses /min", "Longest pause", "Time paused", "Heap after GC", "Memory (RSS)" },
            Note = "Lower is better everywhere. 'Worst P99' and 'Longest pause' are what players feel as stutters.",
        };
        var valid = outs.Where(o => o.R is { Crashed: false }).ToList();
        var best = valid.OrderBy(o => o.Score).FirstOrDefault();
        foreach (var o in outs)
        {
            if (o.R == null || o.R.Crashed)
            {
                table.Rows.Add(new() { C(o.Cfg.Name, "bad", o.Cfg.Note), C(o.Error ?? o.R?.Problem ?? "failed", "bad"), C(""), C(""), C(""), C(""), C(""), C(""), C("") });
                continue;
            }
            var r = o.R;
            var sev = o == best ? "good" : null;
            table.Rows.Add(new()
            {
                C(o.Cfg.Name, sev, o.Cfg.Note + "\n\n" + string.Join(' ', o.Cfg.Args)),
                C($"{r.AvgMspt:0.0}", sev), C($"{r.P95:0.0}"), C($"{r.P99Max:0.0}", r.P99Max > 50 ? "warn" : null),
                C($"{o.Gcs / Math.Max(0.1, o.Minutes):0.#}"), C($"{o.LongestPauseMs:0.0} ms", o.LongestPauseMs > 50 ? "warn" : null),
                C($"{o.PauseTotalMs / (o.Minutes * 600):0.0#}%"), C(Mb(o.LiveAfterGcMb)), C(Mb(r.RssMb)),
            });
        }
        rep.Tables.Add(table);

        var cur = valid.Where(o => o.Cfg.Name.StartsWith("Your current")).ToList();
        if (best == null || cur.Count == 0)
        {
            rep.Headline = "Couldn't compare: the runs with your current settings failed.";
            rep.Outcome = "failed";
            return;
        }
        var curScore = cur.Average(o => o.Score);
        var noise = cur.Count == 2 ? Math.Abs(cur[0].Score - cur[1].Score) : curScore * 0.05;
        rep.Metrics["noise"] = noise;
        if (cur.Count == 2)
            run.Finding("info", $"Two identical runs of your current settings differed by {noise:0.0} points, so smaller differences than that are just noise.");

        var bestIsCurrent = best.Cfg.Name.StartsWith("Your current");
        var gain = curScore - best.Score;
        if (bestIsCurrent || gain <= Math.Max(noise * 1.5, curScore * 0.07))
        {
            rep.Headline = "Your current Java settings are already about as good as the alternatives.";
            rep.Outcome = "good";
            run.Finding("good", rep.Headline, $"The best alternative ({best.Cfg.Name}) was within the measurement noise.");
        }
        else
        {
            // Same-heap configs were possibly tested with a capped heap; recommend them with the live heap size.
            var args = best.Cfg.Args.ToList();
            if (!best.Cfg.Name.Contains("GB heap") && liveMaxMb > 0)
            {
                var keepMin = args.Any(a => a.StartsWith("-Xms") && LabRun.ParseHeapMb(new[] { a }, "-Xms") == LabRun.ParseHeapMb(args, "-Xmx"));
                args = args.Where(a => !a.StartsWith("-Xms") && !a.StartsWith("-Xmx")).ToList();
                args.Insert(0, $"-Xmx{(int)liveMaxMb}M");
                args.Insert(0, keepMin ? $"-Xms{(int)liveMaxMb}M" : $"-Xms{(int)Math.Min(liveMinMb, liveMaxMb)}M");
            }
            var line = $"/usr/bin/java {string.Join(' ', args)} -jar fabric-server-launch.jar nogui";
            var b = best.R!;
            var c0 = cur[0].R!;
            rep.Headline = $"{best.Cfg.Name} ran smoother: {b.AvgMspt:0.0} vs {c0.AvgMspt:0.0} ms per tick, worst spikes {b.P99Max:0} vs {c0.P99Max:0} ms.";
            rep.Outcome = "warn";
            var curRss = cur.Average(o => o.R!.RssMb);
            var tradeOff = b.RssMb > curRss * 1.3
                ? $" Trade-off: it held {Mb(b.RssMb)} of memory against {Mb(curRss)} with your settings - fine on this machine only if it has that much to spare."
                : "";
            run.Finding("warn", $"Switching to {best.Cfg.Name} should make the server smoother." + tradeOff,
                "To use it, edit the service with:  sudo systemctl edit minecraft.service  and add:\n[Service]\nExecStart=\nExecStart=" + line +
                "\nthen restart the server. (The manager can't change the service itself - it doesn't have permission to, on purpose.)");
            rep.Actions.Add(new LabAction { Label = "Copy the Java command", Kind = "copy", Args = new() { ["text"] = line } });
            rep.Actions.Add(new LabAction { Label = "Copy the systemd override", Kind = "copy", Args = new() { ["text"] = "[Service]\nExecStart=\nExecStart=" + line + "\n" } });
        }

        // Does it need all that memory?
        var smaller = valid.Where(o => o.Cfg.Name.Contains("GB heap")).OrderBy(o => LabRun.ParseHeapMb(o.Cfg.Args, "-Xmx")).ToList();
        var fullG1 = valid.FirstOrDefault(o => o.Cfg.Name == "G1 tuned (Aikar's flags)");
        var ok = smaller.FirstOrDefault(o => fullG1 != null && o.Score <= fullG1.Score + Math.Max(noise, fullG1.Score * 0.05));
        if (ok != null)
        {
            var mb = LabRun.ParseHeapMb(ok.Cfg.Args, "-Xmx") ?? 0;
            run.Finding("info", $"The server ran just as well with a {mb / 1024:0.#} GB heap as with {heap / 1024:0.#} GB.",
                "You could give it less memory and leave more for the rest of the machine (and page cache). Leave headroom if you plan more players or mods.");
        }
        var maxLive = valid.Max(o => o.LiveAfterGcMb);
        if (maxLive > 0)
            run.Finding("info", $"Actual live data was about {Mb(maxLive)} after garbage collection with {players} players.",
                $"That's the memory the world really needs right now; the rest of the {heap / 1024:0.#} GB heap is room for garbage between collections.");
    }
}
