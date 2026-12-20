using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using McManager.Agent.Lab;

namespace McManager.Agent;

/// <summary>
/// Top-down map of the overworld from the region files (one pixel per block, Minecraft map colours with
/// north-south relief shading), plus where online players are. Used by the friends edition's Map tab and
/// the Home spotlight. Renders only chunks Minecraft has saved; cached for a minute.
/// </summary>
public partial class MapService(AgentConfig cfg, RconClient rcon, ServerControl server)
{
    private readonly object _gate = new();
    private (DateTime At, int Radius, MapImage Img)? _cache;

    public record MapImage(string Png, int X0, int Z0, int Width, int Height, int Chunks);
    public record PlayerPos(string Name, double X, double Y, double Z, string Dimension);

    private string LevelDir()
    {
        var props = PropertiesFile.Load(Path.Combine(cfg.ServerDir, "server.properties"));
        return Path.Combine(cfg.ServerDir, props.Get("level-name") is { Length: > 0 } n ? n : "world");
    }

    public MapImage Render(int radius)
    {
        radius = Math.Clamp(radius, 64, 1024);
        lock (_gate)
        {
            if (_cache is { } c && c.Radius == radius && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(60)) return c.Img;
        }
        var img = RenderNow(radius);
        lock (_gate) _cache = (DateTime.UtcNow, radius, img);
        return img;
    }

