using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using McManager.Agent;
using Xunit;

namespace McManager.Tests;

public class PackTests
{
    private static string Zip(string mcmeta)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mcm-pack-{Guid.NewGuid():N}.zip");
        using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var w = new StreamWriter(z.CreateEntry("pack.mcmeta").Open())) w.Write(mcmeta);
        return path;
    }

    [Theory]
    [InlineData("{\"pack\":{\"description\":\"Simple text\"}}", "Simple text")]
    [InlineData("{\"pack\":{\"description\":[{\"text\":\"Armor Statues\",\"color\":\"gold\"},{\"text\":\"\\nvanillatweaks.net\"}]}}", "Armor Statues vanillatweaks.net")]
    [InlineData("{\"pack\":{\"description\":{\"text\":\"§aGreen\",\"extra\":[\" and more\"]}}}", "Green and more")]
    [InlineData("{\"pack\":{}}", null)]
    public void Reads_pack_descriptions(string mcmeta, string? expected)
    {
        var path = Zip(mcmeta);
        try { Assert.Equal(expected, PackService.ReadDescription(path, isFolder: false)); }
        finally { File.Delete(path); }
    }

    /// <summary>Talks to vanillatweaks.net; runs only with MCM_ONLINE_TESTS=1.</summary>
    [Fact]
    public async Task Downloads_a_Vanilla_Tweaks_pack()
    {
        if (Environment.GetEnvironmentVariable("MCM_ONLINE_TESTS") != "1") return;
        var (bytes, file) = await PackService.VtDownloadAsync("Decorative/Cosmetic", "armor statues", "26.3", CancellationToken.None);
        Assert.Matches(@"^armor statues v[\d.]+ \(MC 26\.3\)\.zip$", file);
        using var z = new ZipArchive(new MemoryStream(bytes));
        Assert.NotNull(z.GetEntry("pack.mcmeta"));
    }
}

public class ResourceMergeTests
{
    private static string Pack(params (string Path, string Text)[] files)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mcm-rp-{Guid.NewGuid():N}.zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (p, t) in files)
            using (var w = new StreamWriter(z.CreateEntry(p).Open())) w.Write(t);
        return path;
    }

    private static string Read(ZipArchive z, string p) { using var r = new StreamReader(z.GetEntry(p)!.Open()); return r.ReadToEnd(); }

    [Fact]
    public void Top_pack_wins_and_lists_are_merged()
    {
        var top = Pack(("pack.mcmeta", "{\"pack\":{\"pack_format\":64,\"description\":\"Top\"}}"),
            ("assets/minecraft/textures/block/stone.png", "TOP"),
            ("assets/minecraft/lang/en_us.json", "{\"a\":\"top-a\",\"c\":\"top-c\"}"),
            ("assets/minecraft/atlases/blocks.json", "{\"sources\":[{\"type\":\"directory\",\"source\":\"top\"}]}"));
        var bottom = Pack(("pack.mcmeta", "{\"pack\":{\"pack_format\":46,\"description\":\"Bottom\"}}"),
            ("assets/minecraft/textures/block/stone.png", "BOTTOM"),
            ("assets/minecraft/textures/block/dirt.png", "DIRT"),
            ("assets/minecraft/lang/en_us.json", "{\"a\":\"bottom-a\",\"b\":\"bottom-b\"}"),
            ("assets/minecraft/atlases/blocks.json", "{\"sources\":[{\"type\":\"directory\",\"source\":\"bottom\"}]}"));
        var dest = Path.Combine(Path.GetTempPath(), $"mcm-rp-out-{Guid.NewGuid():N}.zip");
        try
        {
            ResourceMerge.Combine(new[] { ("Top", top), ("Bottom", bottom) }, dest);
            using var z = ZipFile.OpenRead(dest);
            Assert.Equal("TOP", Read(z, "assets/minecraft/textures/block/stone.png"));
            Assert.Equal("DIRT", Read(z, "assets/minecraft/textures/block/dirt.png"));
            var lang = System.Text.Json.Nodes.JsonNode.Parse(Read(z, "assets/minecraft/lang/en_us.json"))!;
            Assert.Equal("top-a", (string?)lang["a"]);
            Assert.Equal("bottom-b", (string?)lang["b"]);
            Assert.Equal("top-c", (string?)lang["c"]);
            var atlas = Read(z, "assets/minecraft/atlases/blocks.json");
            Assert.Contains("top", atlas); Assert.Contains("bottom", atlas);
            var meta = System.Text.Json.Nodes.JsonNode.Parse(Read(z, "pack.mcmeta"))!;
            Assert.Equal(64, (int)meta["pack"]!["pack_format"]!);
            Assert.Equal("Server pack: Top, Bottom", (string?)meta["pack"]!["description"]);
        }
        finally { File.Delete(top); File.Delete(bottom); File.Delete(dest); }
    }
}
