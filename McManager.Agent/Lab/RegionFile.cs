using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace McManager.Agent.Lab;

/// <summary>
/// Reader for Minecraft's Anvil region files (r.X.Z.mca): a 4 KB table of chunk locations, a 4 KB
/// table of timestamps, then each chunk as [length][compression][data] in 4 KB sectors. Used to
/// count generated chunks (render-distance probe) and to check worlds for corruption.
/// </summary>
public static partial class RegionFile
{
    public const int Sector = 4096;

    [GeneratedRegex(@"^r\.(-?\d+)\.(-?\d+)\.mca$")]
    private static partial Regex NameRx();

    public static (int Rx, int Rz)? ParseName(string fileName)
    {
        var m = NameRx().Match(fileName);
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    /// <summary>Location table: for each of the 1024 chunks, (sector offset, sector count); 0,0 = not present.</summary>
    public static (int Offset, int Count)[] ReadLocations(Stream s)
    {
        var buf = new byte[Sector];
        s.Seek(0, SeekOrigin.Begin);
        s.ReadExactly(buf);
        var result = new (int, int)[1024];
        for (var i = 0; i < 1024; i++)
        {
            var v = BinaryPrimitives.ReadInt32BigEndian(buf.AsSpan(i * 4));
            result[i] = ((v >> 8) & 0xFFFFFF, v & 0xFF);
        }
        return result;
    }

    /// <summary>
    /// Reads and decompresses chunk <paramref name="index"/> (0..1023 = localX + localZ * 32).
    /// Returns the raw NBT bytes, or null with <paramref name="error"/> describing the damage.
    /// <paramref name="unsupported"/> is set for chunks stored in a format this reader can't check (LZ4/custom).
    /// </summary>
    public static byte[]? ReadChunk(FileStream fs, string regionPath, int index, (int Offset, int Count) loc,
        out string? error, out bool unsupported)
    {
        error = null;
        unsupported = false;
        var fileSectors = (int)(fs.Length / Sector);
        if (loc.Offset < 2) { error = "location table points into the file header"; return null; }
        if (loc.Count == 0) { error = "chunk has a location but zero size"; return null; }
        if (loc.Offset + loc.Count > fileSectors + 1) { error = $"chunk data is past the end of the file (sector {loc.Offset}+{loc.Count} of {fileSectors})"; return null; }

        var head = new byte[5];
        fs.Seek((long)loc.Offset * Sector, SeekOrigin.Begin);
        if (fs.Read(head, 0, 5) < 5) { error = "chunk header truncated"; return null; }
        var length = BinaryPrimitives.ReadInt32BigEndian(head);
        var type = head[4];
        var external = (type & 0x80) != 0;
        var compression = type & 0x7F;
        if (!external && (length < 1 || length > loc.Count * Sector - 4)) { error = $"chunk length {length} doesn't fit its {loc.Count} sector(s)"; return null; }

        byte[] payload;
        if (external)
        {
            var (rx, rz) = ParseName(Path.GetFileName(regionPath)) ?? (0, 0);
            var cx = rx * 32 + (index & 31);
            var cz = rz * 32 + (index >> 5);
            var mcc = Path.Combine(Path.GetDirectoryName(regionPath)!, $"c.{cx}.{cz}.mcc");
            if (!File.Exists(mcc)) { error = $"oversized chunk file {Path.GetFileName(mcc)} is missing"; return null; }
            payload = File.ReadAllBytes(mcc);
        }
        else
        {
            payload = new byte[length - 1];
            var read = 0;
            while (read < payload.Length)
            {
                var n = fs.Read(payload, read, payload.Length - read);
                if (n <= 0) { error = "chunk data truncated"; return null; }
                read += n;
            }
        }

        try
        {
            switch (compression)
            {
                case 1: return Inflate(new GZipStream(new MemoryStream(payload), CompressionMode.Decompress));
                case 2: return Inflate(new ZLibStream(new MemoryStream(payload), CompressionMode.Decompress));
                case 3: return payload;
                case 4: case 127: unsupported = true; return null;
                default: error = $"unknown compression type {compression}"; return null;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            error = "compressed data is corrupt (" + ex.Message.TrimEnd('.') + ")";
            return null;
        }
    }

    private static byte[] Inflate(Stream s)
    {
        using (s)
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    /// <summary>Status of one chunk ("minecraft:full", "minecraft:features", ...) or null if absent/unreadable.</summary>
    public sealed class StatusReader(string regionDir) : IDisposable
    {
        private readonly Dictionary<(int, int), (FileStream? Fs, (int, int)[]? Loc)> _open = new();

        public string? Status(int cx, int cz)
        {
            var key = (cx >> 5, cz >> 5);
            if (!_open.TryGetValue(key, out var entry))
            {
                var path = Path.Combine(regionDir, $"r.{key.Item1}.{key.Item2}.mca");
                FileStream? fs = null;
                (int, int)[]? loc = null;
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length >= 2 * Sector)
                    {
                        fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        loc = ReadLocations(fs);
                    }
                }
                catch { fs?.Dispose(); fs = null; }
                _open[key] = entry = (fs, loc);
            }
            if (entry.Fs == null || entry.Loc == null) return null;
            var idx = (cx & 31) + (cz & 31) * 32;
            if (entry.Loc[idx].Item1 == 0) return null;
            try
            {
                var data = ReadChunk(entry.Fs, entry.Fs.Name, idx, entry.Loc[idx], out _, out _);
                return data == null ? null : NbtProbe.Scan(data).Status;
            }
            catch { return null; }
        }

        public bool IsFull(int cx, int cz) => Status(cx, cz)?.EndsWith("full", StringComparison.Ordinal) == true;

        public void Dispose()
        {
            foreach (var (fs, _) in _open.Values) fs?.Dispose();
            _open.Clear();
        }
    }

    /// <summary>Number of chunks present in a region file (header only - fast).</summary>
    public static int CountChunks(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 2 * Sector) return 0;
            return ReadLocations(fs).Count(l => l.Offset != 0);
        }
        catch { return 0; }
    }
}

