using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>Options several sandbox tests share.</summary>
public static class CommonOptions
{
    public static LabOption StopLive => new()
    {
        Key = "stopLive", Label = "Stop the live server during the test", Kind = "bool", Default = "false",
        Help = "Most accurate (the test gets the whole machine), but nobody can play until it's done. It's started again automatically afterwards.",
    };

    public static LabOption PauseBackgroundGen => new()
    {
        Key = "pauseBackgroundGen", Label = "Turn off background world generators in the test copy", Kind = "bool", Default = "true",
        Help = "Voxy world gen (Voxygen) keeps generating far terrain whenever the server has spare time, which hides the difference between settings. Only the copy is changed.",
    };

    public static LabOption Speed(string def = "8") => new()
    {
        Key = "speed", Label = "How fast players move", Kind = "choice", Default = def,
        Choices = new() { "4.3", "5.6", "8", "10", "16", "30" },
        ChoiceLabels = new() { "Walking (4.3 blocks/s)", "Sprinting (5.6)", "Riding / boats (8)", "Horse (10)", "Fast horse (16)", "Elytra (30)" },
    };

    public static readonly HashSet<string> BackgroundGenMods = new(StringComparer.OrdinalIgnoreCase) { "voxyworldgenv3", "voxyworldgen", "distanthorizons" };

    public static HashSet<string> Disabled(LabRun run) =>
        run.OptBool("pauseBackgroundGen") ? new HashSet<string>(BackgroundGenMods, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>(warm-up, measurement) for a precision choice.</summary>
    public static (TimeSpan Warm, TimeSpan Measure) Timing(string precision) => precision switch
    {
        "quick" => (TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)),
        "thorough" => (TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(120)),
        _ => (TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(60)),
    };

    public static LabOption Precision => new()
    {
        Key = "precision", Label = "Measurement length", Kind = "choice", Default = "normal",
        Choices = new() { "quick", "normal", "thorough" },
        ChoiceLabels = new() { "Quick (30 s per step)", "Normal (60 s per step)", "Thorough (2 min per step)" },
    };
}

/// <summary>
/// #1 Ideal render distance per player count (+ max capacity). For each render distance the test
/// copy is restarted, then fake players are added one step at a time - moving around, loading
/// chunks - until the server can't keep up. Run on pre-generated terrain (Chunky) and on brand-new
/// terrain, because generating chunks is far more expensive than loading them.
/// </summary>
public class RenderDistanceTest(LabServices s) : ILabTest
{
    private const double LoopRadius = 96;

