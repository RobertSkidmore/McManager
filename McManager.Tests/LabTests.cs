using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using McManager.Agent.Lab;
using McManager.Shared;
using Xunit;

namespace McManager.Tests;

public class LabTests
{
    // ------------------------------------------------------------------ NBT helpers

    /// <summary>Writes NBT tags big-endian into a buffer.</summary>
    private sealed class NbtBuilder
    {
        private readonly MemoryStream _ms = new();

        public NbtBuilder U8(byte v)
        {
            _ms.WriteByte(v);
            return this;
        }

        public NbtBuilder I16(short v)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(b, v);
            _ms.Write(b);
            return this;
        }

        public NbtBuilder I32(int v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, v);
            _ms.Write(b);
            return this;
        }

        public NbtBuilder Str(string v)
        {
            var bytes = Encoding.UTF8.GetBytes(v);
            I16((short)bytes.Length);
            _ms.Write(bytes);
            return this;
        }

        /// <summary>Tag header: type byte followed by the tag name.</summary>
        public NbtBuilder Named(byte type, string name) => U8(type).Str(name);

        public byte[] ToArray() => _ms.ToArray();
    }

    /// <summary>Root compound with xPos, zPos, Status, a nested compound and a list (both must be skipped), then DataVersion.</summary>
    private static byte[] SampleChunkNbt() => new NbtBuilder()
        .U8(10).Str("")                                     // root compound, empty name
        .Named(3, "xPos").I32(5)
        .Named(3, "zPos").I32(-3)
        .Named(8, "Status").Str("minecraft:full")
        .Named(10, "Nested").Named(3, "a").I32(1).U8(0)     // nested compound with one int, then END
        .Named(9, "Ints").U8(3).I32(3).I32(1).I32(2).I32(3) // list of three ints
        .Named(3, "DataVersion").I32(4000)
        .U8(0)                                              // END of root
        .ToArray();

    // ------------------------------------------------------------------ region helpers

    private static byte[] ZlibCompress(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    /// <summary>
    /// A 2-sector-header region file with one chunk at sector 2 (index 0 only). The chunk is
    /// [length = payload + 1][compression type][payload], padded to 4 KB.
    /// </summary>
    private static byte[] BuildRegionFile(byte compressionType, byte[] payload)
    {
        var chunk = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk.AsSpan(0), payload.Length + 1);
        chunk[4] = compressionType;
        payload.CopyTo(chunk, 5);

        var paddedLen = (chunk.Length + RegionFile.Sector - 1) / RegionFile.Sector * RegionFile.Sector;
        var file = new byte[2 * RegionFile.Sector + paddedLen];
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(0), (2 << 8) | 1); // offset sector 2, count 1
        chunk.CopyTo(file, 2 * RegionFile.Sector);
        return file;
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mcmanager-lab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ------------------------------------------------------------------ NbtProbe

    [Fact]
    public void NbtProbe_Scan_ReadsTopLevelFieldsAndSkipsNestedTags()
    {
        var info = NbtProbe.Scan(SampleChunkNbt());

        Assert.Equal<int?>(5, info.XPos);
        Assert.Equal<int?>(-3, info.ZPos);
        Assert.Equal("minecraft:full", info.Status);
        Assert.Equal<int?>(4000, info.DataVersion); // read after the skipped nested tags
        Assert.Null(info.Position);
        Assert.False(info.LegacyLevel);
    }

    [Fact]
    public void NbtProbe_Scan_TruncatedData_ThrowsInvalidData()
    {
        var bytes = SampleChunkNbt();
        var truncated = bytes[..^3]; // cut into the DataVersion value

        Assert.Throws<InvalidDataException>(() => { NbtProbe.Scan(truncated); });
    }

    [Fact]
    public void NbtProbe_Scan_RootNotCompound_ThrowsInvalidData()
    {
        var bytes = new byte[] { 3, 0, 0, 0, 0, 0, 1 };

        Assert.Throws<InvalidDataException>(() => { NbtProbe.Scan(bytes); });
    }

    [Fact]
    public void NbtProbe_Scan_UnknownTagType_ThrowsInvalidData()
    {
        var bytes = new NbtBuilder().U8(10).Str("").Named(13, "x").U8(0).ToArray();

        Assert.Throws<InvalidDataException>(() => { NbtProbe.Scan(bytes); });
    }

    [Fact]
    public void NbtProbe_Scan_EntitiesRoot_ReadsIntArrayPosition()
    {
        var bytes = new NbtBuilder()
            .U8(10).Str("")
            .Named(11, "Position").I32(2).I32(2).I32(-7) // int array [2, -7]
            .U8(0)
            .ToArray();

        var info = NbtProbe.Scan(bytes);

        Assert.Equal(new[] { 2, -7 }, info.Position);
        Assert.Null(info.Status);
    }

    // ------------------------------------------------------------------ RegionFile

    [Fact]
    public void RegionFile_ReadLocations_ReturnsOffsetAndCountForChunkZero()
    {
        var file = BuildRegionFile(2, ZlibCompress(SampleChunkNbt()));
        using var ms = new MemoryStream(file);

        var locs = RegionFile.ReadLocations(ms);

        Assert.Equal((2, 1), locs[0]);
    }

    [Fact]
    public void RegionFile_ReadLocations_OtherIndexesAreEmpty()
    {
        var file = BuildRegionFile(2, ZlibCompress(SampleChunkNbt()));
        using var ms = new MemoryStream(file);

        var locs = RegionFile.ReadLocations(ms);

        Assert.Equal(1024, locs.Length);
        for (var i = 1; i < locs.Length; i++)
            Assert.Equal((0, 0), locs[i]);
    }

    [Fact]
    public void RegionFile_ReadChunk_ReturnsDecompressedNbtThatProbeParses()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "r.0.0.mca");
            File.WriteAllBytes(path, BuildRegionFile(2, ZlibCompress(SampleChunkNbt())));
            var locs = RegionFile.ReadLocations(new MemoryStream(File.ReadAllBytes(path)));

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            var data = RegionFile.ReadChunk(fs, path, 0, locs[0], out var error, out var unsupported);

            Assert.Null(error);
            Assert.False(unsupported);
            Assert.NotNull(data);
            Assert.Equal("minecraft:full", NbtProbe.Scan(data!).Status);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RegionFile_ReadChunk_LocationPastEndOfFile_ReturnsNullWithError()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "r.0.0.mca");
            File.WriteAllBytes(path, BuildRegionFile(2, ZlibCompress(SampleChunkNbt())));

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            var data = RegionFile.ReadChunk(fs, path, 0, (5, 1), out var error, out var unsupported);

            Assert.Null(data);
            Assert.NotNull(error);
            Assert.False(unsupported);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RegionFile_ReadChunk_CompressionType4_SetsUnsupported()
    {
        var dir = NewTempDir();
        try
        {
            var path = Path.Combine(dir, "r.0.0.mca");
            File.WriteAllBytes(path, BuildRegionFile(4, ZlibCompress(SampleChunkNbt())));
            var locs = RegionFile.ReadLocations(new MemoryStream(File.ReadAllBytes(path)));

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
            var data = RegionFile.ReadChunk(fs, path, 0, locs[0], out _, out var unsupported);

            Assert.Null(data);
            Assert.True(unsupported);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RegionFile_ParseName_ValidNameWithNegativeX_ReturnsCoordinates()
    {
        Assert.Equal<(int Rx, int Rz)?>((-1, 2), RegionFile.ParseName("r.-1.2.mca"));
    }

    [Fact]
    public void RegionFile_ParseName_NonRegionName_ReturnsNull()
    {
        Assert.Null(RegionFile.ParseName("foo.mca"));
    }

    [Fact]
    public void RegionFile_StatusReader_Status_ReturnsFullForPresentChunk()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "r.0.0.mca"), BuildRegionFile(2, ZlibCompress(SampleChunkNbt())));

            using var reader = new RegionFile.StatusReader(dir);

            Assert.Equal("minecraft:full", reader.Status(0, 0));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RegionFile_StatusReader_IsFull_TrueForPresentChunkAndFalseForMissing()
    {
        var dir = NewTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "r.0.0.mca"), BuildRegionFile(2, ZlibCompress(SampleChunkNbt())));

            using var reader = new RegionFile.StatusReader(dir);

            Assert.True(reader.IsFull(0, 0));
            Assert.False(reader.IsFull(1, 0)); // same region file, but no chunk stored at index 1
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ------------------------------------------------------------------ Jfr

    [Theory]
    [InlineData("5.23 ms", 5.23)]
    [InlineData("1.5 s", 1500)]
    [InlineData("850 us", 0.85)]
    public void Jfr_Ms_ConvertsToMilliseconds(string text, double expected)
    {
        Assert.Equal(expected, Jfr.Ms(text) ?? double.NaN, 6);
    }

    [Fact]
    public void Jfr_Ms_Nanoseconds_ConvertsWithPrecision()
    {
        Assert.Equal(0.000012, Jfr.Ms("12 ns") ?? double.NaN, 9);
    }

    [Fact]
    public void Jfr_Ms_NotADuration_ReturnsNull()
    {
        Assert.Null(Jfr.Ms("N/A"));
    }

    [Theory]
    [InlineData("1.5 GB", 1536.0)]
    [InlineData("512.0 MB", 512.0)]
    [InlineData("2048 kB", 2.0)]
    public void Jfr_Mb_ConvertsToMegabytes(string text, double expected)
    {
        Assert.Equal(expected, Jfr.Mb(text) ?? double.NaN, 6);
    }

    [Fact]
    public void Jfr_Mb_Null_ReturnsNull()
    {
        Assert.Null(Jfr.Mb(null));
    }

    [Fact]
    public void Jfr_FrameName_StripsParametersAndLineNumber()
    {
        Assert.Equal("net.minecraft.Foo.bar", Jfr.FrameName("net.minecraft.Foo.bar(BlockPos) line: 12"));
    }

    [Fact]
    public void Jfr_Unquote_ReturnsQuotedThreadName()
    {
        Assert.Equal("Server thread", Jfr.Unquote("\"Server thread\" (javaThreadId = 38)"));
    }

    // ------------------------------------------------------------------ Sampler

    [Fact]
    public void Sampler_ParseTickQuery_ReadsAverageAndPercentiles()
    {
        const string output = "The game is running normallyTarget tick rate: 20.0 per second.\n" +
            "Average time per tick: 9.0ms (Target: 50.0ms)Percentiles: P50: 9.1ms P95: 10.7ms P99: 69.3ms. Sample: 100";

        var (avg, p95, p99) = Sampler.ParseTickQuery(output);

        Assert.Equal(9.0, avg ?? double.NaN, 6);
        Assert.Equal(10.7, p95 ?? double.NaN, 6);
        Assert.Equal(69.3, p99 ?? double.NaN, 6);
    }

    [Fact]
    public void Sampler_ParseTickQuery_NullInput_ReturnsAllNulls()
    {
        var (avg, p95, p99) = Sampler.ParseTickQuery(null);

        Assert.Null(avg);
        Assert.Null(p95);
        Assert.Null(p99);
    }

    [Fact]
    public void Sampler_Verdict_ComfortableLoad_IsGood()
    {
        var r = new CellResult { AvgMspt = 20, P95 = 30, ReadyPct = 100, HeapFloorMb = 1000, HeapMaxMb = 8000 };

        Assert.Equal("good", Sampler.Verdict(r, 30));
    }

    [Fact]
    public void Sampler_Verdict_NearLimit_IsWarn()
    {
        var r = new CellResult { AvgMspt = 40, P95 = 60, ReadyPct = 100, HeapFloorMb = 1000, HeapMaxMb = 8000 };

        Assert.Equal("warn", Sampler.Verdict(r, 30));
    }

    [Fact]
    public void Sampler_Verdict_LaggingTicks_IsBad()
    {
        var r = new CellResult { AvgMspt = 60, P95 = 30, ReadyPct = 100, HeapFloorMb = 1000, HeapMaxMb = 8000 };

        Assert.Equal("bad", Sampler.Verdict(r, 30));
    }

    [Fact]
    public void Sampler_Verdict_Crashed_IsBad()
    {
        var r = new CellResult { AvgMspt = 10, P95 = 10, ReadyPct = 100, Crashed = true };

        Assert.Equal("bad", Sampler.Verdict(r, 30));
    }

    [Fact]
    public void Sampler_Verdict_TerrainNotReady_IsBad()
    {
        var r = new CellResult { AvgMspt = 20, P95 = 30, ReadyPct = 50, HeapFloorMb = 1000, HeapMaxMb = 8000 };

        Assert.Equal("bad", Sampler.Verdict(r, 30));
    }

    [Fact]
    public void Sampler_Percentile_NinetiethOfOneToTen_IsTen()
    {
        Assert.Equal(10, Sampler.Percentile(Enumerable.Range(1, 10).Select(i => (double)i).ToList(), 0.9), 6);
    }

    [Fact]
    public void Sampler_Percentile_EmptyList_ReturnsZero()
    {
        Assert.Equal(0, Sampler.Percentile(new List<double>(), 0.9), 6);
    }

    // ------------------------------------------------------------------ BotFleet

    [Theory]
    [InlineData(0.0, 1.0, 0.0)]     // south (+Z)
    [InlineData(1.0, 0.0, -90.0)]   // east (+X)
    [InlineData(-1.0, 0.0, 90.0)]   // west (-X)
    public void BotFleet_YawFor_MapsDirectionToMinecraftYaw(double dx, double dz, double expected)
    {
        Assert.Equal(expected, BotFleet.YawFor(dx, dz), 6);
    }

    [Fact]
    public void BotFleet_ParsePos_ReadsEntityDataVector()
    {
        var pos = BotFleet.ParsePos("mcmlab0001 has the following entity data: [-656896.5d, 60.0d, 5.5d]");

        Assert.NotNull(pos);
        Assert.Equal(-656896.5, pos!.Value.X, 6);
        Assert.Equal(60.0, pos.Value.Y, 6);
        Assert.Equal(5.5, pos.Value.Z, 6);
    }

    [Fact]
    public void BotFleet_ParsePos_Garbage_ReturnsNull()
    {
        Assert.Null(BotFleet.ParsePos("Unknown or incomplete command"));
        Assert.Null(BotFleet.ParsePos(null));
    }

    // ------------------------------------------------------------------ Layout

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(20)]
    public void Layout_Ring_KeepsEveryHomeAtLeastSpacingApart(int n)
    {
        const double spacing = 1000;
        var homes = Layout.Ring(0, 0, n, spacing);

        Assert.Equal(n, homes.Count);
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
            {
                var d = Math.Sqrt(Math.Pow(homes[i].X - homes[j].X, 2) + Math.Pow(homes[i].Z - homes[j].Z, 2));
                Assert.True(d >= spacing - 0.01, $"homes {i} and {j} are only {d:0.0} apart");
            }
    }

    [Fact]
    public void Layout_Ring_SingleHomeWithoutMinRadius_IsAtCenter()
    {
        var homes = Layout.Ring(0, 0, 1, 1000, 0);

        var home = Assert.Single(homes);
        Assert.Equal(0, home.X, 6);
        Assert.Equal(0, home.Z, 6);
    }

    // ------------------------------------------------------------------ LabRun.ParseHeapMb

    [Theory]
    [InlineData("-Xmx16G", 16384.0)]
    [InlineData("-Xmx512M", 512.0)]
    [InlineData("-Xmx2048m", 2048.0)]
    public void LabRun_ParseHeapMb_ConvertsFlagToMegabytes(string maxFlag, double expected)
    {
        Assert.Equal(expected, LabRun.ParseHeapMb(new[] { "-Xms4G", maxFlag }, "-Xmx") ?? double.NaN, 6);
    }

    [Fact]
    public void LabRun_ParseHeapMb_MissingFlag_ReturnsNull()
    {
        Assert.Null(LabRun.ParseHeapMb(new[] { "-Xms4G" }, "-Xmx"));
    }

    // ------------------------------------------------------------------ PingResult

    [Fact]
    public void PingResult_OkToString_RoundTripsThroughParse()
    {
        var text = new PingResult { Ok = true, LatencyMs = 12, Version = "1.21" }.ToString();

        var parsed = PingResult.Parse(text);

        Assert.NotNull(parsed);
        Assert.True(parsed!.Ok);
        Assert.Equal(12, parsed.LatencyMs, 6);
        Assert.Equal("1.21", parsed.Version);
    }

    [Fact]
    public void PingResult_Parse_FailLine_CarriesError()
    {
        var parsed = PingResult.Parse("fail|connection refused");

        Assert.NotNull(parsed);
        Assert.False(parsed!.Ok);
        Assert.Equal("connection refused", parsed.Error);
    }

    [Fact]
    public void PingResult_Parse_Null_ReturnsNull()
    {
        Assert.Null(PingResult.Parse(null));
    }
}