/// <summary>
/// Allocation-free NBT validator: walks the whole tag tree (so truncated or garbled data is caught)
/// and picks out the few top-level fields a chunk check needs.
/// </summary>
public static class NbtProbe
{
    public record struct Info(int? XPos, int? ZPos, string? Status, int? DataVersion, int[]? Position, bool LegacyLevel);

    public static Info Scan(ReadOnlySpan<byte> d)
    {
        var p = 0;
        if (d.Length < 3) throw new InvalidDataException("NBT data is empty");
        if (d[p++] != 10) throw new InvalidDataException("NBT root is not a compound");
        SkipString(d, ref p);
        var info = new Info();
        while (true)
        {
            var t = U8(d, ref p);
            if (t == 0) break;
            var name = ReadString(d, ref p);
            switch (name)
            {
                case "xPos" when t == 3: info.XPos = I32(d, ref p); break;
                case "zPos" when t == 3: info.ZPos = I32(d, ref p); break;
                case "DataVersion" when t == 3: info.DataVersion = I32(d, ref p); break;
                case "Status" when t == 8: info.Status = ReadString(d, ref p); break;
                case "Position" when t == 11:
                {
                    var n = I32(d, ref p);
                    if (n is < 0 or > 16) throw new InvalidDataException("bad Position array");
                    var arr = new int[n];
                    for (var i = 0; i < n; i++) arr[i] = I32(d, ref p);
                    info.Position = arr;
                    break;
                }
                default:
                    if (name == "Level" && t == 10) info.LegacyLevel = true;
                    Skip(d, ref p, t, 0);
                    break;
            }
        }
        return info;
    }

    private static byte U8(ReadOnlySpan<byte> d, ref int p)
    {
        if (p >= d.Length) throw new InvalidDataException("NBT data ends early");
        return d[p++];
    }

    private static int I32(ReadOnlySpan<byte> d, ref int p)
    {
        Need(d, p, 4);
        var v = BinaryPrimitives.ReadInt32BigEndian(d[p..]);
        p += 4;
        return v;
    }

    private static void Need(ReadOnlySpan<byte> d, int p, long n)
    {
        if (n < 0 || p + n > d.Length) throw new InvalidDataException("NBT data ends early");
    }

    private static void SkipString(ReadOnlySpan<byte> d, ref int p)
    {
        Need(d, p, 2);
        var len = BinaryPrimitives.ReadUInt16BigEndian(d[p..]);
        p += 2;
        Need(d, p, len);
        p += len;
    }

    private static string ReadString(ReadOnlySpan<byte> d, ref int p)
    {
        Need(d, p, 2);
        var len = BinaryPrimitives.ReadUInt16BigEndian(d[p..]);
        p += 2;
        Need(d, p, len);
        var s = Encoding.UTF8.GetString(d.Slice(p, len));
        p += len;
        return s;
    }

    private static void Skip(ReadOnlySpan<byte> d, ref int p, byte type, int depth)
    {
        if (depth > 512) throw new InvalidDataException("NBT nested too deeply");
        switch (type)
        {
            case 1: Need(d, p, 1); p += 1; break;
            case 2: Need(d, p, 2); p += 2; break;
            case 3: case 5: Need(d, p, 4); p += 4; break;
            case 4: case 6: Need(d, p, 8); p += 8; break;
            case 7: { var n = I32(d, ref p); Need(d, p, n); p += n; break; }
            case 8: SkipString(d, ref p); break;
            case 9:
            {
                var et = U8(d, ref p);
                var n = I32(d, ref p);
                if (n < 0) throw new InvalidDataException("negative NBT list length");
                if (n > 0 && et == 0) throw new InvalidDataException("NBT list of END tags");
                if (et > 12) throw new InvalidDataException($"unknown NBT tag {et}");
                for (var i = 0; i < n; i++) Skip(d, ref p, et, depth + 1);
                break;
            }
            case 10:
                while (true)
                {
                    var t = U8(d, ref p);
                    if (t == 0) break;
                    if (t > 12) throw new InvalidDataException($"unknown NBT tag {t}");
                    SkipString(d, ref p);
                    Skip(d, ref p, t, depth + 1);
                }
                break;
            case 11: { var n = I32(d, ref p); Need(d, p, (long)n * 4); p += n * 4; break; }
            case 12: { var n = I32(d, ref p); Need(d, p, (long)n * 8); p += n * 8; break; }
            default: throw new InvalidDataException($"unknown NBT tag {type}");
        }
    }
}
