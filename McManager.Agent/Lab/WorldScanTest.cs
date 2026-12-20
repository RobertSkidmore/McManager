using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

public record ScanIssue(string Dim, string Kind, string File, int Cx, int Cz, string Problem);

public sealed class ScanResult
{
    public int Files;
    public long Chunks;
    public long Bytes;
    public long Unsupported;
    public long Partial;
    public long Outdated;
    public int? MinDataVersion;
    public List<ScanIssue> Issues { get; } = new();
    public Dictionary<string, long> ChunksByDim { get; } = new();
}

/// <summary>
/// Reads every region file of a world (terrain, entities, POI): checks the location table, that
/// chunks don't overlap or run past the end of the file, and (deep mode) decompresses and walks
/// every chunk's NBT, checking it's stored where it says it is.
/// </summary>
public static class WorldScanner
{
    public static List<(string Dim, string Kind, string Dir)> Folders(string worldDir, bool extras)
    {
        var list = new List<(string, string, string)>();
        var kinds = extras ? new[] { "region", "entities", "poi" } : new[] { "region" };
        var modern = Path.Combine(worldDir, "dimensions");
        if (Directory.Exists(modern))
        {
            foreach (var ns in Directory.GetDirectories(modern))
                foreach (var d in Directory.GetDirectories(ns))
                    foreach (var k in kinds)
                        if (Directory.Exists(Path.Combine(d, k))) list.Add(($"{Path.GetFileName(ns)}:{Path.GetFileName(d)}", k, Path.Combine(d, k)));
        }
        foreach (var (dim, sub) in new[] { ("minecraft:overworld", ""), ("minecraft:the_nether", "DIM-1"), ("minecraft:the_end", "DIM1") })
            foreach (var k in kinds)
            {
                var p = Path.Combine(worldDir, sub, k);
                if (Directory.Exists(p) && !list.Any(x => x.Item3 == p)) list.Add((dim, k, p));
            }
        return list;
    }

