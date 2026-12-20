using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using McManager.Agent;
using McManager.Shared;
using Xunit;

namespace McManager.Tests;

public class WorldsTests
{
    [Theory]
    [InlineData("Summer SMP!", "Summer-SMP")]
    [InlineData("  ../../etc ", "etc")]
    [InlineData("valley_run-2", "valley_run-2")]
    [InlineData("!!!", "")]
    public void Slug_makes_safe_folder_names(string input, string expected) =>
        Assert.Equal(expected, WorldsService.Slug(input));

    [Fact]
    public void FlatJson_round_trips_and_validates()
    {
        var p = new FlatPreset
        {
            Biome = "minecraft:desert", Lakes = true,
            Layers = { new() { Block = "minecraft:bedrock", Height = 1 }, new() { Block = "minecraft:sand", Height = 3 } },
            Structures = { "minecraft:villages" },
        };
        var json = WorldsService.FlatJson(p);
        var back = WorldsService.ParseFlat(JsonNode.Parse(json));
        Assert.Equal("minecraft:desert", back.Biome);
        Assert.True(back.Lakes);
        Assert.Equal(2, back.Layers.Count);
        Assert.Equal(3, back.Layers[1].Height);
        Assert.Equal(new[] { "minecraft:villages" }, back.Structures);

        p.Layers[1].Height = 400;
        Assert.Throws<ArgumentException>(() => WorldsService.FlatJson(p));
        p.Layers[1] = new FlatLayer { Block = "minecraft:sand\"}", Height = 1 };
        Assert.Throws<ArgumentException>(() => WorldsService.FlatJson(p));
    }

    private static string MakeZip(params string[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), "mcm-test-" + Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var e in entries)
        {
            var entry = z.CreateEntry(e);
            using var s = entry.Open();
            s.WriteByte(1);
        }
        return path;
    }

    [Fact]
    public void ExtractWorld_finds_the_folder_with_level_dat()
    {
        var zip = MakeZip("My World/level.dat", "My World/region/r.0.0.mca", "readme.txt");
        var dest = Path.Combine(Path.GetTempPath(), "mcm-x-" + Guid.NewGuid().ToString("N"));
        try
        {
            var root = WorldsService.ExtractWorld(zip, dest);
            Assert.Equal("My World", Path.GetFileName(root));
            Assert.True(File.Exists(Path.Combine(root, "region", "r.0.0.mca")));
        }
        finally { File.Delete(zip); if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Fact]
    public void ExtractWorld_accepts_level_dat_at_the_top()
    {
        var zip = MakeZip("level.dat", "region/r.0.0.mca");
        var dest = Path.Combine(Path.GetTempPath(), "mcm-x-" + Guid.NewGuid().ToString("N"));
        try { Assert.Equal(Path.GetFullPath(dest), Path.GetFullPath(WorldsService.ExtractWorld(zip, dest))); }
        finally { File.Delete(zip); if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Theory]
    [InlineData(new[] { "w/levelname.txt", "w/level.dat", "w/db/000001.ldb" }, "Bedrock")]
    [InlineData(new[] { "w/region/r.0.0.mca" }, "no level.dat")]
    [InlineData(new[] { "w/level.dat", "../evil.sh" }, "unsafe")]
    public void ExtractWorld_rejects_bad_uploads(string[] entries, string message)
    {
        var zip = MakeZip(entries);
        var dest = Path.Combine(Path.GetTempPath(), "mcm-x-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ex = Assert.Throws<InvalidOperationException>(() => WorldsService.ExtractWorld(zip, dest));
            Assert.Contains(message, ex.Message);
        }
        finally { File.Delete(zip); if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Fact]
    public void GameRuleCatalog_has_unique_rules_in_known_categories()
    {
        Assert.Equal(GameRuleCatalog.All.Count, GameRuleCatalog.All.Select(r => r.Name).Distinct().Count());
        Assert.All(GameRuleCatalog.All, r => Assert.Contains(r.Category, GameRuleCatalog.Categories));
        Assert.Equal("false", GameRuleCatalog.Find("keep_inventory")?.Default);
    }

    [Fact]
    public void LevelSummary_reads_26x_and_old_layouts()
    {
        var modern = new System.Collections.Generic.Dictionary<string, object?>
        {
            ["Data"] = new System.Collections.Generic.Dictionary<string, object?>
            {
                ["difficulty_settings"] = new System.Collections.Generic.Dictionary<string, object?> { ["difficulty"] = "hard", ["hardcore"] = (sbyte)1 },
                ["GameType"] = 0,
                ["DataVersion"] = 5023,
                ["Version"] = new System.Collections.Generic.Dictionary<string, object?> { ["Name"] = "26.3" },
                ["spawn"] = new System.Collections.Generic.Dictionary<string, object?> { ["pos"] = new[] { 112, 67, -48 } },
            },
        };
        var s = LevelSummary.From(modern);
        Assert.Equal("hard", s.Difficulty);
        Assert.True(s.Hardcore);
        Assert.Equal("survival", s.GameMode);
        Assert.Equal(5023, s.DataVersion);
        Assert.Equal((112, 67, -48), s.Spawn);

        var old = new System.Collections.Generic.Dictionary<string, object?>
        {
            ["Data"] = new System.Collections.Generic.Dictionary<string, object?>
            {
                ["Difficulty"] = (sbyte)1, ["hardcore"] = (sbyte)0, ["GameType"] = 1,
                ["WorldGenSettings"] = new System.Collections.Generic.Dictionary<string, object?> { ["seed"] = 42L },
                ["SpawnX"] = 1, ["SpawnY"] = 2, ["SpawnZ"] = 3,
            },
        };
        s = LevelSummary.From(old);
        Assert.Equal("easy", s.Difficulty);
        Assert.Equal("creative", s.GameMode);
        Assert.Equal("42", s.Seed);
        Assert.Equal((1, 2, 3), s.Spawn);
    }
}
