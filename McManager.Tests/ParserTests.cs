using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using McManager.Agent;
using McManager.Shared;
using Xunit;

namespace McManager.Tests;

public static class TestPaths
{
    public static string NewPath(string extension) =>
        Path.Combine(Path.GetTempPath(), "mcmanager-test-" + Guid.NewGuid().ToString("N") + extension);
}

public class PropertiesFileTests
{
    [Fact]
    public void Parse_ReadsKeysValuesAndColonSeparator()
    {
        var props = PropertiesFile.Parse("server.properties", "motd=Hello\nmax-players=20\nurl:http://example.com");

        Assert.Equal("Hello", props.Get("motd"));
        Assert.Equal("20", props.Get("max-players"));
        Assert.Equal("http://example.com", props.Get("url"));
    }

    [Fact]
    public void Comments_ArePreservedAndNotTreatedAsKeys()
    {
        var props = PropertiesFile.Parse("p", "# header\n! bang\nmotd=x");

        Assert.Equal(1, props.ToDictionary().Count);
        Assert.Null(props.Get("# header"));
        Assert.Contains("# header", props.Raw);
        Assert.Contains("! bang", props.Raw);
    }

    [Fact]
    public void Get_UnescapesColonInValue()
    {
        var props = PropertiesFile.Parse("p", "level-type=minecraft\\:normal");

        Assert.Equal("minecraft:normal", props.Get("level-type"));
    }

    [Theory]
    [InlineData("k=a\\=b", "a=b")]
    [InlineData("k=a\\\\b", "a\\b")]
    [InlineData("k=\\u0041", "A")]
    public void Parse_UnescapesValues(string line, string expected)
    {
        var props = PropertiesFile.Parse("p", line);

        Assert.Equal(expected, props.Get("k"));
    }

    [Fact]
    public void Get_MissingKey_ReturnsNull()
    {
        var props = PropertiesFile.Parse("p", "a=1");

        Assert.Null(props.Get("nope"));
    }

    [Fact]
    public void Set_ExistingKey_ReplacesInPlaceAndKeepsComments()
    {
        var props = PropertiesFile.Parse("p", "a=1\n#c\nb=2");

        props.Set("a", "9");

        Assert.Equal("a=9\n#c\nb=2", props.Raw);
    }

    [Fact]
    public void Set_NewKey_AppendsBeforeTrailingEmptyLines()
    {
        var exact = PropertiesFile.Parse("p", "a=1");
        exact.Set("b", "2");
        Assert.Equal("a=1\nb=2", exact.Raw);

        var trailing = PropertiesFile.Parse("p", "a=1\n\n");
        trailing.Set("b", "2");
        Assert.Equal("2", trailing.Get("b"));
        Assert.Contains("a=1\nb=2", trailing.Raw);
    }

    [Fact]
    public void Set_EscapesColonEqualsAndBackslash()
    {
        var props = PropertiesFile.Parse("p", "a=1");

        props.Set("motd", "a:b");
        props.Set("k", "a=b\\c");

        Assert.Contains("motd=a\\:b", props.Raw);
        Assert.Contains("k=a\\=b\\\\c", props.Raw);
        Assert.Equal("a:b", props.Get("motd"));
        Assert.Equal("a=b\\c", props.Get("k"));
    }

