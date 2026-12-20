using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McManager.Agent.Lab;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Several worlds side by side in the server folder; the one named by level-name runs.
/// <list type="bullet">
/// <item>Create: makes the folder and remembers the settings (server.properties values, game rules,
///   bonus chest) in mcmanager-world.json inside it. Minecraft generates the world on its first start.</item>
/// <item>Import: unpacks an uploaded .zip of a Java world and checks it (level.dat, version).</item>
/// <item>Switch: saves the current world's settings into its json, backs it up, stops the server,
///   points level-name (and the per-world settings) at the other world and starts again. If the
///   server doesn't come up, it switches back.</item>
/// </list>
/// Settings the Create screen offers that have no server.properties key are done on first start:
/// game rules via /gamerule, the bonus chest via /setblock with the vanilla loot table, and a
/// "Single biome" world via a tiny data pack that overrides the single_biome_surface preset.
/// </summary>
public partial class WorldsService : BackgroundService
{
    private readonly AgentConfig _cfg;
    private readonly ServerControl _server;
    private readonly ConsoleLog _console;
    private readonly RconClient _rcon;
    private readonly BackupService _backups;
    private readonly ActivityLog _activity;
    private readonly JobGate _gate;
    private readonly UpdateService _updates;
    private readonly FileService _files;
    private readonly SemaphoreSlim _pendingLock = new(1, 1);

    public const string MetaFile = "mcmanager-world.json";
    public const long MaxImportBytes = 64L * 1024 * 1024 * 1024;

    /// <summary>server.properties keys that belong to a world and travel with it when switching.</summary>
    public static readonly string[] WorldKeys =
    [
        "gamemode", "difficulty", "hardcore", "enable-command-block", "level-seed", "level-type",
        "generator-settings", "generate-structures", "initial-enabled-packs", "initial-disabled-packs",
    ];

    // Folders in the server directory that are never worlds.
    private static readonly HashSet<string> NotWorlds = new(StringComparer.OrdinalIgnoreCase)
        { "config", "mods", "libraries", "versions", "logs", "crash-reports", "staging", "tools", "www", "debug", ".fabric" };

    public string? Busy { get; private set; }
    public string? LastError { get; private set; }

    public WorldsService(AgentConfig cfg, ServerControl server, ConsoleLog console, RconClient rcon, BackupService backups,
        ActivityLog activity, JobGate gate, UpdateService updates, FileService files)
    {
        _cfg = cfg;
        _server = server;
        _console = console;
        _rcon = rcon;
        _backups = backups;
        _activity = activity;
        _gate = gate;
        _updates = updates;
        _files = files;
    }

    private string PropsPath => Path.Combine(_cfg.ServerDir, "server.properties");
    public string ActiveName => PropertiesFile.Load(PropsPath).Get("level-name") ?? "world";
    private bool Ready => _server.ActiveState == "active" && _console.DoneSinceStart;

    // ---------------------------------------------------------------- per-world metadata

    public class WorldMeta
    {
        public DateTimeOffset? CreatedAt { get; set; }
        public string? Origin { get; set; }
        public string? ImportedFrom { get; set; }
        public string? LevelType { get; set; }
        public Dictionary<string, string> Properties { get; set; } = new();
        public Dictionary<string, string> PendingGameRules { get; set; } = new();
        public bool PendingBonusChest { get; set; }
    }

    private static readonly JsonSerializerOptions MetaJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private string Dir(string name) => Path.Combine(_cfg.ServerDir, name);

    private WorldMeta? LoadMeta(string name)
    {
        var f = Path.Combine(Dir(name), MetaFile);
        try { return File.Exists(f) ? JsonSerializer.Deserialize<WorldMeta>(File.ReadAllText(f), MetaJson) : null; }
        catch (Exception ex) { Console.Error.WriteLine($"worlds: bad {f}: {ex.Message}"); return null; }
    }

