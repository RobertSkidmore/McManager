using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #6 Lag hotspot finder (live server, read-only). Counts entities by type in every dimension,
/// samples random entity positions to find where they pile up, counts exactly around each pile,
/// names the nearest player, and lists force-loaded chunks (which tick even when nobody's on).
/// </summary>
public partial class HotspotTest(LabServices s) : ILabTest
{
    private static readonly string[] Types =
    {
        "item", "experience_orb", "arrow", "spectral_arrow", "trident", "villager", "wandering_trader", "iron_golem", "cow", "mooshroom", "sheep",
        "pig", "chicken", "rabbit", "horse", "donkey", "mule", "llama", "goat", "camel", "cat", "wolf", "fox", "parrot", "bee", "axolotl", "frog",
        "tadpole", "turtle", "armadillo", "sniffer", "panda", "polar_bear", "zombie", "zombie_villager", "husk", "drowned", "skeleton", "stray",
        "bogged", "creeper", "spider", "cave_spider", "enderman", "witch", "slime", "magma_cube", "phantom", "blaze", "ghast", "piglin",
        "piglin_brute", "zombified_piglin", "hoglin", "zoglin", "strider", "wither_skeleton", "guardian", "elder_guardian", "shulker",
        "silverfish", "endermite", "squid", "glow_squid", "cod", "salmon", "tropical_fish", "pufferfish", "dolphin", "bat", "allay", "breeze",
        "warden", "creaking", "minecart", "chest_minecart", "hopper_minecart", "furnace_minecart", "tnt_minecart", "armor_stand",
        "item_frame", "glow_item_frame", "painting", "falling_block", "tnt", "item_display", "block_display", "text_display", "interaction",
    };

    public LabTestInfo Info => new()
    {
        Id = "hotspots", Name = "Lag hotspot finder", Group = "Live server", Icon = "Fire24", Duration = "about 1 minute",
        Description = "Finds what's piling up on the live server right now - dropped items, mob farms, villagers, minecarts - where it is and which player " +
                      "it's near, plus chunks that stay loaded even when nobody's online. Read-only; cleanup buttons ask first.",
        Options = new()
        {
            new() { Key = "samples", Label = "Positions sampled per entity type", Kind = "int", Default = "12", Min = 4, Max = 40,
                Help = "More samples find smaller piles, but take longer." },
        },
    };

    private async Task<int?> Count(string cmd) => WorldService.ParseCount(await s.Rcon.TrySendAsync(cmd, CancellationToken.None));

    [GeneratedRegex(@"""([a-z0-9_.\-]+:[a-z0-9_./\-]+)""")]
    private static partial Regex QuotedIdRx();
    [GeneratedRegex(@"\[(-?\d+), (-?\d+)\]")]
    private static partial Regex ChunkPairRx();