    [Fact]
    public void ToDictionary_ContainsOnlyProperties()
    {
        var dict = PropertiesFile.Parse("p", "# c\na=1\nb:two").ToDictionary();

        Assert.Equal(2, dict.Count);
        Assert.Equal("1", dict["a"]);
        Assert.Equal("two", dict["b"]);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsValues()
    {
        var path = TestPaths.NewPath(".properties");
        try
        {
            var props = PropertiesFile.Parse(path, "# keep\nmotd=old");
            props.Set("motd", "new:value");
            props.Save();

            var loaded = PropertiesFile.Load(path);

            Assert.Equal("new:value", loaded.Get("motd"));
            Assert.Contains("# keep", loaded.Raw);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

public class WorldServiceTests
{
    [Fact]
    public void ParseCount_ReadsCountFromOutput()
    {
        Assert.Equal<int?>(12, WorldService.ParseCount("Test passed, count: 12"));
    }

    [Fact]
    public void ParseCount_FailedTest_ReturnsZero()
    {
        Assert.Equal<int?>(0, WorldService.ParseCount("Test failed"));
    }

    [Fact]
    public void ParseCount_PlainPass_ReturnsOne()
    {
        Assert.Equal<int?>(1, WorldService.ParseCount("Test passed"));
    }

    [Fact]
    public void ParseCount_UnknownOutput_ReturnsNull()
    {
        Assert.Null(WorldService.ParseCount("something else"));
    }

    [Fact]
    public void ParseCount_NullOutput_ReturnsNull()
    {
        Assert.Null(WorldService.ParseCount(null));
    }

    [Fact]
    public void ParseRuleNames_ExtractsDistinctSortedNamesWithoutNamespace()
    {
        const string help = "/gamerule advance_weather [<value>]/gamerule minecraft:advance_weather [<value>]/gamerule spawn_monsters [<value>]/gamerule minecraft:spawn_monsters [<value>]";

        var names = WorldService.ParseRuleNames(help);

        Assert.Equal(new[] { "advance_weather", "spawn_monsters" }, names);
    }

    [Theory]
    [InlineData("Game rule keep_inventory is currently set to false", "false")]
    [InlineData("Game rule random_tick_speed is currently set to 3", "3")]
    [InlineData("Incorrect argument", null)]
    [InlineData(null, null)]
    public void ParseRuleValue_ExtractsValueOrNull(string? output, string? expected)
    {
        Assert.Equal<string?>(expected, WorldService.ParseRuleValue(output));
    }
}

public class NbtTests
{
    private sealed class NbtWriter
    {
        private readonly MemoryStream _stream = new();

        public NbtWriter WriteByte(byte value)
        {
            _stream.WriteByte(value);
            return this;
        }

        public NbtWriter WriteShort(short value)
        {
            Span<byte> buffer = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public NbtWriter WriteInt(int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public NbtWriter WriteLong(long value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public NbtWriter WriteFloat(float value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteSingleBigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public NbtWriter WriteDouble(double value)
        {
            Span<byte> buffer = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleBigEndian(buffer, value);
            _stream.Write(buffer);
            return this;
        }

        public NbtWriter WriteString(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteShort((short)bytes.Length);
            _stream.Write(bytes);
            return this;
        }

        public byte[] ToArray() => _stream.ToArray();
    }

    private static byte[] BuildSample()
    {
        var w = new NbtWriter();
        w.WriteByte(10).WriteString("");                                  // root compound
        w.WriteByte(9).WriteString("Pos").WriteByte(6).WriteInt(3)        // list of doubles
            .WriteDouble(1.5).WriteDouble(64.0).WriteDouble(-20.25);
        w.WriteByte(8).WriteString("Dimension").WriteString("minecraft:the_nether");
        w.WriteByte(5).WriteString("Health").WriteFloat(17.5f);
        w.WriteByte(3).WriteString("foodLevel").WriteInt(18);
        w.WriteByte(3).WriteString("XpLevel").WriteInt(7);
        w.WriteByte(3).WriteString("playerGameType").WriteInt(0);
        w.WriteByte(10).WriteString("Inner").WriteByte(2).WriteString("a").WriteShort(5).WriteByte(0);
        w.WriteByte(0);                                                   // TAG_End for root
        return w.ToArray();
    }

    private static void AssertSample(Dictionary<string, object?> root)
    {
        Assert.Equal(7, root.Count);

        var pos = Assert.IsType<List<object?>>(root["Pos"]);
        Assert.Equal(3, pos.Count);
        Assert.Equal(1.5, Nbt.AsDouble(pos[0]) ?? double.NaN);
        Assert.Equal(64.0, Nbt.AsDouble(pos[1]) ?? double.NaN);
        Assert.Equal(-20.25, Nbt.AsDouble(pos[2]) ?? double.NaN);

        Assert.Equal("minecraft:the_nether", Assert.IsType<string>(root["Dimension"]));
        Assert.Equal(17.5, Nbt.AsDouble(root["Health"]) ?? double.NaN, 4);
        Assert.Equal(18, Nbt.AsInt(root["foodLevel"]) ?? -1);
        Assert.Equal(7, Nbt.AsInt(root["XpLevel"]) ?? -1);
        Assert.Equal(0, Nbt.AsInt(root["playerGameType"]) ?? -1);

        var inner = Assert.IsType<Dictionary<string, object?>>(root["Inner"]);
        Assert.Equal((short)5, Assert.IsType<short>(inner["a"]));
    }

    [Fact]
    public void Read_SampleRootCompound_ParsesAllTags()
    {
        AssertSample(Nbt.Read(BuildSample()));
    }

    [Fact]
    public void Read_GzipCompressed_MatchesUncompressedResult()
    {
        var raw = BuildSample();
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                gz.Write(raw, 0, raw.Length);
            }
            compressed = ms.ToArray();
        }

        Assert.Equal((byte)0x1f, compressed[0]);
        Assert.Equal((byte)0x8b, compressed[1]);
        AssertSample(Nbt.Read(compressed));
    }

    [Fact]
    public void Read_RootNotCompound_ThrowsInvalidData()
    {
        var bytes = new byte[] { 3, 0, 0, 0, 0, 0, 1 };

        Assert.Throws<InvalidDataException>(() => Nbt.Read(bytes));
    }

    [Fact]
    public void Read_LongByteAndIntArrayTags_ReturnExpectedTypes()
    {
        var w = new NbtWriter();
        w.WriteByte(10).WriteString("");
        w.WriteByte(4).WriteString("Seed").WriteLong(123456789012L);
        w.WriteByte(1).WriteString("b").WriteByte(0xFD);
        w.WriteByte(11).WriteString("Arr").WriteInt(3).WriteInt(1).WriteInt(-2).WriteInt(3);
        w.WriteByte(0);

        var root = Nbt.Read(w.ToArray());

        Assert.Equal(123456789012L, Assert.IsType<long>(root["Seed"]));
        Assert.Equal((sbyte)-3, Assert.IsType<sbyte>(root["b"]));
        Assert.Equal(new[] { 1, -2, 3 }, Assert.IsType<int[]>(root["Arr"]));
    }

    [Fact]
    public void AsDoubleAndAsInt_Null_ReturnNull()
    {
        Assert.Null(Nbt.AsDouble(null));
        Assert.Null(Nbt.AsInt(null));
    }
}

public class FileServiceTests
{
    [Fact]
    public void LooksBinary_PlainText_ReturnsFalse()
    {
        Assert.False(FileService.LooksBinary(Encoding.UTF8.GetBytes("hello\nworld")));
    }

    [Fact]
    public void LooksBinary_ContainsNulByte_ReturnsTrue()
    {
        Assert.True(FileService.LooksBinary(new byte[] { 0x50, 0x4B, 0x00, 0x03 }));
    }

    [Fact]
    public void LooksBinary_Empty_ReturnsFalse()
    {
        Assert.False(FileService.LooksBinary(Array.Empty<byte>()));
    }
}

public class CrashReportTests
{
    private static readonly string SampleReport = string.Join("\n", new[]
    {
        "---- Minecraft Crash Report ----",
        "// Who set us up the TNT?",
        "",
        "Time: 2026-11-03",
        "Description: Exception in server tick loop",
        "",
        "java.lang.NullPointerException: Cannot invoke \"foo\"",
        "\tat bar.Baz.qux(Baz.java:1)",
        "",
        "A detailed walkthrough of the error...",
        "-- Suspected Mods --",
        "\tLithium (lithium)",
        "\tCarpet Mod (carpet)",
    });

    [Fact]
    public void Summarize_IncludesDescription()
    {
        var result = CrashReports.Summarize(SampleReport);

        Assert.Contains("Description: Exception in server tick loop", result);
    }

    [Fact]
    public void Summarize_IncludesExceptionClass()
    {
        var result = CrashReports.Summarize(SampleReport);

        Assert.Contains("java.lang.NullPointerException", result);
    }

    [Fact]
    public void Summarize_IncludesSuspectedMods()
    {
        var result = CrashReports.Summarize(SampleReport);

        Assert.Contains("Suspected:", result);
        Assert.Contains("Lithium (lithium)", result);
    }

    [Fact]
    public void Summarize_NoDescriptionAndNoSuspects_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, CrashReports.Summarize("Time: 2026-11-03\nnothing useful here"));
    }
}

public class StatusBuilderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    public void NextOccurrence_InvalidInput_ReturnsNull(string? input)
    {
        Assert.Null(StatusBuilder.NextOccurrence(input));
    }

    [Fact]
    public void NextOccurrence_FiveAm_IsNextFutureOccurrence()
    {
        var before = DateTimeOffset.Now;
        var next = StatusBuilder.NextOccurrence("05:00");
        var after = DateTimeOffset.Now;

        Assert.NotNull(next);
        Assert.True(next!.Value > before);
        Assert.True(next.Value <= after.AddDays(1).AddMinutes(1));
        Assert.Equal(5, next.Value.LocalDateTime.Hour);
        Assert.Equal(0, next.Value.LocalDateTime.Minute);
    }

    [Theory]
    [InlineData("23:30", 23, 30)]
    [InlineData("00:00", 0, 0)]
    [InlineData("12:15", 12, 15)]
    public void NextOccurrence_ReturnsLocalTimeMatchingInput(string hhmm, int hour, int minute)
    {
        var before = DateTimeOffset.Now;
        var next = StatusBuilder.NextOccurrence(hhmm);
        var after = DateTimeOffset.Now;

        Assert.NotNull(next);
        Assert.True(next!.Value > before);
        Assert.True(next.Value <= after.AddDays(1).AddMinutes(1));
        Assert.Equal(hour, next.Value.LocalDateTime.Hour);
        Assert.Equal(minute, next.Value.LocalDateTime.Minute);
    }
}

public class ModServiceTests
{
    private static void WriteJar(string path, string? installProperties)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        if (installProperties is not null)
        {
            var entry = zip.CreateEntry("install.properties");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(installProperties);
        }
        else
        {
            zip.CreateEntry("other.txt");
        }
    }

    [Fact]
    public void ReadInstallInfo_ReadsGameAndLoaderVersions()
    {
        var path = TestPaths.NewPath(".jar");
        try
        {
            WriteJar(path, "fabric-loader-version=0.20.1\ngame-version=26.3\n");

            var (mc, loader) = ModService.ReadInstallInfo(path);

            Assert.Equal("26.3", mc);
            Assert.Equal("0.20.1", loader);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ReadInstallInfo_JarWithoutInstallProperties_ReturnsUnknown()
    {
        var path = TestPaths.NewPath(".jar");
        try
        {
            WriteJar(path, null);

            var (mc, loader) = ModService.ReadInstallInfo(path);

            Assert.Equal("?", mc);
            Assert.Equal("?", loader);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ReadInstallInfo_MissingFile_ReturnsUnknown()
    {
        var path = TestPaths.NewPath(".jar");

        var (mc, loader) = ModService.ReadInstallInfo(path);

        Assert.Equal("?", mc);
        Assert.Equal("?", loader);
    }
}