    private MapImage RenderNow(int radius)
    {
        // Minecraft 26.x keeps each dimension under dimensions/<ns>/<name>/; older worlds use <world>/region.
        var regionDir = Path.Combine(LevelDir(), "dimensions", "minecraft", "overworld", "region");
        if (!Directory.Exists(regionDir)) regionDir = Path.Combine(LevelDir(), "region");
        var cr = (radius + 15) / 16; // chunk radius around 0,0
        var heights = new Dictionary<(int, int), (short[] H, byte[] C)>();
        if (Directory.Exists(regionDir))
        {
            foreach (var path in Directory.EnumerateFiles(regionDir, "r.*.mca"))
            {
                if (RegionFile.ParseName(Path.GetFileName(path)) is not { } rp) continue;
                if (rp.Rx * 32 > cr || (rp.Rx + 1) * 32 <= -cr || rp.Rz * 32 > cr || (rp.Rz + 1) * 32 <= -cr) continue;
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var locs = RegionFile.ReadLocations(fs);
                    for (var i = 0; i < 1024; i++)
                    {
                        if (locs[i].Offset == 0) continue;
                        var cx = rp.Rx * 32 + (i & 31); var cz = rp.Rz * 32 + (i >> 5);
                        if (Math.Abs(cx) > cr || Math.Abs(cz) > cr) continue;
                        var bytes = RegionFile.ReadChunk(fs, path, i, locs[i], out _, out _);
                        if (bytes == null) continue;
                        if (ChunkColumns(bytes) is { } col) heights[(cx, cz)] = col;
                    }
                }
                catch (IOException) { }
            }
        }
        if (heights.Count == 0) return new MapImage("", 0, 0, 0, 0, 0);
        int minCx = heights.Keys.Min(k => k.Item1), maxCx = heights.Keys.Max(k => k.Item1);
        int minCz = heights.Keys.Min(k => k.Item2), maxCz = heights.Keys.Max(k => k.Item2);
        int w = (maxCx - minCx + 1) * 16, h = (maxCz - minCz + 1) * 16;
        var rgb = new byte[w * h * 3];
        var top = new short[w * h];
        Array.Fill(top, short.MinValue);
        var cls = new byte[w * h];
        foreach (var ((cx, cz), (H, C)) in heights)
        {
            for (var z = 0; z < 16; z++)
            for (var x = 0; x < 16; x++)
            {
                var px = (cx - minCx) * 16 + x; var pz = (cz - minCz) * 16 + z;
                top[pz * w + px] = H[z * 16 + x]; cls[pz * w + px] = C[z * 16 + x];
            }
        }
        for (var z = 0; z < h; z++)
        for (var x = 0; x < w; x++)
        {
            var i = z * w + x;
            if (top[i] == short.MinValue) { rgb[i * 3] = 29; rgb[i * 3 + 1] = 42; rgb[i * 3 + 2] = 31; continue; } // not generated
            var (r, g, b) = Palette[cls[i]];
            // Map-style relief: lighter facing north-up slopes, darker going down
            var north = z > 0 && top[i - w] != short.MinValue ? top[i - w] : top[i];
            var shade = cls[i] == Water ? 1.0 : top[i] > north ? 1.12 : top[i] < north ? 0.82 : 1.0;
            rgb[i * 3] = (byte)Math.Clamp(r * shade, 0, 255); rgb[i * 3 + 1] = (byte)Math.Clamp(g * shade, 0, 255); rgb[i * 3 + 2] = (byte)Math.Clamp(b * shade, 0, 255);
        }
        return new MapImage(Convert.ToBase64String(Png(w, h, rgb)), minCx * 16, minCz * 16, w, h, heights.Count);
    }

    // ---------------- colours ----------------

    private const byte Water = 1;
    private static readonly (byte, byte, byte)[] Palette =
    [
        (110, 169, 60),  // 0 grass (the app's map green)
        (66, 145, 169),  // 1 water (--map-water)
        (58, 112, 40),   // 2 leaves / plants
        (128, 128, 128), // 3 stone
        (224, 211, 154), // 4 sand
        (134, 96, 67),   // 5 dirt / path / mud
        (143, 119, 72),  // 6 wood
        (240, 244, 246), // 7 snow
        (170, 200, 235), // 8 ice
        (214, 90, 30),   // 9 lava
        (150, 150, 150), // 10 gravel / clay
        (190, 110, 60),  // 11 terracotta
        (92, 72, 50),    // 12 dark wood / podzol
        (229, 229, 51),  // 13 (unused)
        (80, 120, 52),   // 14 (unused)
    ];

    private static byte Classify(string name)
    {
        var n = name.AsSpan(name.IndexOf(':') + 1);
        if (n.Contains("water", StringComparison.Ordinal) || n.SequenceEqual("seagrass") || n.SequenceEqual("kelp") || n.SequenceEqual("kelp_plant")) return Water;
        if (n.Contains("lava", StringComparison.Ordinal)) return 9;
        if (n.Contains("leaves", StringComparison.Ordinal) || n.Contains("leaf_litter", StringComparison.Ordinal) || n.Contains("vine", StringComparison.Ordinal) || n.Contains("bush", StringComparison.Ordinal)) return 2;
        if (n.Contains("snow", StringComparison.Ordinal) || n.Contains("powder", StringComparison.Ordinal)) return 7;
        if (n.Contains("ice", StringComparison.Ordinal)) return 8;
        if (n.Contains("sand", StringComparison.Ordinal) && !n.Contains("stone", StringComparison.Ordinal)) return 4;
        if (n.Contains("grass_block", StringComparison.Ordinal) || n.SequenceEqual("moss_block")) return 0;
        if (n.Contains("dirt", StringComparison.Ordinal) || n.Contains("path", StringComparison.Ordinal) || n.Contains("mud", StringComparison.Ordinal) || n.Contains("farmland", StringComparison.Ordinal)) return 5;
        if (n.Contains("podzol", StringComparison.Ordinal) || n.Contains("dark_oak", StringComparison.Ordinal) || n.Contains("spruce", StringComparison.Ordinal)) return 12;
        if (n.Contains("log", StringComparison.Ordinal) || n.Contains("planks", StringComparison.Ordinal) || n.Contains("wood", StringComparison.Ordinal)) return 6;
        if (n.Contains("gravel", StringComparison.Ordinal) || n.Contains("clay", StringComparison.Ordinal) || n.Contains("andesite", StringComparison.Ordinal)) return 10;
        if (n.Contains("terracotta", StringComparison.Ordinal) || n.Contains("red_sand", StringComparison.Ordinal)) return 11;
        if (n.Contains("grass", StringComparison.Ordinal) || n.Contains("fern", StringComparison.Ordinal) || n.Contains("flower", StringComparison.Ordinal) || n.Contains("tulip", StringComparison.Ordinal) || n.Contains("dandelion", StringComparison.Ordinal) || n.Contains("poppy", StringComparison.Ordinal)
            || n.Contains("bluet", StringComparison.Ordinal) || n.Contains("orchid", StringComparison.Ordinal) || n.Contains("daisy", StringComparison.Ordinal) || n.Contains("allium", StringComparison.Ordinal)
            || n.Contains("cornflower", StringComparison.Ordinal) || n.Contains("lily", StringComparison.Ordinal) || n.Contains("rose", StringComparison.Ordinal) || n.Contains("lilac", StringComparison.Ordinal)
            || n.Contains("peony", StringComparison.Ordinal) || n.Contains("sugar_cane", StringComparison.Ordinal) || n.Contains("pumpkin", StringComparison.Ordinal) || n.Contains("melon", StringComparison.Ordinal)) return 0;
        return 3;
    }

    // ---------------- chunk reading (NBT) ----------------

    /// <summary>Surface height and colour class per column of one chunk, from Heightmaps + block palettes.</summary>
    private static (short[] H, byte[] C)? ChunkColumns(byte[] nbt)
    {
        var root = MapNbt.Read(nbt) as Dictionary<string, object?>;
        if (root == null) return null;
        if ((root.GetValueOrDefault("Status") ?? root.GetValueOrDefault("status")) is string st && !st.EndsWith("full")) return null;
        var hm = (root.GetValueOrDefault("Heightmaps") as Dictionary<string, object?>)?.GetValueOrDefault("WORLD_SURFACE") as long[];
        var sections = root.GetValueOrDefault("sections") as List<object?>;
        if (hm == null || sections == null) return null;
        // Heightmaps count from the bottom of the world: the lowest section that holds blocks
        // (there are extra light-only sections above and below).
        var minY = sections.OfType<Dictionary<string, object?>>().Where(s => s.ContainsKey("block_states"))
            .Select(s => Convert.ToInt32(s.GetValueOrDefault("Y") ?? 0)).DefaultIfEmpty(-4).Min() * 16;
        var byY = new Dictionary<int, (List<object?> Pal, long[]? Data)>();
        foreach (var s in sections.OfType<Dictionary<string, object?>>())
        {
            if (s.GetValueOrDefault("block_states") is not Dictionary<string, object?> bs || bs.GetValueOrDefault("palette") is not List<object?> pal) continue;
            byY[Convert.ToInt32(s["Y"])] = (pal, bs.GetValueOrDefault("data") as long[]);
        }
        var heights = Unpack(hm, 256, 9);
        var H = new short[256]; var C = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var y = minY + heights[i] - 1;
            byte cls = 3;
            // Walk down past air (WORLD_SURFACE counts any non-air block, so this is usually 0-1 steps).
            for (var k = 0; k < 4; k++, y--)
            {
                var name = BlockAt(byY, i & 15, y, i >> 4);
                if (name == null || name.EndsWith(":air") || name.EndsWith("_air")) continue;
                cls = Classify(name); break;
            }
            H[i] = (short)y; C[i] = cls;
        }
        return (H, C);
    }

    private static string? BlockAt(Dictionary<int, (List<object?> Pal, long[]? Data)> byY, int x, int y, int z)
    {
        if (!byY.TryGetValue(y >> 4, out var sec)) return null;
        var idx = 0;
        if (sec.Data != null && sec.Pal.Count > 1)
        {
            var bits = Math.Max(4, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(sec.Pal.Count - 1)));
            var per = 64 / bits;
            var n = ((y & 15) * 16 + z) * 16 + x;
            var word = sec.Data[n / per];
            idx = (int)((ulong)word >> (n % per * bits) & ((1UL << bits) - 1));
        }
        // Older worlds: {Name, Properties}; Minecraft 26.x: a plain "minecraft:stone", or {id, properties} when the block has properties.
        return sec.Pal.ElementAtOrDefault(idx) switch
        {
            string str => str,
            Dictionary<string, object?> c => (c.GetValueOrDefault("Name") ?? c.GetValueOrDefault("id") ?? c.GetValueOrDefault("")) as string,
            _ => null,
        };
    }

    private static int[] Unpack(long[] data, int count, int bits)
    {
        var per = 64 / bits; var mask = (1UL << bits) - 1; var r = new int[count];
        for (var i = 0; i < count && i / per < data.Length; i++) r[i] = (int)((ulong)data[i / per] >> (i % per * bits) & mask);
        return r;
    }

    // ---------------- players ----------------

    [GeneratedRegex(@"\[(-?[\d.]+)d, (-?[\d.]+)d, (-?[\d.]+)d\]")]
    private static partial Regex PosRx();

    public async Task<List<PlayerPos>> PlayersAsync(IEnumerable<string> online, CancellationToken ct = default)
    {
        var list = new List<PlayerPos>();
        if (!server.IsUp) return list;
        foreach (var name in online)
        {
            var pos = await rcon.TrySendAsync($"data get entity {name} Pos", ct);
            var m = pos == null ? null : PosRx().Match(pos);
            if (m is not { Success: true }) continue;
            var dim = await rcon.TrySendAsync($"data get entity {name} Dimension", ct) ?? "";
            var d = dim.Contains("nether") ? "nether" : dim.Contains("end") ? "end" : "overworld";
            list.Add(new PlayerPos(name, double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture), d));
        }
        return list;
    }

    // ---------------- PNG ----------------

    private static byte[] Png(int w, int h, byte[] rgb)
    {
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w); BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
        Chunk(ms, "IHDR", ihdr);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, true))
            for (var y = 0; y < h; y++) { z.WriteByte(0); z.Write(rgb, y * w * 3, w * 3); }
        Chunk(ms, "IDAT", raw.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(len, data.Length); s.Write(len);
        var t = Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        var crc = Crc(t, data);
        Span<byte> c = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(c, crc); s.Write(c);
    }
}

