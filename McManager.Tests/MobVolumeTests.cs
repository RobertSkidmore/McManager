using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using McManager.Agent;
using McManager.Shared;
using Xunit;

namespace McManager.Tests;

public class MobVolumeTests
{
    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), $"mcm-mobvolume-{Guid.NewGuid():N}");
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void MissingFilesMeanDefault25()
    {
        var dto = PackService.ReadMobVolume(TempDir(), installed: true, live: false);
        Assert.Equal(8, dto.Groups.Count);
        Assert.All(dto.Groups, g => Assert.Equal(25, g.Default));
        Assert.Equal(new[] { 0, 5, 10, 25, 50, 75, 85, 100 }, dto.Levels);
    }

    [Fact]
    public void WritingKeepsTheModsOtherSettingsAndCountsPlayers()
    {
        var dir = TempDir();
        File.WriteAllText(Path.Combine(dir, "config.json"),
            """{ "defaults": { "chickens": 25, "rain": 50 }, "javaPackUrl": "http://x:8080/mobvolume/", "packDir": "www/mobvolume" }""");
        File.WriteAllText(Path.Combine(dir, "players.json"),
            """{ "a": { "name": "A", "levels": { "chickens": 10 } }, "b": { "name": "B", "levels": { "chickens": 0, "rain": 100 } } }""");

        var changes = PackService.WriteMobVolumeDefaults(dir, new MobVolumeDefaultsRequest { Defaults = new() { ["chickens"] = 85, ["cows"] = 0 } }, new object());
        Assert.Equal(new[] { "Chickens 85%", "Cows off" }, changes);

        var text = File.ReadAllText(Path.Combine(dir, "config.json"));
        Assert.Contains("http://x:8080/mobvolume/", text);
        var dto = PackService.ReadMobVolume(dir, true, true);
        var g = dto.Groups.ToDictionary(x => x.Id);
        Assert.Equal(85, g["chickens"].Default);
        Assert.Equal(0, g["cows"].Default);
        Assert.Equal(50, g["rain"].Default);      // untouched
        Assert.Equal(25, g["pigs"].Default);      // filled in
        Assert.Equal(2, g["chickens"].PlayersChanged);
        Assert.Equal(1, g["rain"].PlayersChanged);
    }

    [Theory]
    [InlineData("chickens", 33)]
    [InlineData("ghasts", 50)]
    public void RejectsUnknownGroupsAndLevels(string id, int level)
    {
        Assert.Throws<ArgumentException>(() => PackService.WriteMobVolumeDefaults(TempDir(),
            new MobVolumeDefaultsRequest { Defaults = new Dictionary<string, int> { [id] = level } }, new object()));
    }
}