    private void SaveMeta(string name, WorldMeta meta)
    {
        var f = Path.Combine(Dir(name), MetaFile);
        File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(meta, MetaJson));
        File.Move(f + ".tmp", f, overwrite: true);
    }

    // ---------------------------------------------------------------- names

    public static string Slug(string name) => WorldNames.Slug(name);

    private string CheckNewName(string name)
    {
        var slug = Slug(name);
        if (slug.Length == 0) throw new ArgumentException("Give the world a name (letters, numbers, - or _)");
        if (NotWorlds.Contains(slug) || slug.StartsWith('.')) throw new ArgumentException($"'{slug}' is reserved, pick another name");
        if (Directory.Exists(Dir(slug)) || File.Exists(Dir(slug))) throw new ArgumentException($"There's already something called '{slug}' in the server folder");
        return slug;
    }

    private string CheckExisting(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\') || name.Contains("..") || name.StartsWith('.') || NotWorlds.Contains(name))
            throw new ArgumentException("Bad world name");
        if (!IsWorldDir(Dir(name))) throw new FileNotFoundException($"No world called '{name}'");
        return name;
    }

    private static bool IsWorldDir(string dir) =>
        Directory.Exists(dir) && (File.Exists(Path.Combine(dir, "level.dat")) || File.Exists(Path.Combine(dir, MetaFile)));

    // ---------------------------------------------------------------- list

    private readonly Dictionary<string, (long size, DateTime at)> _sizes = new();

    private long SizeOf(string name, bool fresh)
    {
        lock (_sizes)
            if (!fresh && _sizes.TryGetValue(name, out var c) && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(2)) return c.size;
        long size = 0;
        try
        {
            foreach (var f in new DirectoryInfo(Dir(name)).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                size += f.Length;
        }
        catch { }
        lock (_sizes) _sizes[name] = (size, DateTime.UtcNow);
        return size;
    }

    public WorldsOverview Overview(bool fresh = false)
    {
        var active = ActiveName;
        var live = PropertiesFile.Load(PropsPath);
        var list = new List<WorldEntry>();
        if (Directory.Exists(_cfg.ServerDir))
            foreach (var d in new DirectoryInfo(_cfg.ServerDir).GetDirectories())
            {
                if (d.Name.StartsWith('.') || NotWorlds.Contains(d.Name) || !IsWorldDir(d.FullName)) continue;
                try { list.Add(Entry(d.Name, d.Name == active, live, fresh)); }
                catch (Exception ex) { Console.Error.WriteLine($"worlds: {d.Name}: {ex.Message}"); }
            }
        // The active world can be missing on disk before its first start; still show it.
        if (list.All(w => w.Name != active)) list.Add(new WorldEntry { Name = active, Active = true, GameMode = live.Get("gamemode"), Difficulty = live.Get("difficulty") });
        return new WorldsOverview
        {
            Active = active,
            Worlds = list.OrderByDescending(w => w.Active).ThenByDescending(w => w.LastPlayed ?? w.CreatedAt).ThenBy(w => w.Name).ToList(),
            Busy = Busy,
            LastError = LastError,
        };
    }

    private WorldEntry Entry(string name, bool active, PropertiesFile live, bool fresh)
    {
        var dir = Dir(name);
        var meta = LoadMeta(name);
        var e = new WorldEntry
        {
            Name = name, Active = active, Generated = File.Exists(Path.Combine(dir, "level.dat")),
            SizeBytes = SizeOf(name, fresh), CreatedAt = meta?.CreatedAt, Origin = meta?.Origin, ImportedFrom = meta?.ImportedFrom,
            PendingGameRules = meta?.PendingGameRules.Count ?? 0, PendingBonusChest = meta?.PendingBonusChest ?? false,
        };
        string? Prop(string key) => active ? live.Get(key) : meta?.Properties.GetValueOrDefault(key);

        if (e.Generated)
        {
            try
            {
                var s = LevelSummary.From(Nbt.ReadFile(Path.Combine(dir, "level.dat")));
                e.McVersion = s.McVersion;
                e.DataVersion = s.DataVersion;
                e.Difficulty = s.Difficulty;
                e.Hardcore = s.Hardcore;
                e.LastPlayed = s.LastPlayed;
                e.Seed = s.Seed;
                e.GameMode = s.GameMode;
                var wgs = Path.Combine(dir, "data", "minecraft", "world_gen_settings.dat");
                if (e.Seed == null && File.Exists(wgs)) e.Seed = LevelSummary.SeedFromWorldGenSettings(Nbt.ReadFile(wgs));
            }
            catch (Exception ex) { Console.Error.WriteLine($"worlds: level.dat of {name}: {ex.Message}"); }
        }
        // The server's settings win for what new players get and the difficulty it enforces.
        e.GameMode = Prop("gamemode") ?? e.GameMode;
        e.Difficulty = Prop("difficulty") ?? e.Difficulty;
        // A generated world's own level.dat decides hardcore; before generation, the settings it will be made with.
        if (!e.Generated) e.Hardcore = Prop("hardcore") == "true";
        if (e.Hardcore) e.GameMode = "hardcore";
        e.LevelType = meta?.LevelType ?? Prop("level-type");
        if (e.Seed == null && !e.Generated && Prop("level-seed") is { Length: > 0 } seed) e.Seed = seed;
        return e;
    }

    // ---------------------------------------------------------------- options from the server jar

    private WorldOptions? _options;
    private string? _optionsJar;

    private string? ServerJar()
    {
        var versions = Path.Combine(_cfg.ServerDir, "versions");
        if (!Directory.Exists(versions)) return null;
        return Directory.GetFiles(versions, "server-*.jar", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    public async Task<WorldOptions> OptionsAsync(CancellationToken ct)
    {
        var jar = ServerJar();
        if (jar != null && (_options == null || _optionsJar != jar))
        {
            _options = ReadJarOptions(jar);
            _optionsJar = jar;
        }
        var o = _options ?? new WorldOptions();
        var copy = JsonSerializer.Deserialize<WorldOptions>(JsonSerializer.Serialize(o, Json.Options), Json.Options)!;
        if (Ready)
        {
            var help = await _rcon.TrySendAsync("help gamerule", ct);
            if (help != null) copy.GameRules = WorldService.ParseRuleNames(help);
        }
        return copy;
    }

    [GeneratedRegex(@"^data/minecraft/datapacks/([a-z0-9_.\-]+)/pack\.mcmeta$")]
    private static partial Regex ExperimentRx();
    [GeneratedRegex(@"^data/minecraft/worldgen/(biome|structure_set|flat_level_generator_preset)/([a-z0-9_]+)\.json$")]
    private static partial Regex RegistryRx();

    public static WorldOptions ReadJarOptions(string jar)
    {
        var o = new WorldOptions();
        using var zip = ZipFile.OpenRead(jar);
        if (zip.GetEntry("version.json") is { } ve)
        {
            using var r = new StreamReader(ve.Open());
            var v = JsonNode.Parse(r.ReadToEnd());
            o.McVersion = v?["name"]?.GetValue<string>() ?? v?["id"]?.GetValue<string>() ?? "";
            o.DataVersion = v?["world_version"]?.GetValue<int>() ?? 0;
        }
        var presets = new Dictionary<string, FlatPreset>();
        foreach (var e in zip.Entries)
        {
            var m = ExperimentRx().Match(e.FullName);
            if (m.Success) { o.Experiments.Add(m.Groups[1].Value); continue; }
            m = RegistryRx().Match(e.FullName);
            if (!m.Success) continue;
            var id = "minecraft:" + m.Groups[2].Value;
            switch (m.Groups[1].Value)
            {
                case "biome": o.Biomes.Add(id); break;
                case "structure_set": o.StructureSets.Add(id); break;
                default:
                    try
                    {
                        using var r = new StreamReader(e.Open());
                        var p = ParseFlat(JsonNode.Parse(r.ReadToEnd())?["settings"]);
                        p.Id = id;
                        p.Name = Pretty(m.Groups[2].Value);
                        presets[id] = p;
                    }
                    catch { }
                    break;
            }
        }
        // Same order as the game's Superflat presets screen (the "visible" tag lists them in order).
        var order = new List<string>();
        if (zip.GetEntry("data/minecraft/tags/worldgen/flat_level_generator_preset/visible.json") is { } tag)
        {
            using var r = new StreamReader(tag.Open());
            order = JsonNode.Parse(r.ReadToEnd())?["values"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").ToList() ?? new();
        }
        o.FlatPresets = presets.Values.OrderBy(p => order.IndexOf(p.Id) is var i && i >= 0 ? i : 99).ThenBy(p => p.Name).ToList();
        o.Experiments.Sort();
        o.Biomes.Sort();
        o.StructureSets.Sort();
        return o;
    }

    private static string Pretty(string id) =>
        string.Join(' ', id.Split('_').Select(w => w.Length > 0 ? char.ToUpperInvariant(w[0]) + w[1..] : w)).Replace("Tunnelers Dream", "Tunnelers' Dream");

    public static FlatPreset ParseFlat(JsonNode? s)
    {
        var p = new FlatPreset
        {
            Biome = s?["biome"]?.GetValue<string>() ?? "minecraft:plains",
            Features = s?["features"]?.GetValue<bool>() ?? false,
            Lakes = s?["lakes"]?.GetValue<bool>() ?? false,
        };
        foreach (var l in s?["layers"]?.AsArray() ?? new JsonArray())
            p.Layers.Add(new FlatLayer { Block = l?["block"]?.GetValue<string>() ?? "minecraft:air", Height = l?["height"]?.GetValue<int>() ?? 1 });
        var so = s?["structure_overrides"];
        if (so is JsonArray arr) p.Structures = arr.Select(n => n?.GetValue<string>() ?? "").Where(n => n.Length > 0).ToList();
        else if (so is JsonValue v && v.TryGetValue<string>(out var one)) p.Structures = [one];
        return p;
    }

    [GeneratedRegex(@"^[a-z0-9_.\-]+:[a-z0-9_./\-]+$")]
    private static partial Regex IdRx();
    [GeneratedRegex(@"^[a-z0-9_]{1,64}$")]
    private static partial Regex RuleNameRx();
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,32}$")]
    private static partial Regex RuleValueRx();

    public static string FlatJson(FlatPreset p)
    {
        if (p.Layers.Count is 0 or > 64) throw new ArgumentException("A superflat world needs 1 to 64 layers");
        if (p.Layers.Any(l => !IdRx().IsMatch(l.Block) || l.Height is < 1 or > 384)) throw new ArgumentException("Each layer needs a block id (like minecraft:stone) and a height of 1-384");
        if (p.Layers.Sum(l => l.Height) > 384) throw new ArgumentException("Superflat layers can be at most 384 blocks tall in total");
        if (!IdRx().IsMatch(p.Biome)) throw new ArgumentException("Bad biome id");
        if (p.Structures.Any(s => !IdRx().IsMatch(s))) throw new ArgumentException("Bad structure id");
        var o = new JsonObject
        {
            ["biome"] = p.Biome, ["features"] = p.Features, ["lakes"] = p.Lakes,
            ["layers"] = new JsonArray(p.Layers.Select(l => (JsonNode)new JsonObject { ["block"] = l.Block, ["height"] = l.Height }).ToArray()),
            ["structure_overrides"] = new JsonArray(p.Structures.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray()),
        };
        return o.ToJsonString();
    }

    // ---------------------------------------------------------------- create

    private static readonly HashSet<string> LevelTypes = ["minecraft:normal", "minecraft:flat", "minecraft:large_biomes", "minecraft:amplified", "minecraft:single_biome_surface"];
    private static readonly HashSet<string> Modes = ["survival", "hardcore", "creative", "adventure", "spectator"];
    private static readonly HashSet<string> Difficulties = ["peaceful", "easy", "normal", "hard"];

    public async Task<WorldEntry> CreateAsync(WorldCreateRequest req, CancellationToken ct)
    {
        var name = CheckNewName(req.Name);
        var mode = req.GameMode.ToLowerInvariant();
        if (!Modes.Contains(mode)) throw new ArgumentException("Unknown game mode");
        var difficulty = req.Difficulty.ToLowerInvariant();
        if (!Difficulties.Contains(difficulty)) throw new ArgumentException("Unknown difficulty");
        if (!LevelTypes.Contains(req.LevelType)) throw new ArgumentException("Unknown world type");
        if (req.Seed.Length > 64 || req.Seed.Contains('\n')) throw new ArgumentException("The seed is too long");
        foreach (var (k, v) in req.GameRules)
            if (!RuleNameRx().IsMatch(k) || !RuleValueRx().IsMatch(v)) throw new ArgumentException($"Bad game rule {k}");

        var jar = ServerJar();
        var options = jar != null ? (_options ??= ReadJarOptions(jar)) : new WorldOptions();
        foreach (var x in req.Experiments)
            if (!options.Experiments.Contains(x)) throw new ArgumentException($"Unknown experiment '{x}'");

        var hardcore = mode == "hardcore";
        var props = new Dictionary<string, string>
        {
            ["gamemode"] = hardcore ? "survival" : mode,
            ["difficulty"] = hardcore ? "hard" : difficulty,
            ["hardcore"] = hardcore ? "true" : "false",
            ["enable-command-block"] = req.CommandBlocks ? "true" : "false",
            ["level-seed"] = req.Seed.Trim(),
            ["level-type"] = req.LevelType,
            ["generate-structures"] = req.GenerateStructures ? "true" : "false",
            ["generator-settings"] = req.LevelType == "minecraft:flat" ? FlatJson(req.Flat ?? throw new ArgumentException("Pick superflat layers")) : "{}",
        };
        // Keep packs other mods add (e.g. fabric-convention-tags-v2), swap the experiments.
        var packs = (PropertiesFile.Load(PropsPath).Get("initial-enabled-packs") ?? "vanilla").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !options.Experiments.Contains(p)).ToList();
        if (!packs.Contains("vanilla")) packs.Insert(0, "vanilla");
        packs.AddRange(req.Experiments);
        props["initial-enabled-packs"] = string.Join(",", packs);

        var dir = Dir(name);
        Directory.CreateDirectory(dir);
        try
        {
            if (req.LevelType == "minecraft:single_biome_surface")
            {
                var biome = req.Biome ?? "minecraft:plains";
                if (!IdRx().IsMatch(biome) || (options.Biomes.Count > 0 && !options.Biomes.Contains(biome))) throw new ArgumentException("Unknown biome");
                if (jar == null) throw new InvalidOperationException("Can't find the server jar to build the single-biome preset");
                WriteSingleBiomePack(jar, dir, biome);
            }
            SaveMeta(name, new WorldMeta
            {
                CreatedAt = DateTimeOffset.Now, Origin = "created", LevelType = req.LevelType, Properties = props,
                PendingGameRules = new Dictionary<string, string>(req.GameRules), PendingBonusChest = req.BonusChest,
            });
        }
        catch
        {
            await Shell.RemoveAsync(dir, CancellationToken.None);
            throw;
        }
        var what = req.LevelType.Replace("minecraft:", "").Replace('_', ' ');
        _activity.Add("world", "info", $"World '{name}' set up", $"{(hardcore ? "hardcore" : mode)}, {props["difficulty"]}, {what}" +
            (req.GameRules.Count > 0 ? $", {req.GameRules.Count} game rule(s)" : "") + (req.Experiments.Count > 0 ? $", experiments: {string.Join(", ", req.Experiments)}" : ""));
        return Entry(name, false, PropertiesFile.Load(PropsPath), fresh: true);
    }

    /// <summary>A world data pack overriding minecraft:single_biome_surface with the chosen biome. The server
    /// reads the world's datapacks folder before it builds the world preset (verified on 26.3).</summary>
    private static void WriteSingleBiomePack(string jar, string worldDir, string biome)
    {
        using var zip = ZipFile.OpenRead(jar);
        var presetEntry = zip.GetEntry("data/minecraft/worldgen/world_preset/single_biome_surface.json") ?? throw new InvalidOperationException("This Minecraft version has no single-biome preset");
        JsonNode preset;
        using (var r = new StreamReader(presetEntry.Open())) preset = JsonNode.Parse(r.ReadToEnd())!;
        var source = preset["dimensions"]?["minecraft:overworld"]?["generator"]?["biome_source"] ?? throw new InvalidOperationException("Unexpected single-biome preset layout");
        source["biome"] = biome;

        // Copy the pack format from a pack shipped in the same jar so it always matches this version.
        JsonNode? pack = null;
        var mcmeta = zip.Entries.FirstOrDefault(e => ExperimentRx().IsMatch(e.FullName));
        if (mcmeta != null) using (var r = new StreamReader(mcmeta.Open())) pack = JsonNode.Parse(r.ReadToEnd())?["pack"]?.DeepClone();
        pack ??= new JsonObject { ["pack_format"] = 99, ["supported_formats"] = new JsonArray(1, 999) };
        pack["description"] = $"McManager: single biome world ({biome})";

        var root = Path.Combine(worldDir, "datapacks", "mcmanager-single-biome");
        var target = Path.Combine(root, "data", "minecraft", "worldgen", "world_preset");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(root, "pack.mcmeta"), new JsonObject { ["pack"] = pack }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(target, "single_biome_surface.json"), preset.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Adds a data pack (.zip) to a world that isn't running.</summary>
    public async Task<string> AddDatapackAsync(string world, string fileName, Stream body, CancellationToken ct)
    {
        CheckExisting(world);
        if (world == ActiveName && _server.IsUp) throw new InvalidOperationException("Add data packs to the running world from Files > datapacks, then /reload");
        var name = Path.GetFileName(fileName);
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.Length > 120 || name.Contains('\0')) throw new ArgumentException("Data packs must be .zip files");
        var dir = Path.Combine(Dir(world), "datapacks");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        long total = 0;
        await using (var fs = File.Create(path + ".part"))
        {
            var buf = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(buf, ct)) > 0)
            {
                total += n;
                if (total > FileService.MaxUploadBytes) { fs.Close(); File.Delete(path + ".part"); throw new InvalidOperationException("Data pack too large (max 250 MB)"); }
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
            }
        }
        // Must be a real zip with a pack.mcmeta somewhere near the top.
        try
        {
            using var z = ZipFile.OpenRead(path + ".part");
            if (!z.Entries.Any(e => e.FullName.EndsWith("pack.mcmeta") && e.FullName.Count(c => c == '/') <= 1))
                throw new InvalidOperationException($"{name} isn't a data pack (no pack.mcmeta)");
        }
        catch (InvalidDataException) { File.Delete(path + ".part"); throw new InvalidOperationException($"{name} isn't a valid .zip"); }
        catch { File.Delete(path + ".part"); throw; }
        File.Move(path + ".part", path, overwrite: true);
        _activity.Add("world", "info", $"Data pack {name} added to '{world}'");
        return name;
    }

    // ---------------------------------------------------------------- switch

    public void StartSwitch(WorldSwitchRequest req)
    {
        var target = CheckExisting(req.Name);
        if (target == ActiveName) throw new InvalidOperationException($"'{target}' is already the active world");
        if (_updates.IsApplying) throw new InvalidOperationException("An update is being applied right now");
        if (!_gate.TryEnter("World switch")) throw new InvalidOperationException($"Wait for {_gate.Current} to finish first");
        if (Busy != null) { _gate.Exit("World switch"); throw new InvalidOperationException(Busy); }
        Busy = $"Switching to '{target}'...";
        LastError = null;
        _ = Task.Run(async () =>
        {
            try { await SwitchAsync(target, req.BackupFirst, Math.Clamp(req.CountdownSeconds, 0, 300), CancellationToken.None); }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _console.Error($"World switch failed: {ex.Message}");
                _activity.Add("world", "bad", $"Switching to '{target}' failed", ex.Message);
            }
            finally { Busy = null; _gate.Exit("World switch"); }
        });
    }

    private async Task SwitchAsync(string target, bool backupFirst, int countdown, CancellationToken ct)
    {
        var from = ActiveName;
        var props = PropertiesFile.Load(PropsPath);

        // Remember the current world's settings so switching back restores them.
        if (Directory.Exists(Dir(from)))
        {
            var cur = LoadMeta(from) ?? new WorldMeta { CreatedAt = Directory.GetCreationTime(Dir(from)) };
            foreach (var k in WorldKeys) if (props.Get(k) is string v) cur.Properties[k] = v;
            cur.LevelType ??= props.Get("level-type");
            SaveMeta(from, cur);
        }

        if (backupFirst && File.Exists(Path.Combine(Dir(from), "level.dat")))
        {
            Busy = $"Backing up '{from}'...";
            await _backups.CreateAsync("pre-switch", from, ct);
        }

        await _server.RefreshAsync();
        if (_server.IsUp)
        {
            Busy = $"Stopping the server to switch to '{target}'...";
            await _server.StopAsync(countdown, ct, by: $"switching world to {target}");
        }

        File.Copy(PropsPath, Path.Combine(_cfg.StateDir, "server.properties.before-switch"), overwrite: true);
        Apply(target);
        _console.Agent($"Active world is now '{target}' (was '{from}')");

        var meta = LoadMeta(target);
        Busy = File.Exists(Path.Combine(Dir(target), "level.dat")) ? $"Starting '{target}'..." : $"Generating '{target}' (first start takes a minute)...";
        await _server.StartAsync($"world switch to {target}");
        if (!await _server.WaitForDoneAsync(TimeSpan.FromMinutes(15), ct))
        {
            // Put the old world back so the server isn't left down.
            _console.Error($"The server didn't start with '{target}'; switching back to '{from}'");
            try { await _server.StopAsync(0, ct, by: "world switch rollback"); } catch { }
            Apply(from);
            await _server.StartAsync("world switch rollback");
            throw new InvalidOperationException($"The server didn't start with '{target}', so it was switched back to '{from}'. Check Logs & crashes for the reason.");
        }
        _activity.Add("world", "good", $"Switched world to '{target}'", $"previous world '{from}' kept on disk");
        if (meta != null && (meta.PendingGameRules.Count > 0 || meta.PendingBonusChest)) await ApplyPendingAsync(ct);
        lock (_sizes) _sizes.Clear();
    }

    /// <summary>Points server.properties at <paramref name="world"/> with that world's saved settings.</summary>
    private void Apply(string world)
    {
        var p = PropertiesFile.Load(PropsPath);
        p.Set("level-name", world);
        var meta = LoadMeta(world);
        if (meta != null)
            foreach (var k in WorldKeys)
                if (meta.Properties.TryGetValue(k, out var v)) p.Set(k, v);
        p.Save();
    }

    // ---------------------------------------------------------------- first-start tasks

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Also covers worlds started some other way (Start button after setting level-name by hand).
                if (Ready && Busy == null && LoadMeta(ActiveName) is { } m && (m.PendingGameRules.Count > 0 || m.PendingBonusChest))
                    await ApplyPendingAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"worlds: {ex.Message}"); }
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
    }

    private async Task ApplyPendingAsync(CancellationToken ct)
    {
        if (!await _pendingLock.WaitAsync(0, ct)) return;
        try
        {
            var world = ActiveName;
            var meta = LoadMeta(world);
            if (meta == null || !Ready) return;
            var failed = new List<string>();
            foreach (var (rule, value) in meta.PendingGameRules)
            {
                var o = await _rcon.TrySendAsync($"gamerule {rule} {value}", ct);
                if (o == null) return; // RCON not up yet; try again next round
                if (!o.Contains("now set", StringComparison.OrdinalIgnoreCase) && !o.Contains("is currently", StringComparison.OrdinalIgnoreCase)) failed.Add($"{rule} ({o.Trim()})");
            }
            if (meta.PendingGameRules.Count > 0)
            {
                _console.Agent($"Applied {meta.PendingGameRules.Count - failed.Count} game rule(s) to new world '{world}'");
                if (failed.Count > 0) _activity.Add("world", "warn", "Some game rules weren't accepted", string.Join("; ", failed));
            }
            if (meta.PendingBonusChest && !await PlaceBonusChestAsync(world, ct))
                _activity.Add("world", "warn", $"Couldn't place the bonus chest in '{world}'");
            meta.PendingGameRules.Clear();
            meta.PendingBonusChest = false;
            SaveMeta(world, meta);
        }
        finally { _pendingLock.Release(); }
    }

    /// <summary>The Create screen's "Bonus chest": a chest with the vanilla spawn_bonus_chest loot next to spawn, lit by torches.</summary>
    private async Task<bool> PlaceBonusChestAsync(string world, CancellationToken ct)
    {
        var level = Path.Combine(Dir(world), "level.dat");
        if (!File.Exists(level)) return false;
        var spawn = LevelSummary.From(Nbt.ReadFile(level)).Spawn ?? (0, 64, 0);
        int x = spawn.x + 2, z = spawn.z;
        string At(int dx, int dz, string block) => $"execute in minecraft:overworld positioned {x + dx} 0 {z + dz} positioned over world_surface run setblock ~ ~ ~ {block}";
        await _rcon.TrySendAsync($"execute in minecraft:overworld run forceload add {x} {z}", ct);
        await Task.Delay(1500, ct);
        var o = await _rcon.TrySendAsync(At(0, 0, "minecraft:chest[facing=west]{LootTable:\"minecraft:chests/spawn_bonus_chest\"}"), ct) ?? "";
        foreach (var (dx, dz) in new[] { (1, 0), (0, 1), (0, -1) })
            await _rcon.TrySendAsync(At(dx, dz, "minecraft:torch keep"), ct);
        await _rcon.TrySendAsync($"execute in minecraft:overworld run forceload remove {x} {z}", ct);
        var ok = o.Contains("Changed the block", StringComparison.OrdinalIgnoreCase);
        if (ok) _console.Agent($"Bonus chest placed near spawn in '{world}' ({x}, {z})");
        return ok;
    }

    // ---------------------------------------------------------------- import

    public async Task<WorldEntry> ImportAsync(string requestedName, string fileName, Stream body, CancellationToken ct)
    {
        var name = CheckNewName(requestedName);
        var work = Path.Combine(_cfg.ServerDir, ".mcm-import-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        Busy = $"Importing '{name}'...";
        try
        {
            var zipPath = Path.Combine(work, "upload.zip");
            long total = 0;
            await using (var fs = File.Create(zipPath))
            {
                var buf = new byte[1 << 20];
                int n;
                while ((n = await body.ReadAsync(buf, ct)) > 0)
                {
                    total += n;
                    if (total > MaxImportBytes) throw new InvalidOperationException("That world is too large to import (max 64 GB)");
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }

            var extract = Path.Combine(work, "x");
            var worldRoot = ExtractWorld(zipPath, extract);
            var summary = LevelSummary.From(Nbt.ReadFile(Path.Combine(worldRoot, "level.dat")));
            var jar = ServerJar();
            var server = jar != null ? (_options ??= ReadJarOptions(jar)) : null;
            if (server is { DataVersion: > 0 } && summary.DataVersion > server.DataVersion)
                throw new InvalidOperationException($"This world was saved by a newer Minecraft ({summary.McVersion}) than the server runs ({server.McVersion}). Update the server first.");

            File.Delete(Path.Combine(worldRoot, "session.lock"));
            File.Delete(Path.Combine(worldRoot, MetaFile));
            Directory.Move(worldRoot, Dir(name));
            var props = new Dictionary<string, string>();
            if (summary.GameMode != null) props["gamemode"] = summary.GameMode;
            if (summary.Difficulty != null) props["difficulty"] = summary.Hardcore ? "hard" : summary.Difficulty;
            props["hardcore"] = summary.Hardcore ? "true" : "false";
            SaveMeta(name, new WorldMeta { CreatedAt = DateTimeOffset.Now, Origin = "imported", ImportedFrom = Path.GetFileName(fileName), Properties = props });
            _activity.Add("world", "info", $"World '{name}' imported", $"{Path.GetFileName(fileName)}, {total / 1048576.0:0} MB, saved by Minecraft {summary.McVersion ?? "?"}");
            _console.Agent($"Imported world '{name}' from {Path.GetFileName(fileName)}");
            return Entry(name, false, PropertiesFile.Load(PropsPath), fresh: true);
        }
        finally
        {
            Busy = null;
            await Shell.RemoveAsync(work, CancellationToken.None);
        }
    }

    /// <summary>Unzips safely (no paths outside the folder, size/entry limits) and returns the folder holding level.dat.</summary>
    public static string ExtractWorld(string zipPath, string dest)
    {
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new InvalidOperationException("That file isn't a valid .zip"); }
        using (zip)
        {
            var names = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
            if (names.Any(n => n.EndsWith("levelname.txt") || n.Contains("/db/") && n.EndsWith(".ldb") || n.StartsWith("db/")))
                throw new InvalidOperationException("This is a Bedrock world. The server runs Java Edition, which can't load Bedrock worlds.");
            var levels = names.Where(n => n == "level.dat" || n.EndsWith("/level.dat")).OrderBy(n => n.Count(c => c == '/')).ToList();
            if (levels.Count == 0) throw new InvalidOperationException("No Java world in that file (it has no level.dat)");
            if (zip.Entries.Count > 2_000_000) throw new InvalidOperationException("Too many files in that zip");
            long unpacked = 0;
            foreach (var e in zip.Entries)
            {
                var full = Path.GetFullPath(Path.Combine(dest, e.FullName.Replace('\\', '/')));
                if (!full.StartsWith(root, StringComparison.Ordinal)) throw new InvalidOperationException("The zip contains unsafe paths");
                if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(full); continue; }
                unpacked += e.Length;
                if (unpacked > 4 * MaxImportBytes) throw new InvalidOperationException("That world unpacks to more than 256 GB");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                e.ExtractToFile(full, overwrite: true);
            }
            var top = levels[0];
            var folder = top.Contains('/') ? top[..top.LastIndexOf('/')] : "";
            return folder.Length == 0 ? dest : Path.Combine(dest, folder);
        }
    }

    // ---------------------------------------------------------------- delete / download

    public void Delete(WorldDeleteRequest req)
    {
        var name = CheckExisting(req.Name);
        if (req.Confirm != name) throw new ArgumentException("Type the world's name to confirm");
        if (name == ActiveName) throw new InvalidOperationException("You can't delete the active world. Switch to another world first.");
        if (Busy != null) throw new InvalidOperationException(Busy);
        _files.Delete(name); // moved to the manager's trash, kept 7 days
        lock (_sizes) _sizes.Remove(name);
        _activity.Add("world", "warn", $"World '{name}' deleted", "moved to the manager's trash (kept 7 days)");
    }

    /// <summary>Zips a world (folder at the zip's top level, ready for .minecraft/saves). Pauses saving for the active world.</summary>
    public async Task<string> ExportAsync(string world, CancellationToken ct)
    {
        var name = CheckExisting(world);
        var dir = Path.Combine(_cfg.ServerDir, ".mcm-export");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir)) try { File.Delete(old); } catch { }
        var zip = Path.Combine(dir, $"{name}-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        var held = false;
        try
        {
            if (name == ActiveName && Ready)
            {
                held = await _rcon.TrySendAsync("save-off", ct) != null;
                if (held) { await _rcon.TrySendAsync("save-all flush", ct); await Task.Delay(1500, ct); }
            }
            await Task.Run(() =>
            {
                using var fs = File.Create(zip);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
                var src = Dir(name);
                foreach (var f in Directory.EnumerateFiles(src, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    var rel = Path.GetRelativePath(src, f).Replace('\\', '/');
                    if (rel is "session.lock" or MetaFile) continue;
                    archive.CreateEntryFromFile(f, name + "/" + rel, CompressionLevel.Fastest);
                }
            }, ct);
        }
        finally
        {
            if (held) await _rcon.TrySendAsync("save-on", CancellationToken.None);
        }
        return zip;
    }
}
