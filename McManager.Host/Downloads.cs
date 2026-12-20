using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace McManager.Host;

public record GameVersions(string Minecraft, int JavaMajor, string ServerJarUrl, string FabricLoader, string FabricInstaller);

/// <summary>Java (Eclipse Temurin), Minecraft and Fabric server, and mods from Modrinth.</summary>
public static class Downloads
{
    /// <summary>Latest Minecraft release that Fabric supports, with the Java version it needs.</summary>
    public static Task<GameVersions> Latest(CancellationToken ct) => For(null, ct);

    /// <summary>Minecraft releases Fabric supports, newest first.</summary>
    public static async Task<List<string>> Releases(CancellationToken ct)
    {
        var games = (await Net.Json("https://meta.fabricmc.net/v2/versions/game", ct)).AsArray();
        return games.Where(g => g!["stable"]!.GetValue<bool>()).Select(g => g!["version"]!.GetValue<string>()).ToList();
    }

    /// <summary>A given Minecraft release (or the latest one Fabric supports when null).</summary>
    public static async Task<GameVersions> For(string? want, CancellationToken ct)
    {
        var stable = await Releases(ct);
        var manifest = await Net.Json("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", ct);
        var release = manifest["latest"]!["release"]!.GetValue<string>();
        if (want != null && !stable.Contains(want)) throw new StepError($"Minecraft {want} can't run with Fabric");
        var mc = want ?? (stable.Contains(release) ? release : stable.First());
        var entry = manifest["versions"]!.AsArray().First(v => v!["id"]!.GetValue<string>() == mc)!;
        var ver = await Net.Json(entry["url"]!.GetValue<string>(), ct);
        var java = ver["javaVersion"]?["majorVersion"]?.GetValue<int>() ?? 21;
        var jar = ver["downloads"]!["server"]!["url"]!.GetValue<string>();
        var loader = (await Net.Json($"https://meta.fabricmc.net/v2/versions/loader/{mc}", ct)).AsArray()
            .Select(x => x!["loader"]!).First(l => l["stable"]!.GetValue<bool>())["version"]!.GetValue<string>();
        var installer = (await Net.Json("https://meta.fabricmc.net/v2/versions/installer", ct)).AsArray()
            .First(i => i!["stable"]!.GetValue<bool>())!["version"]!.GetValue<string>();
        return new GameVersions(mc, java, jar, loader, installer);
    }

    /// <summary>Path to a java executable for this major version, downloading Temurin JRE if needed.</summary>
    public static async Task<string> EnsureJava(int major, Action<double> progress, CancellationToken ct)
    {
        var dir = Path.Combine(Paths.Java, major.ToString());
        var found = FindJava(dir);
        if (found != null) { progress(1); return found; }
        var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "mac" : "linux";
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64";
        var url = $"https://api.adoptium.net/v3/binary/latest/{major}/ga/{os}/{arch}/jre/hotspot/normal/eclipse";
        var archive = Path.Combine(Paths.Java, $"temurin-{major}{(os == "windows" ? ".zip" : ".tar.gz")}");
        await Net.Download(url, archive, p => progress(p * 0.9), ct);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        if (archive.EndsWith(".zip")) ZipFile.ExtractToDirectory(archive, dir);
        else
        {
            await using var fs = File.OpenRead(archive);
            await using var gz = new GZipStream(fs, CompressionMode.Decompress);
            await TarFile.ExtractToDirectoryAsync(gz, dir, true, ct);
        }
        File.Delete(archive);
        progress(1);
        return FindJava(dir) ?? throw new FileNotFoundException("Java was downloaded but java could not be found in it");
    }

    static string? FindJava(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var name = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "java.exe" : "java";
        return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault(f => Path.GetFileName(Path.GetDirectoryName(f)) == "bin");
    }

    /// <summary>Fabric server launcher + the vanilla server jar it starts.</summary>
    public static async Task Fabric(string serverDir, GameVersions v, Action<double> progress, CancellationToken ct)
    {
        await Net.Download($"https://meta.fabricmc.net/v2/versions/loader/{v.Minecraft}/{v.FabricLoader}/{v.FabricInstaller}/server/jar",
            Path.Combine(serverDir, "fabric-server-launch.jar"), p => progress(p * 0.1), ct);
        await Net.Download(v.ServerJarUrl, Path.Combine(serverDir, "server.jar"), p => progress(0.1 + p * 0.9), ct);
    }

    /// <summary>Speed mods that don't change gameplay, plus Chunky for making the spawn area. Missing ones are skipped.</summary>
    public static readonly string[] SpeedMods = ["fabric-api", "lithium", "ferrite-core", "scalablelux", "chunky"];

    public static async Task<List<string>> Mods(string serverDir, string mc, IEnumerable<string> slugs, Action<double> progress, CancellationToken ct)
    {
        var dir = Paths.Dir(Path.Combine(serverDir, "mods"));
        var got = new List<string>();
        var list = slugs.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            try
            {
                var url = $"https://api.modrinth.com/v2/project/{list[i]}/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%22{Uri.EscapeDataString(mc)}%22%5D";
                var versions = (await Net.Json(url, ct)).AsArray();
                var file = versions.FirstOrDefault()?["files"]?.AsArray().FirstOrDefault(f => f!["primary"]?.GetValue<bool>() == true) ?? versions.FirstOrDefault()?["files"]?.AsArray().FirstOrDefault();
                if (file != null)
                {
                    await Net.Download(file["url"]!.GetValue<string>(), Path.Combine(dir, file["filename"]!.GetValue<string>()), null, ct);
                    got.Add(list[i]);
                }
            }
            catch (HttpRequestException) { /* skip this mod */ }
            progress((i + 1.0) / list.Count);
        }
        return got;
    }
}
