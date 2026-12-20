using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McManager.Host;

public record ImportRequest(string Path, string Name, string Icon, string OwnerName, bool SkipConnect = true);

/// <summary>What a folder holds, so the app can say what will come along before anything is copied.</summary>
public record ImportScan(string Kind, string? Minecraft, string Loader, string LevelName, int Mods, long SizeMb, string? Problem, List<string> Notes);

/// <summary>
/// "Bring in": a server folder (vanilla, Fabric, Paper, Forge...) or a single-player world becomes a McManager server.
/// The world, players, whitelist and settings come along; it always runs on Fabric for the same Minecraft version.
/// </summary>
public static class Import
{
    static readonly string[] SkipTop = ["logs", "crash-reports", "cache", "libraries", "versions", ".fabric", ".quilt", "plugins", "debug", "bluemap", "dynmap"];

    public static ImportScan Scan(string path)
    {
        var notes = new List<string>();
        if (!Directory.Exists(path)) return new("none", null, "", "", 0, 0, "That folder doesn't exist", notes);
        var isServer = File.Exists(System.IO.Path.Combine(path, "server.properties"));
        var level = isServer ? Prop(path, "level-name") ?? "world" : "";
        var worldDir = isServer ? System.IO.Path.Combine(path, level) : path;
        if (!File.Exists(System.IO.Path.Combine(worldDir, "level.dat")))
            return new("none", null, "", level, 0, 0, isServer ? $"This server has no world yet (no {level}/level.dat)" : "This folder isn't a Minecraft world or server (no level.dat or server.properties)", notes);
        var loader = !isServer ? "singleplayer"
            : File.Exists(System.IO.Path.Combine(path, "fabric-server-launch.jar")) || File.Exists(System.IO.Path.Combine(path, "fabric-server-launcher.properties")) ? "fabric"
            : File.Exists(System.IO.Path.Combine(path, "quilt-server-launch.jar")) ? "quilt"
            : Directory.Exists(System.IO.Path.Combine(path, "libraries", "net", "neoforged")) ? "neoforge"
            : Directory.Exists(System.IO.Path.Combine(path, "libraries", "net", "minecraftforge")) ? "forge"
            : File.Exists(System.IO.Path.Combine(path, "bukkit.yml")) || Directory.Exists(System.IO.Path.Combine(path, "plugins")) ? "paper"
            : "vanilla";
        var mc = WorldVersion(worldDir) ?? JarVersion(path);
        var mods = Directory.Exists(System.IO.Path.Combine(path, "mods")) && isServer ? Directory.GetFiles(System.IO.Path.Combine(path, "mods"), "*.jar").Length : 0;
        if (loader is "forge" or "neoforge" or "quilt" && mods > 0) notes.Add($"Its {mods} {Title(loader)} mods can't come along. You can add Fabric versions in Mods");
        if (loader == "paper") notes.Add("Plugins can't come along. The world, players and settings do");
        if (loader == "fabric" && mods > 0) notes.Add($"Its {mods} mods come along");
        if (loader == "singleplayer") notes.Add("Your character and inventory come along");
        long size = 0;
        try { size = new DirectoryInfo(isServer ? path : worldDir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / (1024 * 1024); } catch { }
        string? problem = mc == null ? "Couldn't tell which Minecraft version this world is from" : null;
        return new(isServer ? "server" : "world", mc, loader, level, mods, size, problem, notes);
    }

    static string Title(string l) => l switch { "neoforge" => "NeoForge", "forge" => "Forge", "quilt" => "Quilt", _ => l };

    static string? Prop(string dir, string key)
    {
        try
        {
            foreach (var l in File.ReadLines(System.IO.Path.Combine(dir, "server.properties")))
                if (l.StartsWith(key + "=")) { var v = l[(key.Length + 1)..].Trim(); return v.Length > 0 ? v : null; }
        }
        catch { }
        return null;
    }

    static string? WorldVersion(string worldDir)
    {
        try { return Nbt.ReadFile(System.IO.Path.Combine(worldDir, "level.dat")).root["Data"]?["Version"]?["Name"]?.Str; } catch { return null; }
    }

    static string? JarVersion(string dir)
    {
        try
        {
            using var z = ZipFile.OpenRead(System.IO.Path.Combine(dir, "server.jar"));
            var e = z.GetEntry("version.json");
            if (e == null) return null;
            using var s = e.Open();
            return JsonNode.Parse(s)?["id"]?.GetValue<string>();
        }
        catch { return null; }
    }

    public static Job Start(ImportRequest req)
    {
        var scan = Scan(req.Path);
        if (scan.Problem != null) throw new ArgumentException(scan.Problem);
        var check = SystemCheck.Run();
        var players = 10;
        if (scan.Kind == "server" && int.TryParse(Prop(req.Path, "max-players"), out var mp)) players = Math.Clamp(mp, 2, 100);
        var info = new ServerInfo
        {
            Name = req.Name.Trim(), Icon = req.Icon, MaxPlayers = players, OwnerName = req.OwnerName.Trim(),
            MemoryMb = Math.Max(2048, Math.Min(players > 12 ? 8192 : 6144, check.SuggestedMaxMemoryMb)),
            Port = SystemCheck.FindFreePort(),
        };
        var s = ServerManager.Create(info);
        var job = new Job
        {
            ServerId = s.Info.Id,
            Steps =
            [
                new() { Key = "check", Label = "Checking this PC" },
                new() { Key = "copy", Label = scan.Kind == "world" ? "Copying your world" : "Copying your server" },
                new() { Key = "java", Label = "Getting Java" },
                new() { Key = "minecraft", Label = $"Downloading Minecraft {scan.Minecraft}" },
                new() { Key = "world", Label = "Starting it up" },
                new() { Key = "connect", Label = "Opening it to friends" },
            ],
        };
        Jobs.Add(job);
        _ = Task.Run(() => Run(job, s, req, scan, check));
        return job;
    }

    static async Task Run(Job job, ServerProcess s, ImportRequest req, ImportScan scan, CheckResult check)
    {
        var ct = job.Cts.Token;
        var cur = "check";
        try
        {
            job.Set("check", "now");
            if (check.Blocker != null) throw new StepError(check.Blocker);
            if (check.DiskFreeMb < scan.SizeMb * 2 + 2048) throw new StepError($"Not enough free disk space: this needs about {(scan.SizeMb * 2 + 2048) / 1024 + 1} GB");
            job.Set("check", "done", $"{check.MemoryTotalMb / 1024} GB memory · {check.DiskFreeMb / 1024} GB free", 1);

            cur = "copy"; job.Set("copy", "now");
            var level = scan.Kind == "server" ? scan.LevelName : "world";
            if (scan.Kind == "world") await Copy(req.Path, System.IO.Path.Combine(s.Dir, "world"), _ => false, p => job.Prog("copy", p), ct);
            else
            {
                var keepMods = scan.Loader == "fabric";
                await Copy(req.Path, s.Dir, rel =>
                {
                    var top = rel.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)[0];
                    if (SkipTop.Contains(top, StringComparer.OrdinalIgnoreCase)) return true;
                    if (top.Equals("mods", StringComparison.OrdinalIgnoreCase)) return !keepMods;
                    if (!rel.Contains(System.IO.Path.DirectorySeparatorChar) && !rel.Contains('/') && (rel.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".bat") || rel.EndsWith(".sh") || rel.EndsWith(".cmd"))) return true;
                    return top.Equals("session.lock", StringComparison.OrdinalIgnoreCase) || rel.EndsWith("session.lock");
                }, p => job.Prog("copy", p), ct);
                // Paper keeps the Nether and the End in their own folders; vanilla keeps them inside the world.
                if (scan.Loader == "paper") MovePaperDimensions(s.Dir, level);
                if (level != "world") SetProp(s.Dir, "level-name", level);
                // McManager servers use a whitelist. If this one didn't, let in everyone who has played on it.
                if (Prop(s.Dir, "white-list") != "true") WhitelistPastPlayers(s.Dir);
            }
            var lockFile = System.IO.Path.Combine(s.Dir, level, "session.lock");
            if (File.Exists(lockFile)) File.Delete(lockFile);
            job.Set("copy", "done", $"{scan.SizeMb:N0} MB", 1);

            cur = "java"; job.Set("java", "now");
            var v = await Downloads.For(scan.Minecraft, ct);
            s.Info.Minecraft = v.Minecraft; s.Info.JavaMajor = v.JavaMajor;
            s.Info.JavaPath = await Downloads.EnsureJava(v.JavaMajor, p => job.Prog("java", p), ct);
            ServerManager.Save(s);
            job.Set("java", "done", $"Java {v.JavaMajor}", 1);

            cur = "minecraft"; job.Set("minecraft", "now");
            await Downloads.Fabric(s.Dir, v, p => job.Prog("minecraft", p * 0.7), ct);
            var have = Directory.Exists(System.IO.Path.Combine(s.Dir, "mods")) ? Directory.GetFiles(System.IO.Path.Combine(s.Dir, "mods"), "*.jar").Select(f => System.IO.Path.GetFileName(f).ToLowerInvariant()).ToList() : [];
            // Fabric API is what nearly every Fabric mod needs; add it (and the speed mods) unless the server has its own.
            var add = Downloads.SpeedMods.Where(m => m != "chunky" && !have.Any(h => h.StartsWith(m.Replace("-", "")) || h.StartsWith(m))).ToList();
            s.Info.Mods = await Downloads.Mods(s.Dir, v.Minecraft, add, p => job.Prog("minecraft", 0.7 + p * 0.3), ct);
            if (scan.Loader == "singleplayer") await MoveSinglePlayer(s.Dir, req.OwnerName, ct);
            ServerManager.WriteConfig(s, keepGameplay: scan.Kind == "server");
            if (scan.Kind == "world") ServerManager.SetProps(s, WorldRules(Path.Combine(s.Dir, "world")));
            ServerManager.Save(s);
            job.Set("minecraft", "done", $"Fabric {v.FabricLoader}", 1);

            cur = "world"; job.Set("world", "now", "Updating the world for this version if needed");
            s.Start();
            var done = await s.WaitFor(l => l.Contains("]: Done (") || l.Contains("[McManager] Server stopped"), TimeSpan.FromMinutes(20), ct);
            if (done == null || !done.Contains("Done (")) throw new StepError("Minecraft didn't start with this world. See the server log for details", Jobs.Tail(s));
            s.Send($"whitelist add {req.OwnerName}");
            s.Send($"op {req.OwnerName}");
            job.Set("world", "done", "Running", 1);

            cur = "connect"; job.Set("connect", "now");
            job.LanAddress = $"{Jobs.LanIp()}:{s.Info.Port}";
            if (req.SkipConnect) job.Set("connect", "skipped", "On this network only. You can get a public address in Settings");
            else await Jobs.Connect(job, s, ct);

            await s.Stop(TimeSpan.FromSeconds(90));
            s.Info.Ready = true; ServerManager.Save(s);
            Agents.Adopt(s, running: true);
            await Jobs.WaitRunning(s, ct);
            job.Address = s.Info.PublicAddress ?? job.LanAddress;
            job.State = "done";
        }
        catch (Exception e)
        {
            try { await s.Stop(TimeSpan.FromSeconds(30)); } catch { }
            job.State = "error";
            job.Error = e is StepError se ? se.Message : e is OperationCanceledException ? "Stopped" : $"{e.GetType().Name}: {e.Message}";
            job.Set(cur, "error", job.Error);
            Console.Error.WriteLine($"Import {job.Id} failed at {cur}: {e}");
        }
    }

    static async Task Copy(string from, string to, Func<string, bool> skip, Action<double> progress, CancellationToken ct)
    {
        var files = new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(f => (f, rel: System.IO.Path.GetRelativePath(from, f.FullName))).Where(x => !skip(x.rel)).ToList();
        var total = Math.Max(1, files.Sum(x => x.f.Length)); long done = 0;
        foreach (var (f, rel) in files)
        {
            ct.ThrowIfCancellationRequested();
            var dest = System.IO.Path.Combine(to, rel);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest)!);
            // A world still open in Minecraft can't be read on Windows; say so plainly.
            try
            {
                await using var src = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await using var dst = File.Create(dest);
                await src.CopyToAsync(dst, ct);
            }
            catch (IOException) when (rel.EndsWith("session.lock")) { continue; }
            catch (IOException e) { throw new StepError($"Couldn't copy {rel}. Close Minecraft (or the old server) and try again", e.Message); }
            done += f.Length; progress((double)done / total);
        }
    }

    static void MovePaperDimensions(string dir, string level)
    {
        foreach (var (suffix, dim) in new[] { ("_nether", "DIM-1"), ("_the_end", "DIM1") })
        {
            var src = System.IO.Path.Combine(dir, level + suffix, dim);
            var dst = System.IO.Path.Combine(dir, level, dim);
            if (Directory.Exists(src) && !Directory.Exists(dst)) Directory.Move(src, dst);
            var rest = System.IO.Path.Combine(dir, level + suffix);
            try { if (Directory.Exists(rest)) Directory.Delete(rest, true); } catch { }
        }
    }

    static void WhitelistPastPlayers(string dir)
    {
        try
        {
            var wlPath = System.IO.Path.Combine(dir, "whitelist.json");
            var wl = File.Exists(wlPath) ? JsonNode.Parse(File.ReadAllText(wlPath))?.AsArray() ?? [] : new JsonArray();
            var cache = System.IO.Path.Combine(dir, "usercache.json");
            if (!File.Exists(cache)) return;
            foreach (var p in JsonNode.Parse(File.ReadAllText(cache))?.AsArray() ?? [])
            {
                var uuid = p?["uuid"]?.GetValue<string>(); var name = p?["name"]?.GetValue<string>();
                if (uuid == null || name == null || wl.Any(w => w?["uuid"]?.GetValue<string>() == uuid)) continue;
                wl.Add(new JsonObject { ["uuid"] = uuid, ["name"] = name });
            }
            File.WriteAllText(wlPath, wl.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { Console.Error.WriteLine($"Import whitelist: {e.Message}"); }
    }

    /// <summary>In single player your character lives inside level.dat; on a server it is a file named after your account.</summary>
    static async Task MoveSinglePlayer(string dir, string owner, CancellationToken ct)
    {
        var level = System.IO.Path.Combine(dir, "world", "level.dat");
        var (name, root) = Nbt.ReadFile(level);
        var data = root["Data"];
        var player = data?["Player"];
        if (data?.Value is not Dictionary<string, Nbt> d || player == null) return; // newer versions already keep it in players/
        string id;
        try
        {
            var p = await Net.Json($"https://api.mojang.com/users/profiles/minecraft/{Uri.EscapeDataString(owner)}", ct);
            var raw = p["id"]!.GetValue<string>();
            id = $"{raw[..8]}-{raw[8..12]}-{raw[12..16]}-{raw[16..20]}-{raw[20..]}";
        }
        catch (Exception e) { Console.Error.WriteLine($"Import: no UUID for {owner}: {e.Message}"); return; }
        var newLayout = Directory.Exists(System.IO.Path.Combine(dir, "world", "players")) || Directory.Exists(System.IO.Path.Combine(dir, "world", "dimensions"));
        var pd = Paths.Dir(newLayout ? System.IO.Path.Combine(dir, "world", "players", "data") : System.IO.Path.Combine(dir, "world", "playerdata"));
        var file = System.IO.Path.Combine(pd, id + ".dat");
        if (!File.Exists(file)) Nbt.WriteFile(file, "", player);
        d.Remove("Player");
        Nbt.WriteFile(level, name, root);
    }

    /// <summary>A single-player world's own game mode, difficulty and hardcore setting, so the server plays the same.</summary>
    static Dictionary<string, string?> WorldRules(string worldDir)
    {
        var r = new Dictionary<string, string?>();
        try
        {
            var d = Nbt.ReadFile(Path.Combine(worldDir, "level.dat")).root["Data"];
            int? num(string k) => d?[k]?.Value switch { sbyte b => b, short x => x, int i => i, _ => null };
            r["gamemode"] = num("GameType") switch { 1 => "creative", 2 => "adventure", 0 => "survival", _ => null };
            r["difficulty"] = num("Difficulty") switch { 0 => "peaceful", 1 => "easy", 2 => "normal", 3 => "hard", _ => null };
            if (num("hardcore") == 1) { r["hardcore"] = "true"; r["difficulty"] = "hard"; }
        }
        catch (Exception e) { Console.Error.WriteLine($"Import: world settings: {e.Message}"); }
        return r;
    }

    static void SetProp(string dir, string key, string value)
    {
        var path = System.IO.Path.Combine(dir, "server.properties");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        var i = lines.FindIndex(l => l.StartsWith(key + "="));
        if (i >= 0) lines[i] = $"{key}={value}"; else lines.Add($"{key}={value}");
        File.WriteAllLines(path, lines);
    }
}