    public static ScanResult Scan(string worldDir, bool deep, bool extras, int threads, int? currentDataVersion, Action<double>? progress, CancellationToken ct)
    {
        var result = new ScanResult();
        var files = Folders(worldDir, extras)
            .SelectMany(f => Directory.GetFiles(f.Dir, "r.*.mca").Select(path => (f.Dim, f.Kind, Path: path))).ToList();
        var done = 0;
        var gate = new object();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads), CancellationToken = ct }, f =>
        {
            var issues = new List<ScanIssue>();
            long chunks = 0, unsupported = 0, partial = 0, outdated = 0;
            int? minDv = null;
            try { ScanFile(f.Dim, f.Kind, f.Path, deep, currentDataVersion, issues, ref chunks, ref unsupported, ref partial, ref outdated, ref minDv); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new ScanIssue(f.Dim, f.Kind, Path.GetFileName(f.Path), 0, 0, "region file can't be read: " + ex.Message));
            }
            long size = 0;
            try { size = new FileInfo(f.Path).Length; } catch { }
            lock (gate)
            {
                result.Files++;
                result.Chunks += chunks;
                result.Bytes += size;
                result.Unsupported += unsupported;
                result.Partial += partial;
                result.Outdated += outdated;
                if (minDv != null) result.MinDataVersion = Math.Min(result.MinDataVersion ?? int.MaxValue, minDv.Value);
                if (f.Kind == "region") result.ChunksByDim[f.Dim] = result.ChunksByDim.GetValueOrDefault(f.Dim) + chunks;
                result.Issues.AddRange(issues);
                done++;
                if (done % 10 == 0) progress?.Invoke((double)done / files.Count);
            }
        });
        progress?.Invoke(1);
        return result;
    }

    private static void ScanFile(string dim, string kind, string path, bool deep, int? currentDv, List<ScanIssue> issues,
        ref long chunks, ref long unsupported, ref long partial, ref long outdated, ref int? minDv)
    {
        var name = Path.GetFileName(path);
        var (rx, rz) = RegionFile.ParseName(name) ?? (0, 0);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        if (fs.Length == 0) return; // an empty region file is normal (nothing saved there yet)
        if (fs.Length < 2 * RegionFile.Sector)
        {
            issues.Add(new ScanIssue(dim, kind, name, rx * 32, rz * 32, $"file is truncated ({fs.Length} bytes, the header alone is 8192)"));
            return;
        }
        var locs = RegionFile.ReadLocations(fs);
        var sectors = (int)((fs.Length + RegionFile.Sector - 1) / RegionFile.Sector);
        var owner = new short[sectors + 1];
        for (var i = 0; i < 1024; i++)
        {
            var loc = locs[i];
            if (loc.Offset == 0 && loc.Count == 0) continue;
            chunks++;
            var cx = rx * 32 + (i & 31);
            var cz = rz * 32 + (i >> 5);
            void Bad(string problem) => issues.Add(new ScanIssue(dim, kind, name, cx, cz, problem));

            // Overlap check: two chunks claiming the same sectors corrupt each other.
            if (loc.Offset >= 2 && loc.Offset + loc.Count <= sectors)
            {
                var clash = -1;
                for (var sct = loc.Offset; sct < loc.Offset + loc.Count; sct++)
                {
                    if (owner[sct] != 0 && clash < 0) clash = owner[sct] - 1;
                    owner[sct] = (short)(i + 1);
                }
                if (clash >= 0) Bad($"shares disk space with chunk {rx * 32 + (clash & 31)}, {rz * 32 + (clash >> 5)} (one of them is overwritten)");
            }

            var data = RegionFile.ReadChunk(fs, path, i, loc, out var error, out var unsup);
            if (unsup) { unsupported++; continue; }
            if (data == null) { Bad(error ?? "unreadable"); continue; }
            if (!deep) continue;
            try
            {
                var info = NbtProbe.Scan(data);
                if (info.DataVersion is int dv)
                {
                    minDv = Math.Min(minDv ?? int.MaxValue, dv);
                    if (currentDv is int cur && dv < cur) outdated++;
                }
                if (kind == "region")
                {
                    if (info.LegacyLevel) continue; // pre-1.18 layout, upgraded by the game when loaded
                    if (info.XPos is int x && info.ZPos is int z && (x != cx || z != cz)) Bad($"data says it's chunk {x}, {z} (stored in the wrong place)");
                    if (info.Status != null && !info.Status.EndsWith("full", StringComparison.Ordinal)) partial++;
                }
                else if (kind == "entities" && info.Position is { Length: 2 } p && (p[0] != cx || p[1] != cz))
                    Bad($"entity data says it's for chunk {p[0]}, {p[1]}");
            }
            catch (InvalidDataException ex) { Bad("chunk data is garbled (" + ex.Message + ")"); }
        }
    }

    /// <summary>Re-reads just the flagged chunks (a live server may have been mid-write the first time).</summary>
    public static List<ScanIssue> Recheck(string worldDir, List<ScanIssue> issues, bool deep)
    {
        var still = new List<ScanIssue>();
        var folders = Folders(worldDir, true);
        foreach (var g in issues.GroupBy(i => (i.Dim, i.Kind, i.File)))
        {
            var dir = folders.FirstOrDefault(f => f.Dim == g.Key.Dim && f.Kind == g.Key.Kind).Dir;
            if (dir == null) { still.AddRange(g); continue; }
            var tmp = new List<ScanIssue>();
            long a = 0, b = 0, c = 0, d = 0;
            int? e = null;
            try { ScanFile(g.Key.Dim, g.Key.Kind, Path.Combine(dir, g.Key.File), deep, null, tmp, ref a, ref b, ref c, ref d, ref e); }
            catch { still.AddRange(g); continue; }
            still.AddRange(tmp.Where(t => g.Any(x => x.Cx == t.Cx && x.Cz == t.Cz)));
        }
        return still;
    }

    public static int? CurrentDataVersion(string worldDir)
    {
        try
        {
            var root = Nbt.ReadFile(Path.Combine(worldDir, "level.dat"));
            return root.TryGetValue("Data", out var d) && d is Dictionary<string, object?> data ? Nbt.AsInt(data.GetValueOrDefault("DataVersion")) : null;
        }
        catch { return null; }
    }

    public static LabTable IssueTable(List<ScanIssue> issues, string title)
    {
        var t = new LabTable
        {
            Title = title, Columns = new() { "Dimension", "Data", "Chunk", "Blocks", "Problem", "File" },
            Note = "A damaged chunk usually shows up in game as a hole, missing builds or a crash when someone walks there. Fix by restoring that area from a backup (or deleting the chunk so it regenerates) while the server is stopped.",
        };
        foreach (var i in issues.OrderBy(i => i.Dim).ThenBy(i => i.Kind).Take(200))
            t.Rows.Add(new()
            {
                C((i.Dim.StartsWith("minecraft:") ? i.Dim[10..] : i.Dim).Replace('_', ' ')),
                C(i.Kind switch { "region" => "terrain", "entities" => "entities", "poi" => "points of interest", _ => i.Kind }),
                C($"{i.Cx}, {i.Cz}"), C($"{i.Cx * 16}, {i.Cz * 16}"), C(i.Problem, "bad"), C(i.File),
            });
        if (issues.Count > 200) t.Note += $" Showing 200 of {issues.Count}.";
        return t;
    }
}

