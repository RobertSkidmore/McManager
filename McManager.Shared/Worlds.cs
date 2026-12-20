namespace McManager.Shared;

// ---------- Worlds manager (several world folders on the server, one active = level-name) ----------

public static class WorldNames
{
    /// <summary>"Summer SMP!" -> "Summer-SMP". Folder names stay plain so every tool (tar, Chunky, Voxy) is happy.</summary>
    public static string Slug(string name)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"[^A-Za-z0-9_\-]+", "-").Trim('-');
        if (s.Length > 48) s = s[..48].TrimEnd('-');
        return s;
    }
}

/// <summary>One world folder on the server, as shown in the Worlds list.</summary>
public class WorldEntry
{
    public string Name { get; set; } = "";
    public bool Active { get; set; }
    /// <summary>False for a world that was set up here but hasn't been started yet (no level.dat).</summary>
    public bool Generated { get; set; }
    public long SizeBytes { get; set; }
    public string? GameMode { get; set; }
    public string? Difficulty { get; set; }
    public bool Hardcore { get; set; }
    public string? LevelType { get; set; }
    public string? Seed { get; set; }
    public string? McVersion { get; set; }
    public int? DataVersion { get; set; }
    public DateTimeOffset? LastPlayed { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    /// <summary>"created" (made in McManager), "imported", or null (made some other way).</summary>
    public string? Origin { get; set; }
    public string? ImportedFrom { get; set; }
    public int PendingGameRules { get; set; }
    public bool PendingBonusChest { get; set; }
}

public class WorldsOverview
{
    public string Active { get; set; } = "";
    public List<WorldEntry> Worlds { get; set; } = new();
    /// <summary>Set while a switch/create/import is running ("Switching to x...").</summary>
    public string? Busy { get; set; }
    public string? LastError { get; set; }
}

public class FlatLayer
{
    public string Block { get; set; } = "minecraft:stone";
    public int Height { get; set; } = 1;
}

public class FlatPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Biome { get; set; } = "minecraft:plains";
    public bool Features { get; set; }
    public bool Lakes { get; set; }
    /// <summary>Bottom to top, like the game's JSON.</summary>
    public List<FlatLayer> Layers { get; set; } = new();
    public List<string> Structures { get; set; } = new();
}

/// <summary>Choices the server's own jar offers (so they always match the installed Minecraft version).</summary>
public class WorldOptions
{
    public string McVersion { get; set; } = "";
    public int DataVersion { get; set; }
    public List<string> Experiments { get; set; } = new();
    public List<FlatPreset> FlatPresets { get; set; } = new();
    public List<string> Biomes { get; set; } = new();
    public List<string> StructureSets { get; set; } = new();
    /// <summary>Game rule names the running server reports (empty if it isn't running).</summary>
    public List<string> GameRules { get; set; } = new();
}

public class WorldCreateRequest
{
    public string Name { get; set; } = "";
    public string GameMode { get; set; } = "survival";   // survival | hardcore | creative | adventure | spectator
    public string Difficulty { get; set; } = "normal";
    public bool CommandBlocks { get; set; }
    public string Seed { get; set; } = "";
    /// <summary>minecraft:normal | flat | large_biomes | amplified | single_biome_surface</summary>
    public string LevelType { get; set; } = "minecraft:normal";
    public bool GenerateStructures { get; set; } = true;
    public bool BonusChest { get; set; }
    /// <summary>For single_biome_surface.</summary>
    public string? Biome { get; set; }
    /// <summary>For flat.</summary>
    public FlatPreset? Flat { get; set; }
    public List<string> Experiments { get; set; } = new();
    /// <summary>Only rules that differ from the game's default; applied on the world's first start.</summary>
    public Dictionary<string, string> GameRules { get; set; } = new();
}

public class WorldSwitchRequest
{
    public string Name { get; set; } = "";
    public bool BackupFirst { get; set; } = true;
    public int CountdownSeconds { get; set; } = 10;
}

public class WorldDeleteRequest
{
    public string Name { get; set; } = "";
    /// <summary>Must equal Name (typed by the user).</summary>
    public string Confirm { get; set; } = "";
}

/// <summary>What a level.dat says about a world. Handles the 26.x layout and older ones.</summary>
public class LevelSummary
{
    public string? LevelName { get; set; }
    public string? McVersion { get; set; }
    public int? DataVersion { get; set; }
    public string? GameMode { get; set; }
    public string? Difficulty { get; set; }
    public bool Hardcore { get; set; }
    public string? Seed { get; set; }
    public DateTimeOffset? LastPlayed { get; set; }
    public (int x, int y, int z)? Spawn { get; set; }

