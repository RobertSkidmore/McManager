using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #5 Mod cost report. Under a normal simulated load, Java Flight Recorder samples what every
/// thread is doing; each sample is attributed to the mod whose code is running (by class package,
/// or by the mod id Fabric puts in Mixin handler names). Optionally boots the copy once without
/// each mod to measure startup time and memory per mod.
/// </summary>
public class ModCostTest(LabServices s) : ILabTest
{
    private static readonly Dictionary<string, string> KnownOptimizers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["lithium"] = "", ["c2me"] = "", ["ferritecore"] = "", ["krypton"] = "", ["scalablelux"] = "", ["servercore"] = "",
        ["alternate_current"] = "", ["alternate-current"] = "", ["moonrise"] = "", ["clumps"] = "", ["starlight"] = "", ["vmp"] = "",
    };

    public LabTestInfo Info => new()
    {
        Id = "mod-cost", Name = "Mod cost report", Group = "Performance tuning", Icon = "PuzzlePiece24",
        UsesSandbox = true, Heavy = true, Duration = "10 min + about 1 min per mod",
        Description = "Which mod is slowing the server down? Profiles a copy of your server under a normal simulated load and shows how much tick time " +
                      "each mod's code uses, then (optionally) starts it once without each mod to measure startup time and memory per mod.",
        Options = new()
        {
            new() { Key = "players", Label = "Simulated players", Kind = "int", Default = "0", Min = 0, Max = 32, Help = "0 = your busiest recent player count (at least 4)." },
            new() { Key = "rd", Label = "Render distance (0 = yours)", Kind = "int", Default = "0", Min = 0, Max = 64 },
            new() { Key = "precision", Label = "Profiling time", Kind = "choice", Default = "normal",
                Choices = new() { "quick", "normal", "thorough" }, ChoiceLabels = new() { "Quick (1 min)", "Normal (2 min)", "Thorough (4 min)" } },
            new() { Key = "perMod", Label = "Also measure startup time and memory per mod", Kind = "bool", Default = "true",
                Help = "Starts the copy once without each mod (libraries other mods need are skipped). About a minute per mod." },
            CommonOptions.PauseBackgroundGen,
            CommonOptions.StopLive,
        },
    };

    public async Task RunAsync(LabRun run)
    {
        var live = s.LiveProps;
        var liveRd = int.TryParse(live.Get("view-distance"), out var lv) ? lv : 10;
        var rd = run.OptInt("rd", 0, 0, 64) is var r0 && r0 > 0 ? r0 : liveRd;
        var players = run.OptInt("players", 0, 0, 32) is var p0 && p0 > 0 ? p0 : StandardLoad.DefaultPlayers(run);
        var profile = TimeSpan.FromSeconds(run.Opt("precision") switch { "quick" => 60, "thorough" => 240, _ => 120 });
        var perMod = run.OptBool("perMod");

        await using var sb = await Sandbox.CreateAsync(run, new Sandbox.Spec
        {
            EnsureCarpet = true, EnsureChunky = true, DisableModIds = CommonOptions.Disabled(run), ExtraDiskGb = 6,
        });
        var (jvm, _, memNote) = run.SandboxJvm(run.LiveJvmArgs());
        if (memNote != null) run.Finding("info", memNote);
        jvm.Add("-XX:FlightRecorderOptions:stackdepth=256");
        sb.JvmArgs = jvm;
        sb.SetProperties(new() { ["view-distance"] = rd.ToString() });
        var index = ModIndex.Build(Path.Combine(sb.ServerDir, "mods"));
        var added = sb.Changes.Where(c => c.Contains("added to the test copy")).Select(c => c.Split(' ')[0].ToLowerInvariant()).ToHashSet();

        run.Phase("Starting the test server");
        await sb.StartAsync(nice: run.Nice);
        var homes = StandardLoad.Homes(sb, players, rd);
        await StandardLoad.PregenAsync(run, sb, homes, rd, 0, 0.05);

        // ---- 1. profile under load
        await using (var fleet = await StandardLoad.StartAsync(run, sb, homes))
        {
            run.Phase($"Warming up with {players} simulated players");
            await run.Delay(TimeSpan.FromSeconds(60));
            var jfr = Path.Combine(sb.Root, "profile.jfr");
            await Jfr.StartAsync(sb.Pid!.Value, "mcmprof", "profile", run.Ct);
            run.Phase($"Profiling for {profile.TotalMinutes:0.#} min");
            var load = await Sampler.MeasureAsync(run, sb, fleet, profile);
            await Jfr.StopAsync(sb.Pid!.Value, "mcmprof", jfr, run.Ct);
            await fleet.KillAllAsync();
            run.Progress(perMod ? 0.25 : 0.8);
            run.Phase("Analysing the profile");
            await AnalyseAsync(run, jfr, index, load, players, rd);
            File.Delete(jfr);
        }
        await sb.StopAsync();

        // ---- 2. startup + memory per mod
        if (perMod) await PerModAsync(run, sb, index, added);
        else run.Progress(1);
    }

    private sealed class Tally
    {
        public long Self, Involved;
    }

    private async Task AnalyseAsync(LabRun run, string jfr, ModIndex index, CellResult load, int players, int rd)
    {
        var main = new Dictionary<string, Tally>();
        var all = new Dictionary<string, long>();
        var hot = new Dictionary<string, (string Owner, long N)>();
        var threads = new Dictionary<string, long>();
        long mainTotal = 0, allTotal = 0;

        await Jfr.ReadAsync(jfr, "jdk.ExecutionSample", 256, e =>
        {
            if (e.Stack.Count == 0) return;
            var thread = e.Thread ?? "?";
            var isMain = thread == "Server thread";
            // Self owner: walk from the innermost frame until a frame that belongs to Minecraft or a mod.
            string? self = null;
            string? leaf = null;
            foreach (var f in e.Stack)
            {
                var o = index.Owner(f);
                if (o == null) continue;
                self = o;
                leaf = f;
                break;
            }
            self ??= "other";
            allTotal++;
            all[self] = all.GetValueOrDefault(self) + 1;
            var group = System.Text.RegularExpressions.Regex.Replace(thread, @"[\s#\-_]*\d+$", "").Trim();
            threads[group] = threads.GetValueOrDefault(group) + 1;
            if (!isMain) return;
            mainTotal++;
            if (!main.TryGetValue(self, out var t)) main[self] = t = new Tally();
            t.Self++;
            foreach (var mod in e.Stack.Select(index.Owner).Where(o => o != null && o != "minecraft").Distinct())
            {
                if (!main.TryGetValue(mod!, out var ti)) main[mod!] = ti = new Tally();
                ti.Involved++;
            }
            if (leaf != null) hot[leaf] = (self, hot.GetValueOrDefault(leaf).N + 1);
        }, run.Ct);

        var rep = run.Report;
        if (mainTotal == 0)
        {
            run.Finding("warn", "The profiler didn't catch the main server thread - no per-mod breakdown this time.");
            return;
        }

        var tick = load.AvgMspt;
        var table = new LabTable
        {
            Title = $"Main server thread (tick time) by mod - {players} players, render distance {rd}",
            Columns = new() { "Code", "Share of tick time", "≈ ms per tick", "Involved in", "Notes" },
            Note = $"From {mainTotal:N0} samples of the main thread; average tick {tick:0.0} ms. 'Share' counts samples where that mod's own code was running; " +
                   "'Involved in' counts samples where it was anywhere in the call stack. Optimization mods show up because their code replaces (usually slower) vanilla code.",
        };
        foreach (var (id, t) in main.OrderByDescending(kv => kv.Value.Self).Where(kv => kv.Value.Self > 0 || kv.Value.Involved * 100 / mainTotal >= 1).Take(20))
        {
            var share = 100.0 * t.Self / mainTotal;
            var note = id == "minecraft" ? "the game itself" : id == "other" ? "Java / libraries" : KnownOptimizers.ContainsKey(id) ? "optimization mod"
                : id == "carpet" ? "includes running the simulated players" : "";
            var sev = id is "minecraft" or "other" || KnownOptimizers.ContainsKey(id) ? null : share >= 15 ? "bad" : share >= 5 ? "warn" : null;
            table.Rows.Add(new()
            {
                C(index.NameOf(id), sev), C($"{share:0.0}%", sev), C($"{share / 100 * tick:0.00}"),
                C(id is "minecraft" or "other" ? "" : $"{100.0 * t.Involved / mainTotal:0.0}%"), C(note),
            });
        }
        rep.Tables.Add(table);

        var hotTable = new LabTable { Title = "Hottest code on the main thread", Columns = new() { "Method", "Owner", "Share" } };
        foreach (var (m, (owner, n)) in hot.OrderByDescending(kv => kv.Value.N).Take(15))
            hotTable.Rows.Add(new() { C(m.Length > 90 ? "…" + m[^89..] : m, null, m), C(index.NameOf(owner)), C($"{100.0 * n / mainTotal:0.0}%") });
        rep.Tables.Add(hotTable);

        var thr = new LabTable
        {
            Title = "Where the CPU goes (all threads)", Columns = new() { "Thread group", "Share of samples" },
            Note = "Chunk generation, lighting and storage run on background threads (C2ME etc.); only the main thread affects ms per tick directly.",
        };
        foreach (var (g, n) in threads.OrderByDescending(kv => kv.Value).Take(12))
            thr.Rows.Add(new() { C(g), C($"{100.0 * n / allTotal:0.0}%") });
        rep.Tables.Add(thr);

        // Carpet is left out: in this test it also runs the simulated players, so its share is inflated.
        var worst = main.Where(kv => kv.Key is not ("minecraft" or "other" or "carpet") && !KnownOptimizers.ContainsKey(kv.Key))
            .OrderByDescending(kv => kv.Value.Self).FirstOrDefault();
        if (worst.Key != null)
        {
            var share = 100.0 * worst.Value.Self / mainTotal;
            rep.Headline = $"{index.NameOf(worst.Key)} uses the most tick time of your add-on mods: {share:0.0}% (≈ {share / 100 * tick:0.0} ms per tick).";
            rep.Outcome = share >= 15 ? "warn" : "good";
            run.Finding(share >= 15 ? "warn" : "good", share >= 15
                ? $"{index.NameOf(worst.Key)} takes a big slice of each tick ({share:0}%). Check its config, or whether you still need it."
                : "No single add-on mod takes a big share of the tick - the time is mostly vanilla game work.");
        }
        var mc = main.GetValueOrDefault("minecraft");
        if (worst.Key == null)
        {
            rep.Headline = $"No add-on mod takes a noticeable share of the tick - {(mc != null ? 100.0 * mc.Self / mainTotal : 0):0}% is vanilla game work.";
            rep.Outcome = "good";
        }
        if (mc != null) rep.Metrics["vanillaShare"] = 100.0 * mc.Self / mainTotal;
        rep.Metrics["avgMspt"] = tick;
    }

    private async Task PerModAsync(LabRun run, Sandbox sb, ModIndex index, HashSet<string> added)
    {
        var libs = index.Libraries();
        var modsDir = Path.Combine(sb.ServerDir, "mods");
        var candidates = index.Files.Keys.Where(id => !libs.ContainsKey(id) && !added.Contains(id) && id is not ("carpet" or "chunky")).OrderBy(index.NameOf).ToList();
        // carpet/chunky may be the user's own mods too: include them only if they weren't added by the test.
        foreach (var id in new[] { "carpet", "chunky" })
            if (index.Files.ContainsKey(id) && !added.Contains(id) && !libs.ContainsKey(id)) candidates.Add(id);

        async Task<(double Boot, double? Heap, double? Idle)?> MeasureBoot()
        {
            try
            {
                var boot = await sb.StartAsync(nice: run.Nice);
                await run.Delay(TimeSpan.FromSeconds(20));
                double? heap = null;
                if (sb.Pid is int pid)
                {
                    await Shell.RunAsync("jcmd", new[] { pid.ToString(), "GC.run" }, timeout: TimeSpan.FromSeconds(60), ct: run.Ct);
                    await run.Delay(TimeSpan.FromSeconds(3));
                    heap = await Sampler.HeapUsedMbAsync(pid, run.Ct);
                }
                var idle = Sampler.ParseTickQuery(await sb.TryCmdAsync("tick query")).Avg;
                await sb.StopAsync();
                return (boot, heap, idle);
            }
            catch (IOException)
            {
                await sb.KillAsync();
                return null;
            }
        }

        run.Phase("Measuring startup with all mods (baseline)");
        var b1 = await MeasureBoot();
        if (b1 == null) { run.Finding("warn", "The copy didn't start cleanly for the per-mod measurements."); return; }
        var rows = new List<(string Id, (double Boot, double? Heap, double? Idle)? M)>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var id = candidates[i];
            var file = Path.Combine(modsDir, index.Files[id]);
            run.Phase($"Starting without {index.NameOf(id)} ({i + 1}/{candidates.Count})");
            File.Move(file, file + ".disabled");
            try { rows.Add((id, await MeasureBoot())); }
            finally { File.Move(file + ".disabled", file); }
            run.Progress(0.25 + 0.7 * (i + 1) / candidates.Count);
        }
        run.Phase("Measuring startup with all mods again");
        var b2 = await MeasureBoot() ?? b1;
        var baseBoot = (b1.Value.Boot + b2.Value.Boot) / 2;
        var baseHeap = b1.Value.Heap is double h1 && b2.Value.Heap is double h2 ? (h1 + h2) / 2 : b1.Value.Heap ?? 0;
        var bootNoise = Math.Max(1.0, Math.Abs(b1.Value.Boot - b2.Value.Boot));
        var heapNoise = Math.Max(40, b1.Value.Heap is double a && b2.Value.Heap is double b ? Math.Abs(a - b) : 40);

        var table = new LabTable
        {
            Title = "What each mod costs at startup and idle",
            Columns = new() { "Mod", "Startup time", "Memory", "Idle ms/tick" },
            Note = $"Measured by starting the copy without that mod. Baseline: {baseBoot:0.0} s to start, {Mb(baseHeap)} in use when idle. " +
                   $"Differences smaller than about {bootNoise:0.#} s / {heapNoise:0} MB are measurement noise.",
        };
        foreach (var (id, m) in rows.OrderByDescending(r => r.M == null ? double.MaxValue : baseBoot - r.M.Value.Boot))
        {
            if (m == null) { table.Rows.Add(new() { C(index.NameOf(id)), C("won't start without it", "warn"), C(""), C("") }); continue; }
            var dBoot = baseBoot - m.Value.Boot;
            var dHeap = m.Value.Heap is double hh ? baseHeap - hh : (double?)null;
            var bootSev = dBoot > Math.Max(3, bootNoise * 2) ? "warn" : null;
            var heapSev = dHeap > Math.Max(300, heapNoise * 2) ? "warn" : null;
            table.Rows.Add(new()
            {
                C(index.NameOf(id)),
                C(Math.Abs(dBoot) < bootNoise ? "≈ 0 s" : $"{dBoot:+0.0;-0.0} s", bootSev),
                C(dHeap is double d ? Math.Abs(d) < heapNoise ? "≈ 0" : $"{(d >= 0 ? "+" : "-")}{Mb(Math.Abs(d))}" : "-", heapSev),
                C(m.Value.Idle is double idle && b1.Value.Idle is double bi ? Math.Abs(bi - idle) < 0.5 ? "≈ 0" : $"{bi - idle:+0.0;-0.0} ms" : "-"),
            });
        }
        if (libs.Count > 0)
            table.Note += " Not tested (other mods need them): " + string.Join(", ", libs.Keys.Select(index.NameOf).OrderBy(x => x)) + ".";
        run.Report.Tables.Add(table);
        var slowest = rows.Where(r => r.M != null).OrderByDescending(r => baseBoot - r.M!.Value.Boot).FirstOrDefault();
        if (slowest.Id != null && baseBoot - slowest.M!.Value.Boot > Math.Max(3, bootNoise * 2))
            run.Finding("info", $"{index.NameOf(slowest.Id)} adds the most startup time (about {baseBoot - slowest.M.Value.Boot:0} s).");
    }
}