    public LabTestInfo Info
    {
        get
        {
            var maxPlayers = int.TryParse(s.LiveProps.Get("max-players"), out var mp) ? mp : 20;
            var top = Math.Clamp(maxPlayers, 4, 64);
            var counts = new[] { 1, 2, 4, 6, 8, 12, 16, 20, 24, 32, 48, 64 }.Where(c => c <= top).ToList();
            if (!counts.Contains(top)) counts.Add(top);
            return new LabTestInfo
            {
                Id = "render-distance", Name = "Ideal render distance", Group = "Performance tuning", Icon = "Eye24",
                UsesSandbox = true, Heavy = true, Duration = "1-4 hours",
                Description = "Finds the best render distance for every player count, and the most players the server can handle at each distance. " +
                              "A copy of your server is filled with simulated players who move around and load chunks, on pre-generated terrain and on brand-new terrain.",
                Options = new()
                {
                    new() { Key = "rdMin", Label = "Lowest render distance", Kind = "int", Default = "4", Min = 2, Max = 64 },
                    new() { Key = "rdMax", Label = "Highest render distance", Kind = "int", Default = "48", Min = 2, Max = 64,
                        Help = "Minecraft itself caps the server's render distance at 32 unless a mod lifts it; the test measures the real limit first and reports anything above it as capped." },
                    new() { Key = "rdStep", Label = "Step", Kind = "int", Default = "4", Min = 1, Max = 16 },
                    new() { Key = "players", Label = "Player counts to test", Kind = "text", Default = string.Join(", ", counts),
                        Help = "Comma separated. Your max-players is " + maxPlayers + "." },
                    new() { Key = "terrain", Label = "Terrain", Kind = "choice", Default = "both",
                        Choices = new() { "both", "pregen", "fresh" },
                        ChoiceLabels = new() { "Both: pre-generated and new terrain", "Pre-generated only (with Chunky)", "New terrain only (without Chunky)" } },
                    new() { Key = "spread", Label = "Where players are", Kind = "choice", Default = "spread",
                        Choices = new() { "spread", "grouped" },
                        ChoiceLabels = new() { "Spread out (worst case - no shared chunks)", "Grouped (playing near each other)" } },
                    CommonOptions.Speed(),
                    new() { Key = "sim", Label = "Simulation distance (0 = keep yours)", Kind = "int", Default = "0", Min = 0, Max = 32,
                        Help = "Never more than the render distance being tested." },
                    new() { Key = "ideal", Label = "'Comfortable' means under (ms per tick)", Kind = "int", Default = "30", Min = 10, Max = 45,
                        Help = "The server has 50 ms per tick. Staying well under it leaves room for redstone, farms and lag spikes." },
                    new() { Key = "uploadMbps", Label = "Your internet upload speed (Mbit/s, 0 = don't know)", Kind = "int", Default = "0", Min = 0, Max = 10000,
                        Help = "From a speed test. Every chunk is sent to every player, so a high render distance can max out a home connection. Simulated players don't use the network, so this is estimated from your world's real chunk size." },
                    CommonOptions.Precision,
                    CommonOptions.PauseBackgroundGen,
                    CommonOptions.StopLive,
                },
            };
        }
    }

    private record Cell(CellResult? R, string Sev, string Text, string Tip);

