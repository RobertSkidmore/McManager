using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #3 Exploration stress: how fast can players travel into brand-new terrain before chunk
/// generation falls behind? Measures raw generation speed, then sends simulated players out at
/// walking / riding / elytra speed, and turns the result into a pre-generation recommendation
/// based on where your players actually are.
/// </summary>
public partial class ExplorationTest(LabServices s) : ILabTest
{
    public LabTestInfo Info => new()
    {
        Id = "exploration", Name = "Exploration stress", Group = "Performance tuning", Icon = "Earth24",
        UsesSandbox = true, Heavy = true, Duration = "20-45 min",
        Description = "How fast can players explore new terrain before chunks stop keeping up? Measures how quickly this machine generates chunks, " +
                      "sends simulated players out at walking, riding and elytra speed, and recommends how far to pre-generate with Chunky.",
        Options = new()
        {
            new() { Key = "players", Label = "Explorers at the same time", Kind = "text", Default = "1, 2, 4", Help = "Comma separated." },
            new() { Key = "speeds", Label = "Speeds (blocks per second)", Kind = "text", Default = "5.6, 10, 30",
                Help = "Walking 4.3, sprinting 5.6, horse 10-14, elytra about 30 (rockets can reach 35+)." },
            new() { Key = "rd", Label = "Render distance (0 = yours)", Kind = "int", Default = "0", Min = 0, Max = 64 },
            CommonOptions.Precision,
            CommonOptions.PauseBackgroundGen,
            CommonOptions.StopLive,
        },
    };