    private static readonly string[] Modes = ["survival", "creative", "adventure", "spectator"];
    private static readonly string[] Difficulties = ["peaceful", "easy", "normal", "hard"];

    public static LevelSummary From(Dictionary<string, object?> root)
    {
        var data = Nbt.Get(root, "Data") as Dictionary<string, object?> ?? root;
        var s = new LevelSummary
        {
            LevelName = Nbt.Get(data, "LevelName") as string,
            McVersion = Nbt.Get(data, "Version", "Name") as string,
            DataVersion = Nbt.AsInt(Nbt.Get(data, "DataVersion")) ?? Nbt.AsInt(Nbt.Get(data, "Version", "Id")),
        };
        var gt = Nbt.AsInt(Nbt.Get(data, "GameType"));
        if (gt is >= 0 and < 4) s.GameMode = Modes[gt.Value];

        // 26.x: Data.difficulty_settings { difficulty: "normal", hardcore: 0b }; older: Data.Difficulty (byte), Data.hardcore (byte)
        if (Nbt.Get(data, "difficulty_settings") is Dictionary<string, object?> ds)
        {
            s.Difficulty = ds.TryGetValue("difficulty", out var d) ? d as string ?? Name(Difficulties, Nbt.AsInt(d)) : null;
            s.Hardcore = Nbt.AsInt(ds.GetValueOrDefault("hardcore")) == 1;
        }
        else
        {
            s.Difficulty = Name(Difficulties, Nbt.AsInt(Nbt.Get(data, "Difficulty")));
            s.Hardcore = Nbt.AsInt(Nbt.Get(data, "hardcore")) == 1;
        }
        if (s.Difficulty?.StartsWith("minecraft:") == true) s.Difficulty = s.Difficulty[10..];

        // Seed: older versions keep it in level.dat (WorldGenSettings.seed, or RandomSeed before 1.16).
        var seed = Nbt.AsLong(Nbt.Get(data, "WorldGenSettings", "seed")) ?? Nbt.AsLong(Nbt.Get(data, "RandomSeed"));
        if (seed != null) s.Seed = seed.Value.ToString();

        if (Nbt.AsLong(Nbt.Get(data, "LastPlayed")) is long lp && lp > 0) s.LastPlayed = DateTimeOffset.FromUnixTimeMilliseconds(lp);

        if (Nbt.Get(data, "spawn", "pos") is int[] { Length: 3 } pos) s.Spawn = (pos[0], pos[1], pos[2]);
        else if (Nbt.AsInt(Nbt.Get(data, "SpawnX")) is int sx && Nbt.AsInt(Nbt.Get(data, "SpawnY")) is int sy && Nbt.AsInt(Nbt.Get(data, "SpawnZ")) is int sz)
            s.Spawn = (sx, sy, sz);
        return s;
    }

    /// <summary>26.x moved the seed to data/minecraft/world_gen_settings.dat.</summary>
    public static string? SeedFromWorldGenSettings(Dictionary<string, object?> root) =>
        Nbt.AsLong(Nbt.Find(root, "seed")) is long v ? v.ToString() : null;

    private static string? Name(string[] names, int? i) => i is >= 0 && i < names.Length ? names[i.Value] : null;
}

/// <summary>Vanilla game rules with their defaults (read from a fresh 26.3 world) and the category the
/// game's Edit Game Rules screen puts them in. Rules a newer server reports that aren't listed here
/// still show up, under "Miscellaneous", without a known default.</summary>
public static class GameRuleCatalog
{
    public record Rule(string Name, string Default, string Category, string Description);

    public static readonly string[] Categories = ["Player", "Mobs", "Spawning", "Drops", "World updates", "Chat", "Miscellaneous"];