public partial class MapService
{
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] a, byte[] b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}

/// <summary>Minimal NBT reader (big-endian, uncompressed input): compounds become dictionaries, lists become lists.</summary>
public static class MapNbt
{
    public static object? Read(byte[] d)
    {
        var p = 0;
        var type = d[p++];
        if (type != 10) return null;
        var nameLen = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)); p += 2 + nameLen;
        return Payload(d, ref p, 10);
    }

    private static object? Payload(byte[] d, ref int p, byte type)
    {
        switch (type)
        {
            case 1: return (sbyte)d[p++];
            case 2: { var v = BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(p)); p += 2; return v; }
            case 3: { var v = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); p += 4; return v; }
            case 4: { var v = BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(p)); p += 8; return v; }
            case 5: { var v = BinaryPrimitives.ReadSingleBigEndian(d.AsSpan(p)); p += 4; return v; }
            case 6: { var v = BinaryPrimitives.ReadDoubleBigEndian(d.AsSpan(p)); p += 8; return v; }
            case 7: { var n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); p += 4; var v = d.AsSpan(p, n).ToArray(); p += n; return v; }
            case 8: { var n = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)); p += 2; var v = Encoding.UTF8.GetString(d, p, n); p += n; return v; }
            case 9:
            {
                var et = d[p++]; var n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); p += 4;
                var list = new List<object?>(Math.Max(0, n));
                for (var i = 0; i < n; i++) list.Add(Payload(d, ref p, et));
                return list;
            }
            case 10:
            {
                var c = new Dictionary<string, object?>();
                while (true)
                {
                    var t = d[p++]; if (t == 0) break;
                    var nl = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)); p += 2;
                    var name = Encoding.UTF8.GetString(d, p, nl); p += nl;
                    c[name] = Payload(d, ref p, t);
                }
                return c;
            }
            case 11: { var n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); p += 4; var v = new int[n]; for (var i = 0; i < n; i++, p += 4) v[i] = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); return v; }
            case 12: { var n = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(p)); p += 4; var v = new long[n]; for (var i = 0; i < n; i++, p += 8) v[i] = BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(p)); return v; }
            default: throw new InvalidDataException($"NBT tag {type}");
        }
    }
}
