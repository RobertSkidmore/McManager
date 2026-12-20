using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace McManager.Shared;

/// <summary>
/// Minimal reader for Minecraft's (big-endian, usually gzipped) NBT format: enough to read player
/// .dat files (position, dimension, health, XP, game mode). Values become plain .NET objects:
/// compounds -> Dictionary&lt;string, object?&gt;, lists -> List&lt;object?&gt;, arrays -> arrays.
/// </summary>
public static class Nbt
{
    public static Dictionary<string, object?> ReadFile(string path)
    {
        var raw = File.ReadAllBytes(path);
        return Read(raw);
    }

    public static Dictionary<string, object?> Read(byte[] raw)
    {
        byte[] data = raw;
        if (raw.Length > 2 && raw[0] == 0x1f && raw[1] == 0x8b)
        {
            using var gz = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
            using var ms = new MemoryStream();
            gz.CopyTo(ms);
            data = ms.ToArray();
        }
        var r = new Reader(data);
        var type = r.U8();
        if (type != 10) throw new InvalidDataException("NBT root is not a compound");
        r.Str(); // root name (usually empty)
        return (Dictionary<string, object?>)r.Payload(10, 0)!;
    }

    private sealed class Reader(byte[] d)
    {
        private int _p;

        public byte U8() => d[_p++];
        private short I16() { var v = BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(_p)); _p += 2; return v; }
        private int I32() { var v = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(_p)); _p += 4; return v; }
        private long I64() { var v = BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(_p)); _p += 8; return v; }
        private float F32() { var v = BinaryPrimitives.ReadSingleBigEndian(d.AsSpan(_p)); _p += 4; return v; }
        private double F64() { var v = BinaryPrimitives.ReadDoubleBigEndian(d.AsSpan(_p)); _p += 8; return v; }

        public string Str()
        {
            var len = (ushort)I16();
            var s = Encoding.UTF8.GetString(d, _p, len); // Java "modified UTF-8"; fine for normal text
            _p += len;
            return s;
        }

        public object? Payload(byte type, int depth)
        {
            if (depth > 512) throw new InvalidDataException("NBT nested too deeply");
            switch (type)
            {
                case 0: return null;
                case 1: return (sbyte)U8();
                case 2: return I16();
                case 3: return I32();
                case 4: return I64();
                case 5: return F32();
                case 6: return F64();
                case 7: { var n = I32(); var a = new byte[n]; Array.Copy(d, _p, a, 0, n); _p += n; return a; }
                case 8: return Str();
                case 9:
                {
                    var et = U8();
                    var n = I32();
                    var list = new List<object?>(Math.Max(0, n));
                    for (var i = 0; i < n; i++) list.Add(Payload(et, depth + 1));
                    return list;
                }
                case 10:
                {
                    var dict = new Dictionary<string, object?>();
                    while (true)
                    {
                        var t = U8();
                        if (t == 0) break;
                        var name = Str();
                        dict[name] = Payload(t, depth + 1);
                    }
                    return dict;
                }
                case 11: { var n = I32(); var a = new int[n]; for (var i = 0; i < n; i++) a[i] = I32(); return a; }
                case 12: { var n = I32(); var a = new long[n]; for (var i = 0; i < n; i++) a[i] = I64(); return a; }
                default: throw new InvalidDataException($"Unknown NBT tag {type}");
            }
        }
    }

    public static double? AsDouble(object? o) => o switch
    {
        double v => v, float v => v, int v => v, long v => v, short v => v, sbyte v => v, _ => null,
    };

    public static int? AsInt(object? o) => o switch
    {
        int v => v, short v => v, sbyte v => v, long v => (int)v, _ => null,
    };

    public static long? AsLong(object? o) => o switch
    {
        long v => v, int v => v, short v => v, sbyte v => v, _ => null,
    };

    /// <summary>Walks nested compounds: Get(root, "Data", "Version", "Name").</summary>
    public static object? Get(Dictionary<string, object?>? root, params string[] path)
    {
        object? cur = root;
        foreach (var key in path)
        {
            if (cur is not Dictionary<string, object?> d || !d.TryGetValue(key, out cur)) return null;
        }
        return cur;
    }

    /// <summary>First value stored under <paramref name="key"/> anywhere in the tree (breadth-first), or null.
    /// Used for level.dat fields that moved between Minecraft versions.</summary>
    public static object? Find(Dictionary<string, object?>? root, string key, int maxDepth = 6)
    {
        if (root == null) return null;
        var level = new List<Dictionary<string, object?>> { root };
        for (var depth = 0; depth <= maxDepth && level.Count > 0; depth++)
        {
            var next = new List<Dictionary<string, object?>>();
            foreach (var d in level)
            {
                if (d.TryGetValue(key, out var v)) return v;
                foreach (var child in d.Values)
                    if (child is Dictionary<string, object?> c) next.Add(c);
            }
            level = next;
        }
        return null;
    }
}