    public async Task RunAsync(LabRun run)
    {
        // ---------------------------------------------------------------- options
        var rdMin = run.OptInt("rdMin", 4, 2, 64);
        var rdMax = Math.Max(rdMin, run.OptInt("rdMax", 48, 2, 64));
        var step = run.OptInt("rdStep", 4, 1, 16);
        var rds = new List<int>();
        for (var r = rdMin; r <= rdMax; r += step) rds.Add(r);
        if (rds[^1] != rdMax) rds.Add(rdMax);
        var counts = run.OptInts("players", 1, 200);
        if (counts.Count == 0) counts = new() { 1, 2, 4, 8 };
        var maxN = counts.Max();
        var terrains = run.Opt("terrain") switch { "pregen" => new List<string> { "pregen" }, "fresh" => new() { "fresh" }, _ => new() { "pregen", "fresh" } };
        var speed = run.OptDouble("speed", 8);
        var ideal = run.OptInt("ideal", 30, 10, 45);
        var (warm, measure) = CommonOptions.Timing(run.Opt("precision"));
        var live = s.LiveProps;
        var liveRd = int.TryParse(live.Get("view-distance"), out var lv) ? lv : 10;
        var liveSd = int.TryParse(live.Get("simulation-distance"), out var ls) ? ls : 10;
        var simOpt = run.OptInt("sim", 0, 0, 32);
        int SimFor(int rd) => Math.Max(2, Math.Min(simOpt > 0 ? simOpt : liveSd, rd));
        var grouped = run.Opt("spread") == "grouped";

        // ---------------------------------------------------------------- sandbox
        await using var sb = await Sandbox.CreateAsync(run, new Sandbox.Spec
        {
            EnsureCarpet = true,
            EnsureChunky = terrains.Contains("pregen"),
            DisableModIds = CommonOptions.Disabled(run),
            ExtraDiskGb = terrains.Contains("fresh") ? 25 : 8,
        });
        var (jvm, xmx, memNote) = run.SandboxJvm(run.LiveJvmArgs());
        sb.JvmArgs = jvm;
        if (memNote != null) run.Finding("info", memNote);
        foreach (var c in sb.Changes) run.Log(c);

        var spawn = Sandbox.WorldSpawn(sb.WorldDir);
        var fresh = WorldProbe.FreshCenter(sb.WorldDir);

        // ---------------------------------------------------------------- 1. real render distance limit
        var top = rds.Max();
        sb.SetProperties(new() { ["view-distance"] = top.ToString(), ["simulation-distance"] = SimFor(top).ToString() });
        run.Phase("Starting the test server");
        await sb.StartAsync(nice: run.Nice);
        await sb.TryCmdAsync("worldborder set 59999968");
        var cap = top;
        if (top > 16)
        {
            run.Phase($"Measuring how far chunks really load at render distance {top}");
            var measured = await WorldProbe.EffectiveViewDistanceAsync(run, sb, fresh.X, fresh.Z, top);
            if (measured > 0 && measured < top - 1)
            {
                cap = rds.Where(r => r <= measured).DefaultIfEmpty(rds[0]).Max();
                run.Finding("warn", $"The server never loads more than {measured} chunks out, so render distances above {cap} behave exactly like {cap}.",
                    $"Asked for {top}, but chunks only loaded {measured} out. Vanilla Minecraft caps the server's view distance at 32; a mod is needed to go further. Distances above {cap} were not tested.");
            }
            else if (top > 32)
                run.Finding("info", $"Render distances above 32 really work on this server (chunks loaded {measured} out at {top}).");
        }
        var tested = rds.Where(r => r <= cap).ToList();
        var effMax = tested.Max();

        // ---------------------------------------------------------------- 2. layouts + pre-generation
        var homes = grouped
            ? Layout.Ring(spawn.X, spawn.Z, maxN, 160)
            : Layout.Ring(spawn.X, spawn.Z, maxN, 2 * (effMax * 16 + LoopRadius) + 64);
        var rays = Layout.Ring(fresh.X, fresh.Z, maxN, 2 * effMax * 16 + 256, minRadius: 3000);
        var frontier = rays.Select(r => (r.X, r.Z)).ToList();
        double? genRate = null;
        if (terrains.Contains("pregen"))
        {
            var radius = 2 * LoopRadius + effMax * 16 + 48;
            var circles = homes.Select(h => (h.X, h.Z, radius)).ToList();
            var est = circles.Count * Math.PI * radius * radius / 256;
            run.Phase($"Pre-generating the test area with Chunky (up to {est:N0} chunks; existing ones are skipped)");
            genRate = await SandboxChunky.PregenAsync(run, sb, circles, p => run.Progress(0.08 * p));
            run.Log("Test area pre-generated");
        }

        // ---------------------------------------------------------------- 3. sweep
        var cells = new Dictionary<(string T, int Rd, int N), Cell>();
        // If the run is stopped early (someone joins, cancelled), still report what was measured.
        run.PartialReport = () => BuildReport(run, cells, rds, tested, cap, counts, terrains, liveRd, ideal, genRate, grouped, speed);
        var limitN = terrains.ToDictionary(t => t, _ => int.MaxValue);
        var total = tested.Count * terrains.Count * counts.Count;
        var done = 0;
        var baseProgress = terrains.Contains("pregen") ? 0.08 : 0.03;
        void Advance() { done++; run.Progress(baseProgress + (1 - baseProgress) * done / Math.Max(1, total)); }

        foreach (var rd in tested)
        {
            if (terrains.All(t => limitN[t] < counts[0]))
            {
                foreach (var t in terrains) foreach (var n in counts) { cells[(t, rd, n)] = Skip(); Advance(); }
                continue;
            }
            run.Phase($"Restarting the test server at render distance {rd} (simulation distance {SimFor(rd)})");
            await sb.RestartAsync(new() { ["view-distance"] = rd.ToString(), ["simulation-distance"] = SimFor(rd).ToString() }, run.Nice);

            foreach (var t in terrains)
            {
                await using var fleet = new BotFleet(run, sb) { Speed = speed, LoopRadius = LoopRadius };
                var prev = 0;
                var stopped = false;
                foreach (var n in counts)
                {
                    if (stopped || n > limitN[t]) { cells[(t, rd, n)] = Skip(); Advance(); continue; }
                    var added = 0;
                    while (fleet.Count < n)
                    {
                        var i = fleet.Count;
                        if (t == "pregen") await fleet.SpawnAsync("loop", homes[i].X, homes[i].Z, homes[i].Yaw + 90);
                        else await fleet.SpawnAsync("ray", frontier[i].X, frontier[i].Z, rays[i].Yaw);
                        added++;
                    }
                    fleet.StartMoving();
                    var area = Math.Pow(2 * rd + 1, 2);
                    var extra = t == "fresh" ? Math.Min(60, added * area / 400) : Math.Min(30, added * area / 3000);
                    var label = $"{TerrainName(t)} · render distance {rd} · {n} player{(n == 1 ? "" : "s")}";
                    run.Phase(label + ": warming up");
                    await run.Delay(warm + TimeSpan.FromSeconds(extra));
                    run.Phase(label + ": measuring");
                    var r = await Sampler.MeasureAsync(run, sb, fleet, measure);
                    var sev = Sampler.Verdict(r, ideal);
                    cells[(t, rd, n)] = new Cell(r, sev, r.Crashed ? "crash" : $"{r.AvgMspt:0}", r.Tooltip());
                    run.Log($"{label}: {r.AvgMspt:0.0} ms avg, P95 {r.P95:0.0}, terrain {r.ReadyPct:0}% ready, heap floor {r.HeapFloorMb / 1024:0.0} GB -> {SevWord(sev)}");
                    Advance();
                    if (sev == "bad")
                    {
                        limitN[t] = prev;
                        stopped = true;
                        if (r.Crashed) break;
                        continue;
                    }
                    prev = n;
                }
                // Mark anything left in this row as skipped (after a crash we broke out early).
                foreach (var n in counts.Where(n => !cells.ContainsKey((t, rd, n)))) { cells[(t, rd, n)] = Skip(); Advance(); }

                if (t == "fresh" && sb.Running)
                {
                    // Next time, start beyond everything generated so far so the land is new again.
                    for (var i = 0; i < fleet.Bots.Count; i++)
                    {
                        var pos = await fleet.PositionAsync(fleet.Bots[i]);
                        var dx = -Math.Sin(rays[i].Yaw * Math.PI / 180);
                        var dz = Math.Cos(rays[i].Yaw * Math.PI / 180);
                        var basePos = pos ?? frontier[i];
                        var skip = 2 * effMax * 16 + 160 + (pos == null ? speed * 600 : 0);
                        frontier[i] = (basePos.X + dx * skip, basePos.Z + dz * skip);
                    }
                }
                await fleet.KillAllAsync();
                if (!sb.Running) { run.Log("The test server stopped; it will be restarted for the next step"); break; }
            }
            foreach (var t in terrains)
                foreach (var n in counts.Where(n => !cells.ContainsKey((t, rd, n)))) { cells[(t, rd, n)] = Skip(); Advance(); }
        }
        run.Phase("Stopping the test server");
        await sb.StopAsync();

        // ---------------------------------------------------------------- 4. report
        BuildReport(run, cells, rds, tested, cap, counts, terrains, liveRd, ideal, genRate, grouped, speed);
    }