    public async Task RunAsync(LabRun run)
    {
        var counts = run.OptInts("players", 1, 64);
        if (counts.Count == 0) counts = new() { 1, 2, 4 };
        var speeds = run.Opt("speeds").Split(',', ';', ' ')
            .Select(x => double.TryParse(x.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0)
            .Where(v => v is > 0 and <= 100).Distinct().OrderBy(v => v).ToList();
        if (speeds.Count == 0) speeds = new() { 5.6, 10, 30 };
        var live = s.LiveProps;
        var liveRd = int.TryParse(live.Get("view-distance"), out var lv) ? lv : 10;
        var liveSd = int.TryParse(live.Get("simulation-distance"), out var ls) ? ls : 10;
        var rd = run.OptInt("rd", 0, 0, 64) is var r0 && r0 > 0 ? r0 : liveRd;
        var (warm, measure) = CommonOptions.Timing(run.Opt("precision"));

        await using var sb = await Sandbox.CreateAsync(run, new Sandbox.Spec
        {
            EnsureCarpet = true, EnsureChunky = true, DisableModIds = CommonOptions.Disabled(run), ExtraDiskGb = 20,
        });
        var (jvm, _, memNote) = run.SandboxJvm(run.LiveJvmArgs());
        sb.JvmArgs = jvm;
        if (memNote != null) run.Finding("info", memNote);
        sb.SetProperties(new() { ["view-distance"] = rd.ToString(), ["simulation-distance"] = Math.Min(liveSd, rd).ToString() });
        run.Phase($"Starting the test server (render distance {rd})");
        await sb.StartAsync(nice: run.Nice);
        await sb.TryCmdAsync("worldborder set 59999968");

        // ---- A. raw generation speed
        var fresh = WorldProbe.FreshCenter(sb.WorldDir);
        run.Phase("Measuring raw chunk generation speed with Chunky (75 s)");
        var genRate = await SandboxChunky.MeasureRateAsync(run, sb, fresh.X, fresh.Z, TimeSpan.FromSeconds(75));
        run.Progress(0.1);
        if (genRate != null) run.Log($"Generation speed: {genRate:0} chunks/s");
        run.Report.Metrics["genRate"] = genRate ?? 0;

        // ---- B. explorers
        var maxN = counts.Max();
        var rays = Layout.Ring(fresh.X, fresh.Z, maxN, 2 * rd * 16 + 256, minRadius: 6000);
        var frontier = rays.Select(r => (r.X, r.Z)).ToList();
        var results = new Dictionary<(int N, double V), (CellResult? R, string Sev)>();
        var failed = new List<(int N, double V)>();
        var total = counts.Count * speeds.Count;
        var done = 0;
        foreach (var n in counts)
        {
            foreach (var v in speeds)
            {
                done++;
                if (failed.Any(f => f.N <= n && f.V <= v)) { results[(n, v)] = (null, "skip"); run.Progress(0.1 + 0.85 * done / total); continue; }
                await using var fleet = new BotFleet(run, sb) { Speed = v };
                for (var i = 0; i < n; i++) await fleet.SpawnAsync("ray", frontier[i].X, frontier[i].Z, rays[i].Yaw);
                fleet.StartMoving();
                var label = $"{n} explorer{(n == 1 ? "" : "s")} at {v:0.#} blocks/s";
                run.Phase(label + ": warming up");
                await run.Delay(warm + TimeSpan.FromSeconds(Math.Min(45, n * Math.Pow(2 * rd + 1, 2) / 400)));
                run.Phase(label + ": measuring");
                var res = await Sampler.MeasureAsync(run, sb, fleet, measure);
                var sev = Sampler.Verdict(res, 30);
                results[(n, v)] = (res, sev);
                run.Log($"{label}: {res.AvgMspt:0.0} ms, terrain {res.ReadyPct:0}% ready -> {sev}");
                if (sev == "bad") failed.Add((n, v));
                if (sb.Running)
                    for (var i = 0; i < fleet.Bots.Count; i++)
                    {
                        var pos = await fleet.PositionAsync(fleet.Bots[i]);
                        var dx = -Math.Sin(rays[i].Yaw * Math.PI / 180);
                        var dz = Math.Cos(rays[i].Yaw * Math.PI / 180);
                        var b = pos ?? (frontier[i].X + dx * v * 200, frontier[i].Z + dz * v * 200);
                        frontier[i] = (b.X + dx * (2 * rd * 16 + 160), b.Z + dz * (2 * rd * 16 + 160));
                    }
                await fleet.KillAllAsync();
                if (!sb.Running)
                {
                    run.Log("The test server stopped; restarting it");
                    await sb.StartAsync(nice: run.Nice);
                }
                run.Progress(0.1 + 0.85 * done / total);
            }
        }
        await sb.StopAsync();

        // ---- report
        var rep = run.Report;
        var table = new LabTable
        {
            Title = $"Exploring new terrain at render distance {rd}", Heatmap = true, Columns = new() { "Explorers" },
            Note = "Each cell: how much of the terrain just ahead of the players was ready, and the average ms per tick. Green = keeps up comfortably, amber = keeps up barely, red = falls behind or lags.",
        };
        table.Columns.AddRange(speeds.Select(v => $"{v:0.#} b/s"));
        foreach (var n in counts)
        {
            var row = new List<LabCell> { C(n.ToString()) };
            foreach (var v in speeds)
            {
                var (res, sev) = results.TryGetValue((n, v), out var x) ? x : (null, "skip");
                row.Add(res == null ? C("✕", "skip", "Not tested: fewer explorers or a lower speed already fell behind.")
                    : C($"{res.ReadyPct:0}% · {res.AvgMspt:0} ms", sev, res.Tooltip()));
            }
            table.Rows.Add(row);
        }
        rep.Tables.Add(table);

        // Capacity per speed
        var keepUp = new List<string>();
        foreach (var v in speeds)
        {
            var maxOk = counts.Where(n => results.TryGetValue((n, v), out var x) && x.Sev is "good" or "warn").DefaultIfEmpty(0).Max();
            var demand = (2 * rd + 1) * v / 16.0;
            var predicted = genRate is double g ? g / demand : (double?)null;
            keepUp.Add(maxOk > 0 ? $"{maxOk}{(maxOk == counts.Max() ? "+" : "")} at {v:0.#} b/s" : $"none at {v:0.#} b/s");
            rep.Metrics[$"maxExplorers_{v:0.#}"] = maxOk;
            if (predicted != null) rep.Metrics[$"predictedExplorers_{v:0.#}"] = predicted.Value;
        }
        var fastest = speeds.LastOrDefault(v => results.TryGetValue((1, v), out var x) && x.Sev is "good" or "warn");
        rep.Headline = fastest > 0
            ? $"New terrain keeps up with {string.Join(", ", keepUp)} (render distance {rd})."
            : $"Even one player walking into new terrain outpaces chunk generation at render distance {rd}.";
        rep.Outcome = fastest >= speeds.Max() ? "good" : fastest > 0 ? "warn" : "bad";
        if (genRate is double gr)
        {
            var demand30 = (2 * rd + 1) * 30 / 16.0;
            run.Finding("info", $"This machine generates about {gr:0} chunks per second.",
                $"A player moving straight at speed v with render distance {rd} needs about (2×{rd}+1)×v/16 new chunks per second: " +
                $"{(2 * rd + 1) * 5.6 / 16:0} chunks/s sprinting, {demand30:0} chunks/s on an elytra. So roughly {gr / demand30:0.#} elytra flyer(s) can be served at once.");
        }

        var bpc = WorldProbe.BytesPerChunk(s);
        run.Finding("info", "Upload each explorer needs (estimated): " + string.Join(", ", speeds.Select(v => $"{WorldProbe.MovingMbps(rd, v, bpc):0.#} Mbit/s at {v:0.#} b/s")) + ".",
            $"Simulated players don't use the network, so this is estimated from your world's average chunk size ({bpc / 1024:0.0} KB). On a home connection, upload speed often limits fast exploration before the server does.");

        RecommendPregen(run, rd, genRate);
    }

    [GeneratedRegex(@"completed world=(\S+) center-x=(-?[\d.]+) center-z=(-?[\d.]+) radius=([\d.]+) shape=(\w+)")]
    private static partial Regex ChunkyDoneRx();

    /// <summary>Compares where players have been with what's already generated and suggests a Chunky radius.</summary>
    private void RecommendPregen(LabRun run, int rd, double? genRate)
    {
        var rep = run.Report;
        var world = Path.Combine(s.ServerDir, s.LevelName);
        var spawn = Sandbox.WorldSpawn(world);

        // Already pre-generated (from Chunky's own task log).
        double pregenRadius = 0;
        var log = Path.Combine(s.ServerDir, "config", "chunky", "tasks.log");
        if (File.Exists(log))
            foreach (Match m in ChunkyDoneRx().Matches(File.ReadAllText(log)))
                if (m.Groups[1].Value == "minecraft:overworld")
                {
                    var cx = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    var cz = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                    var r = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                    // Count it as covering spawn only as far as it reaches around spawn.
                    pregenRadius = Math.Max(pregenRadius, r - Math.Max(Math.Abs(cx - spawn.X), Math.Abs(cz - spawn.Z)));
                }

        // Where real players last were (their saved data), overworld only. Accounts with under 30
        // minutes of play (test bots, one-off visitors) are left out.
        var real = s.Players.Get().Players.Where(p => p.PlaytimeHours >= 0.5 && p.Uuid != null)
            .Select(p => p.Uuid!.ToLowerInvariant()).ToHashSet();
        var dists = new List<double>();
        foreach (var dir in new[] { Path.Combine(world, "players", "data"), Path.Combine(world, "playerdata") })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.dat"))
            {
                if (real.Count > 0 && !real.Contains(Path.GetFileNameWithoutExtension(f).ToLowerInvariant())) continue;
                try
                {
                    var nbt = Nbt.ReadFile(f);
                    var dim = nbt.GetValueOrDefault("Dimension") as string ?? "minecraft:overworld";
                    if (dim != "minecraft:overworld") continue;
                    if (nbt.GetValueOrDefault("Pos") is List<object?> { Count: 3 } pos && Nbt.AsDouble(pos[0]) is double x && Nbt.AsDouble(pos[2]) is double z)
                        dists.Add(Math.Max(Math.Abs(x - spawn.X), Math.Abs(z - spawn.Z)));
                }
                catch { }
            }
        }
        var (chunks, bytes) = WorldProbe.CountChunks(Sandbox.DimFolder(world, "minecraft:overworld"));
        var perChunk = chunks > 0 ? (double)bytes / chunks : 6 * 1024;

        if (dists.Count == 0)
        {
            run.Finding("info", "No saved player positions to base a pre-generation radius on yet.");
            return;
        }
        dists.Sort();
        // Ignore far-off outliers (someone who flew 100k blocks out shouldn't set the radius).
        var median = dists[dists.Count / 2];
        var kept = dists.Where(d => d <= Math.Max(3 * median, median + 3000)).ToList();
        var far = dists.Count - kept.Count;
        var p80 = kept[(int)Math.Min(kept.Count - 1, Math.Floor(kept.Count * 0.8))];
        var raw = Math.Ceiling((p80 + rd * 16 + 256) / 500) * 500;
        var want = Math.Clamp(raw, 1000, 10000);
        var detail = $"Based on the last saved position of {dists.Count} real player(s) in the overworld (accounts with 30+ minutes of play): 80% were within {p80:N0} blocks of spawn" +
                     (far > 0 ? $" ({far} far-off explorer{(far == 1 ? "" : "s")} ignored)" : "") +
                     $", plus your render distance ({rd} chunks = {rd * 16} blocks) and a margin." +
                     (raw > want ? " Capped at 10,000 blocks - beyond that pre-generation takes many hours and lots of disk; a world border is the better tool." : "");
        if (pregenRadius >= want)
        {
            run.Finding("good", $"Your pre-generated area (about {pregenRadius:N0} blocks around spawn) already covers where your players spend their time.", detail);
            return;
        }
        var newChunks = Math.Pow(2 * want / 16, 2) - Math.Pow(2 * Math.Max(0, pregenRadius) / 16, 2);
        var time = genRate is double g && g > 0 ? TimeSpan.FromSeconds(newChunks / g) : (TimeSpan?)null;
        run.Finding("warn", $"Pre-generate out to {want:N0} blocks around spawn" + (pregenRadius > 0 ? $" (currently {pregenRadius:N0})." : "."),
            detail + $" That's about {newChunks:N0} new chunks, roughly {Mb(newChunks * perChunk / 1048576)} of disk" +
            (time != null ? $" and {Dur(time.Value)} of generating on this machine (players may notice lag while it runs)." : "."));
        rep.Actions.Add(new LabAction
        {
            Label = $"Pre-generate {want:N0} blocks around spawn",
            Kind = "chunky",
            Args = new() { ["world"] = "minecraft:overworld", ["radius"] = want.ToString(CultureInfo.InvariantCulture), ["centerX"] = spawn.X.ToString(), ["centerZ"] = spawn.Z.ToString(), ["shape"] = "square" },
            Confirm = $"Start Chunky on the live server: a {want:N0}-block square around spawn ({spawn.X}, {spawn.Z})? About {newChunks:N0} new chunks" +
                      (time != null ? $", roughly {Dur(time.Value)}" : "") + ". You can pause it any time on the World page.",
        });
    }
}
