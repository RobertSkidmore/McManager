namespace McManager.Agent.Lab;

/// <summary>Facts about a (sandbox) world read straight from its files.</summary>
public static class WorldProbe
{
    /// <summary>
    /// A spot far away from every region file that already exists, so bots sent there really
    /// generate new terrain. Tries points on the axes and diagonals and keeps the emptiest.
    /// </summary>
    public static (double X, double Z) FreshCenter(string worldDir)
    {
        var dir = Sandbox.DimFolder(worldDir, "minecraft:overworld");
        var regions = Directory.Exists(dir)
            ? Directory.GetFiles(dir, "r.*.mca").Select(f => RegionFile.ParseName(Path.GetFileName(f))).Where(r => r != null).Select(r => r!.Value).ToList()
            : new List<(int Rx, int Rz)>();
        var maxAbs = regions.Count > 0 ? regions.Max(r => Math.Max(Math.Abs(r.Rx), Math.Abs(r.Rz))) : 0;
        var m = Math.Min((maxAbs + 300) * 512.0, 20_000_000);
        var best = (X: m, Z: 0.0);
        var bestDist = -1.0;
        foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) })
        {
            var x = dx * m;
            var z = dz * m;
            var nearest = regions.Count == 0 ? double.MaxValue : regions.Min(r => Math.Max(Math.Abs(r.Rx * 512 + 256 - x), Math.Abs(r.Rz * 512 + 256 - z)));
            if (nearest > bestDist) { bestDist = nearest; best = (x, z); }
        }
        return best;
    }

    /// <summary>
    /// How far out chunks really get fully loaded around one player, measured from the saved world:
    /// a single bot stands still on untouched land, then we count fully generated chunks outward
    /// along the four axes. This catches Minecraft's built-in render distance cap (vanilla clamps
    /// the server view distance to 32) or any mod that changes it.
    /// </summary>
    public static async Task<int> EffectiveViewDistanceAsync(LabRun run, Sandbox sb, double x, double z, int configured)
    {
        await using var fleet = new BotFleet(run, sb);
        await fleet.SpawnAsync("still", x, z, 0);
        var regionDir = Sandbox.DimFolder(sb.WorldDir, "minecraft:overworld");
        var cx = (int)Math.Floor(x / 16);
        var cz = (int)Math.Floor(z / 16);
        int? last = null;
        var measured = 0;
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(4);
        while (DateTime.UtcNow < until)
        {
            await run.Delay(TimeSpan.FromSeconds(15));
            await sb.TryCmdAsync("save-all flush");
            using var reader = new RegionFile.StatusReader(regionDir);
            var axes = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.Select(d =>
            {
                var k = 0;
                while (k < configured + 12 && reader.IsFull(cx + (k + 1) * d.Item1, cz + (k + 1) * d.Item2)) k++;
                return k;
            }).OrderBy(k => k).ToList();
            measured = (axes[1] + axes[2]) / 2;
            run.Log($"Render distance probe: chunks fully loaded {measured} out (asked for {configured})");
            if (last == measured && measured > 0) break;
            last = measured;
        }
        await fleet.KillAllAsync();
        return measured;
    }

    /// <summary>
    /// Average size of one chunk of this world (compressed, from the live region files). Chunk
    /// packets are zlib-compressed on the wire too, so this is a fair estimate of what sending one
    /// chunk to a player costs - simulated players don't use the network, so we estimate it.
    /// </summary>
    public static double BytesPerChunk(LabServices s)
    {
        var (chunks, bytes) = CountChunks(Sandbox.DimFolder(Path.Combine(s.ServerDir, s.LevelName), "minecraft:overworld"));
        return chunks > 1000 ? (double)bytes / chunks : 6500;
    }

    /// <summary>Upload needed (Mbit/s) for one player moving straight at <paramref name="speed"/> blocks/s.</summary>
    public static double MovingMbps(int rd, double speed, double bytesPerChunk) => (2 * rd + 1) * speed / 16 * bytesPerChunk * 8 / 1e6;

    /// <summary>One-time download (MB) when a player joins or teleports: every chunk in view.</summary>
    public static double JoinMb(int rd, double bytesPerChunk) => Math.Pow(2 * rd + 1, 2) * bytesPerChunk / 1048576;

    /// <summary>Total chunks in a dimension's region files (headers only) and their total size.</summary>
    public static (long Chunks, long Bytes) CountChunks(string regionDir)
    {
        if (!Directory.Exists(regionDir)) return (0, 0);
        long chunks = 0, bytes = 0;
        foreach (var f in Directory.GetFiles(regionDir, "r.*.mca"))
        {
            chunks += RegionFile.CountChunks(f);
            try { bytes += new FileInfo(f).Length; } catch { }
        }
        return (chunks, bytes);
    }
}