    public async Task RunAsync(LabRun run)
    {
        if (!s.LiveReady) throw new LabAbortException("The server needs to be running for this test.");
        try { await s.Rcon.SendAsync("list", run.Ct); }
        catch (RconException ex) { throw new LabAbortException($"Can't reach the server console (RCON): {ex.Message.Replace("RCON failed: ", "")}"); }
        var samplesPer = run.OptInt("samples", 12, 4, 40);
        var dims = s.World.Dimensions().Select(d => d.Id).ToList();
        if (dims.Count == 0) dims = new() { "minecraft:overworld", "minecraft:the_nether", "minecraft:the_end" };

        // ---- 1. totals and per-type counts
        run.Phase("Counting entities by type");
        var totals = new Dictionary<string, int>();
        var byType = new Dictionary<(string Dim, string Type), int>();
        var step = 0;
        foreach (var dim in dims)
        {
            var t = await Count($"execute in {dim} if entity @e[distance=0..,type=!minecraft:player]") ?? 0;
            totals[dim] = t;
            if (t == 0) continue;
            foreach (var type in Types)
            {
                run.Check();
                var n = await Count($"execute in {dim} if entity @e[distance=0..,type=minecraft:{type}]");
                if (n > 0) byType[(dim, type)] = n.Value;
            }
            run.Progress(0.3 * ++step / dims.Count);
        }

        // ---- 2. players
        var players = new List<(string Name, string Dim, double X, double Y, double Z)>();
        foreach (var name in s.Players.OnlineNames)
        {
            var pos = BotFleet.ParsePos(await s.Rcon.TrySendAsync($"data get entity {name} Pos", run.Ct));
            var dimText = await s.Rcon.TrySendAsync($"data get entity {name} Dimension", run.Ct);
            var dm = dimText != null ? QuotedIdRx().Match(dimText) : Match.Empty;
            if (pos != null) players.Add((name, dm.Success ? dm.Groups[1].Value : "minecraft:overworld", pos.Value.X, pos.Value.Y, pos.Value.Z));
        }

        // ---- 3. sample positions of the most common types to find piles
        run.Phase("Finding where entities pile up");
        var samples = new List<(string Dim, string Type, double X, double Z)>();
        var topTypes = byType.Where(kv => kv.Value >= 8).OrderByDescending(kv => kv.Value).Take(14).ToList();
        step = 0;
        foreach (var ((dim, type), n) in topTypes)
        {
            for (var i = 0; i < Math.Min(samplesPer, n); i++)
            {
                run.Check();
                var p = BotFleet.ParsePos(await s.Rcon.TrySendAsync($"execute in {dim} run data get entity @e[distance=0..,type=minecraft:{type},sort=random,limit=1] Pos", run.Ct));
                if (p != null) samples.Add((dim, type, p.Value.X, p.Value.Z));
            }
            run.Progress(0.3 + 0.4 * ++step / Math.Max(1, topTypes.Count));
        }
        var candidates = samples.GroupBy(x => (x.Dim, Cx: (int)Math.Floor(x.X / 16), Cz: (int)Math.Floor(x.Z / 16)))
            .OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();

        // ---- 4. exact counts around each pile (3x3 chunks), skipping overlaps
        run.Phase("Counting around each hotspot");
        var spots = new List<(string Dim, int Cx, int Cz, int Total, List<(string Type, int N)> Types)>();
        foreach (var c in candidates)
        {
            if (spots.Count >= 8) break;
            if (spots.Any(sp => sp.Dim == c.Dim && Math.Abs(sp.Cx - c.Cx) <= 2 && Math.Abs(sp.Cz - c.Cz) <= 2)) continue;
            run.Check();
            var x0 = (c.Cx - 1) * 16;
            var z0 = (c.Cz - 1) * 16;
            var area = $"positioned {x0} -64 {z0}";
            var total = await Count($"execute in {c.Dim} {area} if entity @e[dx=47,dy=448,dz=47,type=!minecraft:player]") ?? 0;
            if (total < 25) continue;
            var types = new List<(string, int)>();
            foreach (var type in samples.Where(x => x.Dim == c.Dim).Select(x => x.Type).Distinct().Append("item").Distinct())
            {
                var n = await Count($"execute in {c.Dim} {area} if entity @e[dx=47,dy=448,dz=47,type=minecraft:{type}]") ?? 0;
                if (n > 0) types.Add((type, n));
            }
            spots.Add((c.Dim, c.Cx, c.Cz, total, types.OrderByDescending(t => t.Item2).ToList()));
        }
        run.Progress(0.85);

        // ---- 5. force-loaded chunks
        var forced = new List<(string Dim, int X, int Z)>();
        foreach (var dim in dims)
        {
            var r = await s.Rcon.TrySendAsync($"execute in {dim} run forceload query", run.Ct);
            if (r == null) continue;
            foreach (Match m in ChunkPairRx().Matches(r)) forced.Add((dim, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
        }

        Report(run, totals, byType, spots, players, forced);
    }

    private static string Pretty(string id) => (id.StartsWith("minecraft:") ? id[10..] : id).Replace('_', ' ');

    private void Report(LabRun run, Dictionary<string, int> totals, Dictionary<(string Dim, string Type), int> byType,
        List<(string Dim, int Cx, int Cz, int Total, List<(string Type, int N)> Types)> spots,
        List<(string Name, string Dim, double X, double Y, double Z)> players, List<(string Dim, int X, int Z)> forced)
    {
        var rep = run.Report;
        var total = totals.Values.Sum();
        var items = byType.Where(kv => kv.Key.Type == "item").Sum(kv => kv.Value);
        var orbs = byType.Where(kv => kv.Key.Type == "experience_orb").Sum(kv => kv.Value);
        var villagers = byType.Where(kv => kv.Key.Type == "villager").Sum(kv => kv.Value);
        var carts = byType.Where(kv => kv.Key.Type is "hopper_minecart" or "chest_minecart" or "minecart" or "furnace_minecart" or "tnt_minecart").Sum(kv => kv.Value);
        rep.Metrics["entities"] = total;
        rep.Metrics["items"] = items;
        var mspt = s.Monitor.Mspt;

        // Types table
        var types = new LabTable { Title = "Loaded entities by type", Columns = new() { "Type", "Count", "Where" } };
        foreach (var g in byType.GroupBy(kv => kv.Key.Type).Select(g => (Type: g.Key, N: g.Sum(x => x.Value), Dims: g.Select(x => $"{Pretty(x.Key.Dim)} {x.Value}")))
                     .OrderByDescending(x => x.N).Take(25))
        {
            var sev = g.Type == "item" && g.N > 2000 || g.N > 1500 ? "bad" : g.Type == "item" && g.N > 500 || g.N > 400 ? "warn" : null;
            types.Rows.Add(new() { C(Pretty(g.Type), sev), C(g.N.ToString("N0"), sev), C(string.Join(", ", g.Dims)) });
        }
        var other = total - byType.Values.Sum();
        if (other > 0) types.Rows.Add(new() { C("other (boats, projectiles, modded...)"), C(other.ToString("N0")), C("") });
        rep.Tables.Add(types);

        // Hotspots
        if (spots.Count > 0)
        {
            var hs = new LabTable
            {
                Title = "Hotspots (3×3 chunk areas)", Columns = new() { "Where", "Entities", "Mostly", "Nearest player" },
                Note = "Found by sampling random entities, so very small piles can be missed. Use the copy buttons below to teleport there and have a look.",
            };
            foreach (var sp in spots.OrderByDescending(x => x.Total))
            {
                var bx = sp.Cx * 16 + 8;
                var bz = sp.Cz * 16 + 8;
                var near = players.Where(p => p.Dim == sp.Dim).Select(p => (p.Name, D: Math.Sqrt(Math.Pow(p.X - bx, 2) + Math.Pow(p.Z - bz, 2)))).OrderBy(p => p.D).FirstOrDefault();
                var sev = sp.Total > 600 ? "bad" : sp.Total > 250 ? "warn" : null;
                hs.Rows.Add(new()
                {
                    C($"{Pretty(sp.Dim)}  {bx}, {bz}", sev),
                    C(sp.Total.ToString("N0"), sev),
                    C(string.Join(", ", sp.Types.Take(4).Select(t => $"{t.N} {Pretty(t.Type)}"))),
                    C(near.Name != null ? $"{near.Name} ({near.D:N0} blocks)" : players.Count == 0 ? "nobody online" : "nobody in this dimension"),
                });
            }
            rep.Tables.Add(hs);
            foreach (var sp in spots.OrderByDescending(x => x.Total).Take(3))
            {
                var cmd = $"/execute in {sp.Dim} run tp @s {sp.Cx * 16 + 8} 120 {sp.Cz * 16 + 8}";
                rep.Actions.Add(new LabAction { Label = $"Copy teleport to {sp.Cx * 16 + 8}, {sp.Cz * 16 + 8}", Kind = "copy", Args = new() { ["text"] = cmd } });
            }
        }

        if (forced.Count > 0)
        {
            var ft = new LabTable
            {
                Title = "Force-loaded chunks", Columns = new() { "Dimension", "Chunk", "Blocks" },
                Note = "These stay loaded and keep ticking (farms, redstone) even when nobody is online. Remove with /forceload remove <x> <z> if they're not needed.",
            };
            foreach (var f in forced.Take(60)) ft.Rows.Add(new() { C(Pretty(f.Dim)), C($"{f.X}, {f.Z}"), C($"{f.X * 16}, {f.Z * 16}") });
            rep.Tables.Add(ft);
            run.Finding(forced.Count > 25 ? "warn" : "info", $"{forced.Count} chunk{(forced.Count == 1 ? " is" : "s are")} force-loaded and tick all the time.");
        }

        // Findings + headline
        var worst = spots.OrderByDescending(x => x.Total).FirstOrDefault();
        if (items > 2000) run.Finding("bad", $"{items:N0} dropped items are lying around - that's a classic cause of lag.", "Hopper/water item collectors, broken farms or a death pile. Clearing them is safe for anything that isn't in a chest.");
        else if (items > 500) run.Finding("warn", $"{items:N0} dropped items are lying around.");
        if (orbs > 300) run.Finding("warn", $"{orbs:N0} experience orbs are loaded (often from a mob farm with nobody collecting).");
        if (villagers > 150) run.Finding("warn", $"{villagers:N0} villagers are loaded. Villager AI is one of the most expensive things in the game.");
        if (carts > 100) run.Finding("warn", $"{carts:N0} minecarts are loaded (hopper/chest minecarts in storage systems are expensive).");
        if (total > 6000) run.Finding("bad", $"{total:N0} entities are loaded in total.");
        else if (total > 3000) run.Finding("warn", $"{total:N0} entities are loaded in total.");
        if (worst.Total > 250)
            run.Finding(worst.Total > 600 ? "bad" : "warn", $"Biggest pile: {worst.Total:N0} entities around {worst.Cx * 16 + 8}, {worst.Cz * 16 + 8} ({Pretty(worst.Dim)}), mostly {string.Join(", ", worst.Types.Take(2).Select(t => Pretty(t.Type)))}.");
        if (players.Count == 0)
            run.Finding("info", "Nobody is online, so only always-loaded chunks were checked. Run it again while people play to see their areas too.");

        if (items > 0)
            rep.Actions.Add(new LabAction
            {
                Label = $"Remove all {items:N0} dropped items", Kind = "command", Args = new() { ["command"] = "kill @e[type=minecraft:item]" },
                Confirm = $"Remove all {items:N0} dropped items lying on the ground in loaded chunks? Items in chests and inventories aren't affected. This can't be undone.",
            });
        if (orbs > 0)
            rep.Actions.Add(new LabAction
            {
                Label = $"Remove {orbs:N0} experience orbs", Kind = "command", Args = new() { ["command"] = "kill @e[type=minecraft:experience_orb]" },
                Confirm = $"Remove all {orbs:N0} experience orbs in loaded chunks? This can't be undone.",
            });

        var bad = run.Report.Findings.Any(f => f.Severity == "bad");
        var warn = run.Report.Findings.Any(f => f.Severity == "warn");
        rep.Outcome = bad ? "bad" : warn ? "warn" : "good";
        rep.Headline = bad || warn
            ? $"{total:N0} entities loaded" + (worst.Total > 0 ? $"; the biggest pile is {worst.Total:N0} around {worst.Cx * 16 + 8}, {worst.Cz * 16 + 8}" : "") + (mspt is double m ? $" (tick time now {m:0.0} ms)." : ".")
            : $"Nothing is piling up: {total:N0} entities loaded" + (mspt is double m2 ? $", tick time {m2:0.0} ms." : ".");
    }
}