    private static Cell Skip() => new(null, "skip", "✕", "Not tested: the server already couldn't keep up with fewer players or a lower render distance.");
    private static Cell NotReached() => new(null, "skip", "–", "Not reached: the test was stopped before this step.");
    private static string TerrainName(string t) => t == "pregen" ? "Pre-generated terrain" : "New terrain";
    private static string SevWord(string sev) => sev switch { "good" => "comfortable", "warn" => "playable (near the limit)", _ => "too much" };

    /// <summary>Largest render distance where this player count (and every lower distance) was within <paramref name="ok"/>.</summary>
    private static int? Best(Dictionary<(string T, int Rd, int N), Cell> cells, string t, int n, List<int> rds, Func<string, bool> ok)
    {
        int? best = null;
        foreach (var rd in rds)
        {
            if (!cells.TryGetValue((t, rd, n), out var c) || !ok(c.Sev)) break;
            best = rd;
        }
        return best;
    }

    private static int? MaxPlayers(Dictionary<(string T, int Rd, int N), Cell> cells, string t, int rd, List<int> counts)
    {
        int? best = null;
        foreach (var n in counts)
        {
            if (!cells.TryGetValue((t, rd, n), out var c) || c.Sev is not ("good" or "warn")) break;
            best = n;
        }
        return best;
    }

