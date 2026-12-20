using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace McManager.Host;

/// <summary>
/// Minimal reader and writer for Minecraft's NBT files (level.dat, playerdata). Enough to read a world's
/// version and to move a single-player character into a server world.
/// </summary>
public class Nbt
{
    public byte Type;
    public object? Value; // compound: Dictionary<string,Nbt>; list: NbtList; arrays: byte[]/int[]/long[]

    public class NbtList { public byte ElemType; public List<Nbt> Items = []; }

    public Nbt? this[string key] => Value is Dictionary<string, Nbt> d && d.TryGetValue(key, out var v) ? v : null;
    public string? Str => Value as string;
    public int? Int => Value is int i ? i : null;

    /// <summary>Reads a gzip'd NBT file; returns the root compound and its name.</summary>
    public static (string name, Nbt root) ReadFile(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        gz.CopyTo(ms);
        var r = new Reader(ms.ToArray());
        var t = r.U8();
        var name = r.Str();
        return (name, r.Payload(t));
    }

    public static void WriteFile(string path, string name, Nbt root)
    {
        using var ms = new MemoryStream();
        var w = new Writer(ms);
        w.U8(root.Type); w.Str(name); w.Payload(root);
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        ms.Position = 0; ms.CopyTo(gz);
    }

    class Reader(byte[] b)
    {
        int p;
        public byte U8() => b[p++];
        short I16() { var v = BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(p)); p += 2; return v; }
        int I32() { var v = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)); p += 4; return v; }
        long I64() { var v = BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(p)); p += 8; return v; }
        public string Str() { var n = (ushort)I16(); var s = Encoding.UTF8.GetString(b, p, n); p += n; return s; }

        public Nbt Payload(byte t)
        {
            object? v = t switch
            {
                1 => (sbyte)U8(),
                2 => I16(),
                3 => I32(),
                4 => I64(),
                5 => BitConverter.Int32BitsToSingle(I32()),
                6 => BitConverter.Int64BitsToDouble(I64()),
                7 => Bytes(),
                8 => Str(),
                9 => List(),
                10 => Compound(),
                11 => Ints(),
                12 => Longs(),
                _ => throw new InvalidDataException($"Unknown NBT tag {t}"),
            };
            return new Nbt { Type = t, Value = v };
        }

        byte[] Bytes() { var n = I32(); var a = b.AsSpan(p, n).ToArray(); p += n; return a; }
        int[] Ints() { var n = I32(); var a = new int[n]; for (var i = 0; i < n; i++) a[i] = I32(); return a; }
        long[] Longs() { var n = I32(); var a = new long[n]; for (var i = 0; i < n; i++) a[i] = I64(); return a; }
        NbtList List() { var l = new NbtList { ElemType = U8() }; var n = I32(); for (var i = 0; i < n; i++) l.Items.Add(Payload(l.ElemType)); return l; }
        Dictionary<string, Nbt> Compound()
        {
            var d = new Dictionary<string, Nbt>();
            while (true) { var t = U8(); if (t == 0) return d; var k = Str(); d[k] = Payload(t); }
        }
    }

    class Writer(Stream s)
    {
        public void U8(byte v) => s.WriteByte(v);
        void I16(short v) { Span<byte> x = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(x, v); s.Write(x); }
        void I32(int v) { Span<byte> x = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(x, v); s.Write(x); }
        void I64(long v) { Span<byte> x = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(x, v); s.Write(x); }
        public void Str(string v) { var b = Encoding.UTF8.GetBytes(v); I16((short)b.Length); s.Write(b); }

        public void Payload(Nbt n)
        {
            switch (n.Value)
            {
                case sbyte v: U8((byte)v); break;
                case short v: I16(v); break;
                case int v: I32(v); break;
                case long v: I64(v); break;
                case float v: I32(BitConverter.SingleToInt32Bits(v)); break;
                case double v: I64(BitConverter.DoubleToInt64Bits(v)); break;
                case byte[] v: I32(v.Length); s.Write(v); break;
                case string v: Str(v); break;
                case NbtList v: U8(v.ElemType); I32(v.Items.Count); foreach (var i in v.Items) Payload(i); break;
                case Dictionary<string, Nbt> v: foreach (var (k, c) in v) { U8(c.Type); Str(k); Payload(c); } U8(0); break;
                case int[] v: I32(v.Length); foreach (var i in v) I32(i); break;
                case long[] v: I32(v.Length); foreach (var i in v) I64(i); break;
                default: throw new InvalidDataException("Bad NBT value");
            }
        }
    }
}
