using System.Text.Json;
using System.Text.Json.Nodes;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Mob Volume (agent 2.6): server defaults for the Mob Volume mod, which lets each player choose how loud
/// chickens, cows, pigs, sheep, pistons, dispensers, minecarts and rain are (/sounds in game).
///
/// The mod keeps its settings in &lt;server&gt;/config/mob-volume/: config.json holds the defaults (and the
/// pack web address, which is left alone here), players.json each player's own picks. Saving rewrites only
/// the "defaults" part of config.json, then runs /mobvolume reload so online players get it right away.
/// With the server stopped, the mod reads the file on the next start.
/// </summary>
public partial class PackService
{
    public static readonly (string Id, string Label)[] MobVolumeGroups =
    {
        ("chickens", "Chickens"), ("cows", "Cows"), ("pigs", "Pigs"), ("sheep", "Sheep"),
        ("pistons", "Pistons"), ("dispensers", "Dispensers & Droppers"), ("minecarts", "Minecarts"), ("rain", "Rain"),
    };
    public static readonly int[] MobVolumeLevels = { 0, 5, 10, 25, 50, 75, 85, 100 };
    public const int MobVolumeFallback = 25;

    private string MobVolumeDir => Path.Combine(_cfg.ServerDir, "config", "mob-volume");
    private readonly object _mobVolumeGate = new();

    public bool MobVolumeInstalled()
    {
        var mods = Path.Combine(_cfg.ServerDir, "mods");
        return Directory.Exists(mods) && Directory.EnumerateFiles(mods, "mob-volume-*.jar").Any();
    }

    public MobVolumeDto MobVolume() => ReadMobVolume(MobVolumeDir, MobVolumeInstalled(), Live);

    /// <summary>Reads the mod's files; separate from the service so tests can point it at a folder.</summary>
    public static MobVolumeDto ReadMobVolume(string dir, bool installed, bool live)
    {
        var config = ReadObject(Path.Combine(dir, "config.json"));
        var defaults = config?["defaults"] as JsonObject;
        var players = ReadObject(Path.Combine(dir, "players.json"));
        var dto = new MobVolumeDto { Installed = installed, ServerRunning = live, Levels = MobVolumeLevels.ToList() };
        // The pack folder is relative to the server folder (config/mob-volume/ -> ../../).
        var packDir = config?["packDir"] is JsonValue pd && pd.TryGetValue<string>(out var s) && s.Length > 0 ? s : "www/mobvolume";
        var root = Path.GetFullPath(Path.Combine(dir, "..", "..", packDir));
        (dto.JavaPacks, dto.JavaBytes) = CountFiles(Path.Combine(root, "java"), "*.zip");
        (dto.BedrockPacks, dto.BedrockBytes) = CountFiles(Path.Combine(root, "bedrock"), "*.mcpack");
        foreach (var (id, label) in MobVolumeGroups)
        {
            var level = defaults?[id] is JsonValue v && v.TryGetValue<int>(out var l) && MobVolumeLevels.Contains(l) ? l : MobVolumeFallback;
            var changed = players?.Count(p => p.Value?["levels"] is JsonObject lv && lv.ContainsKey(id)) ?? 0;
            dto.Groups.Add(new MobVolumeGroup { Id = id, Label = label, Default = level, PlayersChanged = changed });
        }
        return dto;
    }

    public async Task<MobVolumeDto> SetMobVolumeAsync(MobVolumeDefaultsRequest req, CancellationToken ct)
    {
        var changes = WriteMobVolumeDefaults(MobVolumeDir, req, _mobVolumeGate);
        if (changes.Count > 0)
        {
            var applied = Live && await _rcon.TrySendAsync("mobvolume reload", ct) != null;
            _activity.Add("server", "info", $"Mob sound defaults: {string.Join(", ", changes)}" + (applied ? "" : " (applies on the next start)"));
        }
        return MobVolume();
    }

    /// <summary>Writes the new defaults into config.json, keeping its other settings. Returns what changed.</summary>
    public static List<string> WriteMobVolumeDefaults(string dir, MobVolumeDefaultsRequest req, object gate)
    {
        foreach (var (id, level) in req.Defaults)
        {
            if (!MobVolumeGroups.Any(g => g.Id == id)) throw new ArgumentException($"Unknown sound group \"{id}\"");
            if (!MobVolumeLevels.Contains(level)) throw new ArgumentException($"{level}% isn't one of the levels ({string.Join(", ", MobVolumeLevels)})");
        }
        lock (gate)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "config.json");
            var cfg = ReadObject(path) ?? new JsonObject();
            if (cfg["defaults"] is not JsonObject defaults) cfg["defaults"] = defaults = new JsonObject();
            var changes = new List<string>();
            foreach (var (id, label) in MobVolumeGroups)
            {
                var before = defaults[id] is JsonValue v && v.TryGetValue<int>(out var l) ? l : MobVolumeFallback;
                var after = req.Defaults.TryGetValue(id, out var n) ? n : before;
                defaults[id] = after;
                if (after != before) changes.Add($"{label} {(after == 0 ? "off" : after + "%")}");
            }
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
            return changes;
        }
    }

    private static (int, long) CountFiles(string dir, string pattern)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        var files = new DirectoryInfo(dir).GetFiles(pattern);
        return (files.Length, files.Sum(f => f.Length));
    }

    private static JsonObject? ReadObject(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null; }
        catch { return null; }
    }
}