    public static readonly List<Rule> All =
    [
        new("keep_inventory", "false", "Player", "Keep inventory and experience after death"),
        new("natural_health_regeneration", "true", "Player", "Regenerate health from full hunger"),
        new("immediate_respawn", "false", "Player", "Respawn right away, without the death screen"),
        new("fall_damage", "true", "Player", "Take fall damage"),
        new("fire_damage", "true", "Player", "Take fire damage"),
        new("freeze_damage", "true", "Player", "Take freeze damage (powder snow)"),
        new("drowning_damage", "true", "Player", "Take drowning damage"),
        new("pvp", "true", "Player", "Players can hurt each other"),
        new("ender_pearls_vanish_on_death", "true", "Player", "Thrown ender pearls vanish when the thrower dies"),
        new("locator_bar", "true", "Player", "Show the player locator bar"),
        new("limited_crafting", "false", "Player", "Only unlocked recipes can be crafted"),
        new("players_sleeping_percentage", "100", "Player", "Percent of players who must sleep to skip the night"),
        new("respawn_radius", "10", "Player", "Spawn area radius (blocks) for new and respawning players"),
        new("spectators_generate_chunks", "true", "Player", "Spectators load and generate terrain"),
        new("players_nether_portal_default_delay", "80", "Player", "Ticks a survival player waits in a nether portal"),
        new("players_nether_portal_creative_delay", "0", "Player", "Ticks a creative player waits in a nether portal"),
        new("allow_entering_nether_using_portals", "true", "Player", "Nether portals work"),
        new("elytra_movement_check", "true", "Player", "Anti-cheat check for elytra flight speed"),
        new("player_movement_check", "true", "Player", "Anti-cheat check for player movement speed"),

        new("mob_griefing", "true", "Mobs", "Mobs can change blocks (creepers, endermen, villagers farming...)"),
        new("universal_anger", "false", "Mobs", "Angered neutral mobs attack any nearby player"),
        new("forgive_dead_players", "true", "Mobs", "Angered neutral mobs calm down when their target dies"),
        new("max_entity_cramming", "24", "Mobs", "Mobs crammed into one block before they take damage"),
        new("raids", "true", "Mobs", "Raids can happen"),

        new("spawn_mobs", "true", "Spawning", "Mobs spawn naturally"),
        new("spawn_monsters", "true", "Spawning", "Monsters spawn naturally"),
        new("spawn_phantoms", "true", "Spawning", "Phantoms spawn for players who don't sleep"),
        new("spawn_patrols", "true", "Spawning", "Pillager patrols spawn"),
        new("spawn_wandering_traders", "true", "Spawning", "Wandering traders spawn"),
        new("spawn_wardens", "true", "Spawning", "Wardens can be summoned by sculk shriekers"),
        new("spawner_blocks_work", "true", "Spawning", "Monster spawner blocks work"),

        new("block_drops", "true", "Drops", "Broken blocks drop items"),
        new("entity_drops", "true", "Drops", "Minecarts, boats, item frames etc. drop items"),
        new("mob_drops", "true", "Drops", "Mobs drop loot"),
        new("block_explosion_drop_decay", "true", "Drops", "Some blocks blown up by blocks (beds, anchors) drop nothing"),
        new("mob_explosion_drop_decay", "true", "Drops", "Some blocks blown up by mobs (creepers) drop nothing"),
        new("tnt_explosion_drop_decay", "false", "Drops", "Some blocks blown up by TNT drop nothing"),
        new("projectiles_can_break_blocks", "true", "Drops", "Projectiles break blocks they can destroy (e.g. pots)"),

        new("advance_time", "true", "World updates", "Day/night cycle runs"),
        new("advance_weather", "true", "World updates", "Weather changes"),
        new("random_tick_speed", "3", "World updates", "Random tick speed (crop growth, leaf decay...)"),
        new("fire_spread_radius_around_player", "128", "World updates", "Fire spreads within this many blocks of a player (0 = never)"),
        new("spread_vines", "true", "World updates", "Vines spread"),
        new("water_source_conversion", "true", "World updates", "Flowing water can form new source blocks"),
        new("lava_source_conversion", "false", "World updates", "Flowing lava can form new source blocks"),
        new("tnt_explodes", "true", "World updates", "TNT explodes"),
        new("max_snow_accumulation_height", "1", "World updates", "Layers of snow that build up while snowing"),
        new("global_sound_events", "true", "World updates", "Some boss sounds are heard everywhere"),

        new("show_death_messages", "true", "Chat", "Show death messages"),
        new("show_advancement_messages", "true", "Chat", "Announce advancements"),
        new("send_command_feedback", "true", "Chat", "Show command feedback in chat"),
        new("command_block_output", "true", "Chat", "Command blocks announce what they run"),
        new("log_admin_commands", "true", "Chat", "Tell operators about commands other operators run"),

        new("command_blocks_work", "true", "Miscellaneous", "Command blocks run their commands"),
        new("reduced_debug_info", "false", "Miscellaneous", "Hide coordinates and other details on the F3 screen"),
        new("max_command_sequence_length", "65536", "Miscellaneous", "Most commands a function can run per tick"),
        new("max_command_forks", "65536", "Miscellaneous", "Most execution contexts a command can fork into"),
        new("max_block_modifications", "32768", "Miscellaneous", "Most blocks one /fill or /clone can change"),
    ];

    public static Rule? Find(string name) => All.FirstOrDefault(r => r.Name == name);
}