    private void BuildReport(LabRun run, Dictionary<(string T, int Rd, int N), Cell> cells, List<int> rds, List<int> tested, int cap,
        List<int> counts, List<string> terrains, int liveRd, int ideal, double? genRate, bool grouped, double speed)
    {
        var rep = run.Report;
        var (peak, typical) = run.PlayerHistory();
        var usual = Math.Max(1, typical);
        var usualTested = counts.FirstOrDefault(c => c >= usual, counts.Max());
        bool Good(string sev) => sev == "good";
        bool Ok(string sev) => sev is "good" or "warn";

        // Network: simulated players don't download chunks, so estimate the upload real players
        // would need and (if the user told us their upload speed) let it limit the verdicts.
        var bpc = WorldProbe.BytesPerChunk(s);
        var upload = run.OptInt("uploadMbps", 0, 0, 10000);
        foreach (var key in cells.Keys.ToList())
        {
            var c = cells[key];
            if (c.R == null) continue;
            var need = key.N * WorldProbe.MovingMbps(key.Rd, speed, bpc);
            var tip = c.Tip + $"\nUpload real players would need while moving: about {need:0.#} Mbit/s" + (upload > 0 ? $" of your {upload}" : "");
            var sev = c.Sev;
            if (upload > 0 && sev is "good" or "warn")
            {
                if (need > upload * 0.9) { sev = "bad"; tip += " - more than your connection can send"; }
                else if (need > upload * 0.6 && sev == "good") { sev = "warn"; tip += " - close to your connection's limit"; }
            }
            cells[key] = c with { Sev = sev, Tip = tip };
        }

        // Heatmaps
        foreach (var t in terrains)
        {
            var table = new LabTable
            {
                Title = $"{TerrainName(t)}: average ms per tick",
                Subtitle = t == "pregen" ? "Players move around land that's already generated (after pre-generating with Chunky)." : "Players explore land that has never been generated (no pre-generation).",
                Heatmap = true,
                Columns = new() { "Players" },
                Note = $"Green = comfortable (under {ideal} ms), amber = playable but near the limit, red = lagging or terrain can't keep up, ✕ = not tested (already too much at a lower setting). Hover a cell for details.",
            };
            table.Columns.AddRange(rds.Select(r => r <= cap ? r.ToString() : $"{r}*"));
            foreach (var n in counts)
            {
                var row = new List<LabCell> { C(n.ToString()) };
                foreach (var rd in rds)
                {
                    if (rd > cap) { row.Add(C("=" + cap, "skip", $"Capped: render distance {rd} behaves like {cap} on this server.")); continue; }
                    var c = cells.TryGetValue((t, rd, n), out var x) ? x : NotReached();
                    row.Add(C(c.Text, c.Sev, c.Tip));
                }
                table.Rows.Add(row);
            }
            if (rds.Any(r => r > cap)) table.Note += $" * = above this server's limit of {cap}.";
            rep.Tables.Add(table);
        }

        // Summary per player count
        var summary = new LabTable { Title = "Best render distance by player count", Columns = new() { "Players" } };
        foreach (var t in terrains) summary.Columns.AddRange(new[] { $"Comfortable ({(t == "pregen" ? "pre-gen" : "new land")})", $"Max ({(t == "pregen" ? "pre-gen" : "new land")})" });
        foreach (var n in counts)
        {
            var row = new List<LabCell> { C(n.ToString()) };
            foreach (var t in terrains)
            {
                if (!cells.ContainsKey((t, tested[0], n)))
                {
                    row.Add(C("not reached", "skip"));
                    row.Add(C("not reached", "skip"));
                    continue;
                }
                var g = Best(cells, t, n, tested, Good);
                var m = Best(cells, t, n, tested, Ok);
                row.Add(C(g?.ToString() ?? "below " + tested[0], g != null ? "good" : "bad"));
                row.Add(C(m?.ToString() ?? "below " + tested[0], m != null ? (m == g ? "good" : "warn") : "bad"));
            }
            summary.Rows.Add(row);
        }
        rep.Tables.Insert(0, summary);

        // Capacity at the current render distance
        var liveCol = tested.Where(r => r <= liveRd).DefaultIfEmpty(tested[0]).Max();
        var capParts = new List<string>();
        foreach (var t in terrains)
        {
            var mp = MaxPlayers(cells, t, liveCol, counts);
            var allPass = mp == counts.Max();
            capParts.Add($"{(mp == null ? "fewer than " + counts[0] : allPass ? $"{mp}+" : mp.ToString())} player{(mp == 1 ? "" : "s")} {(t == "pregen" ? "in pre-generated terrain" : "exploring new terrain")}");
            rep.Metrics[$"maxPlayers_{t}_rd{liveCol}"] = mp ?? 0;
        }
        run.Finding(capParts.Count > 0 ? "info" : "warn", $"At your current render distance ({liveRd}{(liveCol != liveRd ? $", tested as {liveCol}" : "")}) the server handles {string.Join(", and ", capParts)}.");

        // Recommendation for the usual player count
        var pregenWorld = File.Exists(Path.Combine(s.ServerDir, "config", "chunky", "tasks.log"));
        var basis = terrains.Contains("pregen") && pregenWorld ? "pregen" : terrains.Contains("fresh") ? "fresh" : terrains[0];
        var rec = Best(cells, basis, usualTested, tested, Good) ?? Best(cells, basis, usualTested, tested, Ok);
        var other = terrains.FirstOrDefault(t => t != basis);
        var otherRec = other != null ? Best(cells, other, usualTested, tested, Good) : null;
        rep.Metrics["recommendedViewDistance"] = rec ?? 0;
        rep.Metrics["usualPlayers"] = usual;
        if (rec != null)
        {
            var atTop = rec == tested.Max();
            rep.Headline = $"For {usualTested} player{(usualTested == 1 ? "" : "s")}, render distance {rec} is comfortable" +
                           (atTop ? " - the highest tested, so there's room to spare" : "") +
                           (other != null && otherRec != null && otherRec != rec ? $" ({otherRec} while exploring {(other == "fresh" ? "new" : "pre-generated")} terrain)" : "") + ".";
            rep.Outcome = rec >= liveRd ? "good" : "warn";
            run.Finding(rec >= liveRd ? "good" : "warn",
                rec >= liveRd ? $"Your current render distance ({liveRd}) is fine for your usual {usual} player{(usual == 1 ? "" : "s")}." :
                    $"Your current render distance ({liveRd}) is more than the server comfortably handles for {usual} player{(usual == 1 ? "" : "s")}; {rec} is the recommended value.",
                (peak == 0 ? "Nobody played in the last 7 days, so this assumes 1 player - the tables show every player count tested. "
                    : $"Usual player count is the busiest 10% of the last 7 days ({typical}); the peak was {peak}. ") +
                $"Based on {(basis == "pregen" ? "pre-generated" : "new")} terrain" +
                (basis == "pregen" ? " because your world has been pre-generated with Chunky." : "."));
            if (rec != liveRd)
                rep.Actions.Add(new LabAction
                {
                    Label = $"{(rec > liveRd ? "Raise" : "Lower")} render distance to {rec}", Kind = "properties", Args = new() { ["view-distance"] = rec.ToString()! },
                    Confirm = $"Change view-distance from {liveRd} to {rec} in server.properties? It takes effect after the next restart.",
                });
        }
        else
        {
            rep.Headline = $"Even render distance {tested[0]} was too much for {usualTested} simulated players.";
            rep.Outcome = "bad";
        }

        if (terrains.Count == 2)
        {
            var gains = counts.Select(n => (n, a: Best(cells, "pregen", n, tested, Good) ?? 0, b: Best(cells, "fresh", n, tested, Good) ?? 0)).Where(x => x.a > x.b).ToList();
            if (gains.Count > 0)
                run.Finding("info", $"Pre-generated terrain lets you run a higher render distance (e.g. {gains[0].a} instead of {gains[0].b} with {gains[0].n} player{(gains[0].n == 1 ? "" : "s")}).",
                    "Generating chunks costs far more than loading them. Pre-generating the area people play in (World → Chunky) pays off.");
        }
        // Network estimate table
        var net = new LabTable
        {
            Title = "Network: what real players would need (estimated)",
            Columns = new() { "Render distance", "Join / teleport (one-time)", "Per moving player", $"{usualTested} moving player{(usualTested == 1 ? "" : "s")}", $"{counts.Max()} moving players" },
            Note = $"Estimated from your world's average chunk size ({bpc / 1024:0.0} KB) and players moving at {speed:0.#} blocks/s. Players standing still or in already-loaded areas need much less." +
                   (upload > 0 ? $" Compared with your upload speed of {upload} Mbit/s." : " Enter your upload speed in the settings to have it count toward the verdicts."),
        };
        foreach (var rd in tested)
        {
            var one = WorldProbe.MovingMbps(rd, speed, bpc);
            string? Sev(double mbps) => upload <= 0 ? null : mbps > upload * 0.9 ? "bad" : mbps > upload * 0.6 ? "warn" : "good";
            net.Rows.Add(new()
            {
                C(rd.ToString()), C($"{WorldProbe.JoinMb(rd, bpc):0} MB"), C($"{one:0.0} Mbit/s", Sev(one)),
                C($"{one * usualTested:0.0} Mbit/s", Sev(one * usualTested)), C($"{one * counts.Max():0.0} Mbit/s", Sev(one * counts.Max())),
            });
        }
        rep.Tables.Add(net);
        var liveNeed = WorldProbe.MovingMbps(liveRd, speed, bpc) * usualTested;
        if (upload <= 0)
            run.Finding("info", $"Sending chunks takes upload bandwidth too: at render distance {liveRd}, {usualTested} moving player{(usualTested == 1 ? "" : "s")} need about {liveNeed:0.#} Mbit/s.",
                "Simulated players don't use the network, so this part is an estimate. Typical home upload speeds are 10-40 Mbit/s; enter yours in the settings and rerun to include it.");
        else if (liveNeed > upload * 0.6)
            run.Finding(liveNeed > upload * 0.9 ? "bad" : "warn", $"At render distance {liveRd}, {usualTested} moving player{(usualTested == 1 ? "" : "s")} would need about {liveNeed:0.#} of your {upload} Mbit/s upload.",
                "When the upload is full, chunks arrive slowly and players see holes in the world, even though the server itself is fine.");

        run.Finding("info", $"How the test was run: {(grouped ? "players near each other" : "players spread out (no shared chunks)")}, moving at {speed:0.#} blocks/s; simulated players load and tick chunks exactly like real ones but don't send network traffic.",
            "Real players whose client render distance is lower than the server's load fewer chunks, so real-world headroom is usually a bit better.");
    }
}