/// <summary>#10 World corruption scan of the live world (read-only).</summary>
public class WorldScanTest(LabServices s) : ILabTest
{
    public LabTestInfo Info => new()
    {
        Id = "world-scan", Name = "World corruption scan", Group = "Safety drills", Icon = "ShieldCheckmark24", Duration = "1-5 minutes",
        Description = "Reads every region file of your world - terrain, entities and points of interest - and flags damaged chunks before players run into them. " +
                      "Read-only: nothing is changed, and it runs fine while the server is up.",
        Options = new()
        {
            new() { Key = "deep", Label = "Deep check (decompress and read every chunk)", Kind = "bool", Default = "true",
                Help = "Off = only check each file's chunk table, which is much faster but misses damaged chunk contents." },
            new() { Key = "extras", Label = "Also check entity and point-of-interest data", Kind = "bool", Default = "true" },
        },
    };

    public async Task RunAsync(LabRun run)
    {
        var world = Path.Combine(s.ServerDir, s.LevelName);
        if (!Directory.Exists(world)) throw new LabAbortException($"World folder '{s.LevelName}' not found.");
        if (s.LiveReady)
        {
            run.Phase("Asking the server to save everything first");
            if (await s.Rcon.TrySendAsync("save-all flush", run.Ct) == null)
                run.Finding("info", "Couldn't ask the server to save first (console unavailable), so chunks it's writing right now might look odd - anything flagged is checked twice.");
        }
        var threads = s.Players.OnlineNames.Count > 0 ? 2 : Math.Max(2, Environment.ProcessorCount / 3);
        run.Phase($"Reading every region file ({threads} threads)");
        var deep = run.OptBool("deep");
        var result = await Task.Run(() => WorldScanner.Scan(world, deep, run.OptBool("extras"), threads, WorldScanner.CurrentDataVersion(world),
            p => run.Progress(p * 0.95), run.Ct));
        var issues = result.Issues;
        if (issues.Count > 0)
        {
            run.Phase($"Re-checking {issues.Count} flagged chunk(s)");
            await run.Delay(TimeSpan.FromSeconds(3));
            issues = WorldScanner.Recheck(world, issues, deep);
        }
        Report(run, result, issues, deep);
    }

    public static void Report(LabRun run, ScanResult r, List<ScanIssue> issues, bool deep)
    {
        var rep = run.Report;
        rep.Metrics["chunks"] = r.Chunks;
        rep.Metrics["damaged"] = issues.Count;
        var summary = new LabTable { Title = "What was checked", Columns = new() { "Dimension", "Terrain chunks" } };
        foreach (var (dim, n) in r.ChunksByDim.OrderByDescending(kv => kv.Value))
            summary.Rows.Add(new() { C((dim.StartsWith("minecraft:") ? dim[10..] : dim).Replace('_', ' ')), C(n.ToString("N0")) });
        summary.Note = $"{r.Files:N0} region files, {r.Chunks:N0} chunk records in total, {Mb(r.Bytes / 1048576.0)}." +
                       (r.Partial > 0 ? $" {r.Partial:N0} terrain chunks are only partly generated - that's normal around the edges of explored land, and far-terrain generators like Voxygen leave many of them; they finish generating when someone gets close." : "") +
                       (r.Outdated > 0 ? $" {r.Outdated:N0} chunks were saved by an older Minecraft version; they're upgraded automatically when loaded." : "") +
                       (r.Unsupported > 0 ? $" {r.Unsupported:N0} chunks use LZ4/custom compression and weren't decompressed." : "");
        rep.Tables.Add(summary);
        if (issues.Count > 0)
        {
            rep.Tables.Add(WorldScanner.IssueTable(issues, $"Damaged chunks ({issues.Count})"));
            foreach (var i in issues.Where(i => i.Kind == "region").Take(3))
                rep.Actions.Add(new LabAction
                {
                    Label = $"Copy teleport to chunk {i.Cx}, {i.Cz}", Kind = "copy",
                    Args = new() { ["text"] = $"/execute in {i.Dim} run tp @s {i.Cx * 16 + 8} 200 {i.Cz * 16 + 8}" },
                });
            rep.Outcome = "bad";
            rep.Headline = $"{issues.Count} damaged chunk{(issues.Count == 1 ? "" : "s")} found in {r.Chunks:N0}.";
            run.Finding("bad", rep.Headline, "Make a backup of the world as it is now, then restore the affected areas from an older backup or let them regenerate.");
        }
        else
        {
            rep.Outcome = "good";
            rep.Headline = $"No damage found: {r.Chunks:N0} chunks in {r.Files:N0} region files {(deep ? "read and verified" : "have valid chunk tables")}.";
            run.Finding("good", rep.Headline);
        }
    }
}
