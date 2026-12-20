using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// World-level tools: dimension sizes, live entity counts (a strong lag indicator), Chunky
/// pre-generation control/progress, and game rules (discovered from the server's own command tree,
/// so it works with whatever rules this Minecraft version has - 26.x uses snake_case names).
/// </summary>
public partial class WorldService : BackgroundService
{
    private readonly AgentConfig _cfg;
    private readonly RconClient _rcon;
    private readonly ConsoleLog _console;
    private readonly ServerControl _server;
    private readonly ActivityLog _activity;

    private readonly object _gate = new();
    private readonly Dictionary<string, int> _entities = new();
    private int? _items;
    private DateTime _lastEntitySample = DateTime.MinValue;
    private readonly ChunkyStatus _chunky = new();
    private List<DimensionInfo>? _dimCache;
    private DateTime _dimCacheAt = DateTime.MinValue;
    private string? _seed;
    private List<string>? _ruleNames;
    private DateTime _ruleNamesAt = DateTime.MinValue;

    public WorldService(AgentConfig cfg, RconClient rcon, ConsoleLog console, ServerControl server, ActivityLog activity)
    {
        _cfg = cfg;
        _rcon = rcon;
        _console = console;
        _server = server;
        _activity = activity;
        console.LineLogged += OnLine;
        // A boot may be into a different world (Worlds > Switch), so forget everything world-specific.
        console.ServerBooting += () => { _seed = null; _ruleNames = null; lock (_gate) { _entities.Clear(); _items = null; _dimCache = null; } };
    }

    private bool Ready => _server.ActiveState == "active" && _console.DoneSinceStart;

    // ---------------------------------------------------------------- entities

    public int? TotalEntities { get { lock (_gate) return _entities.Count > 0 ? _entities.Values.Sum() : null; } }
    public int? ItemEntities { get { lock (_gate) return _items; } }

    [GeneratedRegex(@"count:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex CountRx();

    /// <summary>"Test passed, count: 12" -> 12, plain "Test passed" (single condition, e.g. if loaded) -> 1,
    /// "Test failed" -> 0, anything else -> null.</summary>
    public static int? ParseCount(string? output)
    {
        if (output == null) return null;
        var m = CountRx().Match(output);
        if (m.Success) return int.Parse(m.Groups[1].Value);
        if (output.Contains("Test failed", StringComparison.OrdinalIgnoreCase)) return 0;
        return output.Contains("Test passed", StringComparison.OrdinalIgnoreCase) ? 1 : null;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Ready && !_console.Paused && DateTime.UtcNow - _lastEntitySample > TimeSpan.FromSeconds(30))
                    await SampleEntitiesAsync(ct);
                else if (!Ready || _console.Paused)
                    lock (_gate) { _entities.Clear(); _items = null; }
                if (_chunky.Running && Ready && (_chunky.UpdatedAt == null || DateTimeOffset.Now - _chunky.UpdatedAt > TimeSpan.FromSeconds(20)))
                    UpdateChunkyFrom(await _rcon.TrySendAsync("chunky progress", ct));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Console.Error.WriteLine($"world: {ex.Message}"); }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task SampleEntitiesAsync(CancellationToken ct)
    {
        _lastEntitySample = DateTime.UtcNow;
        var counts = new Dictionary<string, int>();
        var items = 0;
        // "distance=0.." matters: a selector without any position filter searches every dimension,
        // so without it each dimension would report the global total.
        foreach (var dim in Dimensions().Select(d => d.Id))
        {
            var n = ParseCount(await _rcon.TrySendAsync($"execute in {dim} if entity @e[distance=0..]", ct));
            if (n == null) continue;
            counts[dim] = n.Value;
            if (n > 0) items += ParseCount(await _rcon.TrySendAsync($"execute in {dim} if entity @e[type=minecraft:item,distance=0..]", ct)) ?? 0;
        }
        lock (_gate)
        {
            _entities.Clear();
            foreach (var (k, v) in counts) _entities[k] = v;
            _items = counts.Count > 0 ? items : null;
        }
    }

    // ---------------------------------------------------------------- dimensions

    private string LevelName => PropertiesFile.Load(Path.Combine(_cfg.ServerDir, "server.properties")).Get("level-name") ?? "world";

    /// <summary>Discovers dimensions: 26.x layout (world/dimensions/ns/name) plus the legacy one.</summary>
    public List<DimensionInfo> Dimensions()
    {
        lock (_gate)
            if (_dimCache != null && DateTime.UtcNow - _dimCacheAt < TimeSpan.FromSeconds(60)) return Clone(_dimCache);

        var world = Path.Combine(_cfg.ServerDir, LevelName);
        var dims = new List<DimensionInfo>();
        var modern = Path.Combine(world, "dimensions");
        if (Directory.Exists(modern))
        {
            foreach (var ns in Directory.GetDirectories(modern))
                foreach (var d in Directory.GetDirectories(ns))
                    dims.Add(Measure($"{Path.GetFileName(ns)}:{Path.GetFileName(d)}", d));
        }
        if (dims.Count == 0)
        {
            if (Directory.Exists(Path.Combine(world, "region"))) dims.Add(Measure("minecraft:overworld", world, topOnly: true));
            if (Directory.Exists(Path.Combine(world, "DIM-1"))) dims.Add(Measure("minecraft:the_nether", Path.Combine(world, "DIM-1")));
            if (Directory.Exists(Path.Combine(world, "DIM1"))) dims.Add(Measure("minecraft:the_end", Path.Combine(world, "DIM1")));
        }
        dims = dims.OrderBy(d => d.Id switch { "minecraft:overworld" => 0, "minecraft:the_nether" => 1, "minecraft:the_end" => 2, _ => 3 }).ThenBy(d => d.Id).ToList();
        lock (_gate)
        {
            _dimCache = dims;
            _dimCacheAt = DateTime.UtcNow;
            return Clone(dims);
        }
    }

    private List<DimensionInfo> Clone(List<DimensionInfo> src)
    {
        lock (_gate)
            return src.Select(d => new DimensionInfo
            {
                Id = d.Id, SizeBytes = d.SizeBytes, RegionFiles = d.RegionFiles,
                Entities = _entities.TryGetValue(d.Id, out var n) ? n : null,
            }).ToList();
    }

    private static DimensionInfo Measure(string id, string dir, bool topOnly = false)
    {
        long size = 0;
        var regions = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                if (topOnly && (f.FullName.Contains($"{Path.DirectorySeparatorChar}DIM-1{Path.DirectorySeparatorChar}") || f.FullName.Contains($"{Path.DirectorySeparatorChar}DIM1{Path.DirectorySeparatorChar}"))) continue;
                size += f.Length;
                if (f.Extension == ".mca" && f.Directory?.Name == "region") regions++;
            }
        }
        catch { }
        return new DimensionInfo { Id = id, SizeBytes = size, RegionFiles = regions };
    }

    // ---------------------------------------------------------------- info

    [GeneratedRegex(@"\[(-?\d+)\]")]
    private static partial Regex SeedRx();
    [GeneratedRegex(@"currently\s+([\d.,]+)\s+block", RegexOptions.IgnoreCase)]
    private static partial Regex BorderRx();

    public async Task<WorldInfo> GetInfoAsync(CancellationToken ct)
    {
        var info = new WorldInfo { LevelName = LevelName, Dimensions = Dimensions() };
        info.TotalSizeBytes = info.Dimensions.Sum(d => d.SizeBytes);
        if (Ready)
        {
            if (_seed == null)
            {
                var s = await _rcon.TrySendAsync("seed", ct);
                var m = s != null ? SeedRx().Match(s) : Match.Empty;
                if (m.Success) _seed = m.Groups[1].Value;
            }
            var b = await _rcon.TrySendAsync("worldborder get", ct);
            var bm = b != null ? BorderRx().Match(b) : Match.Empty;
            if (bm.Success && double.TryParse(bm.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
                info.BorderSize = size;
            if (_chunky.Running) UpdateChunkyFrom(await _rcon.TrySendAsync("chunky progress", ct));
        }
        info.Seed = _seed;
        info.ItemEntities = ItemEntities;
        info.Chunky = ChunkySnapshot();
        return info;
    }

    // ---------------------------------------------------------------- Chunky

    [GeneratedRegex(@"Task (running|started|finished|paused|cancell?ed|stopped) for ([a-z0-9_.\-]+:[a-z0-9_./\-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkyTaskRx();
    [GeneratedRegex(@"Processed:\s*([\d,]+)\s*chunks\s*\(([\d.,]+)%\)", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkyProgressRx();
    [GeneratedRegex(@"ETA:\s*([\d:]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkyEtaRx();
    [GeneratedRegex(@"Rate:\s*([\d.,]+)\s*cps", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkyRateRx();

    public ChunkyStatus ChunkySnapshot()
    {
        lock (_gate)
            return new ChunkyStatus
            {
                Running = _chunky.Running, World = _chunky.World, Percent = _chunky.Percent, Chunks = _chunky.Chunks,
                Eta = _chunky.Eta, Rate = _chunky.Rate, LastLine = _chunky.LastLine, UpdatedAt = _chunky.UpdatedAt,
            };
    }

    private void OnLine(string line)
    {
        if (line.Contains("[Chunky]")) UpdateChunkyFrom(line, fromLog: true);
    }

    /// <summary>Updates the Chunky status from a log line or a "chunky progress" reply.</summary>
    public void UpdateChunkyFrom(string? text, bool fromLog = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        string? finishedWorld = null;
        lock (_gate)
        {
            if (text.Contains("No tasks running", StringComparison.OrdinalIgnoreCase))
            {
                _chunky.Running = false;
                _chunky.UpdatedAt = DateTimeOffset.Now;
                return;
            }
            var t = ChunkyTaskRx().Match(text);
            if (!t.Success) return;
            var state = t.Groups[1].Value.ToLowerInvariant();
            _chunky.World = t.Groups[2].Value;
            _chunky.Running = state is "running" or "started";
            var p = ChunkyProgressRx().Match(text);
            if (p.Success)
            {
                _chunky.Chunks = long.Parse(p.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
                _chunky.Percent = double.Parse(p.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            }
            var e = ChunkyEtaRx().Match(text);
            _chunky.Eta = e.Success ? e.Groups[1].Value : _chunky.Running ? _chunky.Eta : null;
            var r = ChunkyRateRx().Match(text);
            if (r.Success) _chunky.Rate = double.Parse(r.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            var idx = text.IndexOf("[Chunky]", StringComparison.Ordinal);
            _chunky.LastLine = idx >= 0 ? text[idx..] : text;
            _chunky.UpdatedAt = DateTimeOffset.Now;
            if (state == "finished") { _chunky.Percent = 100; finishedWorld = _chunky.World; }
        }
        if (finishedWorld != null && fromLog) _activity.Add("world", "good", $"Chunky finished pre-generating {finishedWorld}");
    }

    [GeneratedRegex(@"^[a-z0-9_.\-]+:[a-z0-9_./\-]+$")]
    private static partial Regex DimIdRx();

    private static readonly HashSet<string> Shapes = new() { "square", "circle", "triangle", "diamond", "pentagon", "hexagon", "star", "rectangle", "ellipse" };

    public async Task<string> ChunkyAsync(ChunkyRequest req, CancellationToken ct)
    {
        if (!Ready) throw new InvalidOperationException("The server must be running");
        if (!DimIdRx().IsMatch(req.World)) throw new ArgumentException("Bad world id");
        var outputs = new List<string>();
        async Task Run(string cmd)
        {
            var o = await _rcon.SendAsync(cmd, ct);
            _console.Add("> " + cmd, "command");
            if (o.Length > 0) { _console.Add(o, "response"); outputs.Add(o); }
            if (o.Contains("confirm", StringComparison.OrdinalIgnoreCase) && !cmd.EndsWith("confirm"))
                await Run("chunky confirm");
        }
        switch (req.Action)
        {
            case "start":
                if (!Shapes.Contains(req.Shape)) throw new ArgumentException("Bad shape");
                if (req.Radius is < 16 or > 200_000) throw new ArgumentException("Radius must be 16-200000 blocks");
                await Run($"chunky world {req.World}");
                await Run($"chunky shape {req.Shape}");
                await Run(string.Create(CultureInfo.InvariantCulture, $"chunky center {req.CenterX:0} {req.CenterZ:0}"));
                await Run($"chunky radius {req.Radius}");
                await Run("chunky start");
                lock (_gate) { _chunky.Running = true; _chunky.World = req.World; _chunky.Percent = 0; _chunky.UpdatedAt = DateTimeOffset.Now; }
                _activity.Add("world", "info", $"Chunky pre-generation started: {req.World}, {req.Shape} radius {req.Radius}");
                break;
            case "pause": await Run($"chunky pause {req.World}"); lock (_gate) _chunky.Running = false; break;
            case "continue": await Run($"chunky continue {req.World}"); lock (_gate) _chunky.Running = true; break;
            case "cancel":
                await Run($"chunky cancel {req.World}");
                lock (_gate) _chunky.Running = false;
                _activity.Add("world", "info", $"Chunky task cancelled for {req.World}");
                break;
            default: throw new ArgumentException("Unknown action");
        }
        return string.Join("\n", outputs);
    }

    // ---------------------------------------------------------------- game rules

    [GeneratedRegex(@"/gamerule ([a-z0-9_]+) \[")]
    private static partial Regex RuleNameRx();
    [GeneratedRegex(@"is currently set to:?\s*(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex RuleValueRx();
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,32}$")]
    private static partial Regex RuleArgRx();

    public static List<string> ParseRuleNames(string helpOutput) =>
        RuleNameRx().Matches(helpOutput).Select(m => m.Groups[1].Value).Distinct().OrderBy(n => n).ToList();

    public static string? ParseRuleValue(string? output)
    {
        if (output == null) return null;
        var m = RuleValueRx().Match(output);
        return m.Success ? m.Groups[1].Value.TrimEnd('.') : null;
    }

    private async Task<List<string>> RuleNamesAsync(CancellationToken ct)
    {
        if (_ruleNames != null && DateTime.UtcNow - _ruleNamesAt < TimeSpan.FromMinutes(30)) return _ruleNames;
        var help = await _rcon.SendAsync("help gamerule", ct);
        _ruleNames = ParseRuleNames(help);
        _ruleNamesAt = DateTime.UtcNow;
        return _ruleNames;
    }

    public async Task<List<GameRuleInfo>> GameRulesAsync(CancellationToken ct)
    {
        if (!Ready) throw new InvalidOperationException("The server must be running to read game rules");
        var rules = new List<GameRuleInfo>();
        foreach (var name in await RuleNamesAsync(ct))
        {
            var v = ParseRuleValue(await _rcon.TrySendAsync($"gamerule {name}", ct));
            if (v != null) rules.Add(new GameRuleInfo { Name = name, Value = v });
        }
        // Rules changed through McManager carry the value they had before, so the app can offer "Put back".
        var orig = Originals().GetValueOrDefault(LevelName);
        if (orig != null)
            foreach (var g in rules)
                if (orig.TryGetValue(g.Name, out var o) && o != g.Value) g.Original = o;
        return rules;
    }

    private string OriginalsPath => Path.Combine(_cfg.StateDir, "gamerule-originals.json");
    private Dictionary<string, Dictionary<string, string>> Originals() => JsonFile.Load<Dictionary<string, Dictionary<string, string>>>(OriginalsPath);

    public async Task<string> SetGameRuleAsync(GameRuleSet req, CancellationToken ct)
    {
        if (!Ready) throw new InvalidOperationException("The server must be running");
        var names = await RuleNamesAsync(ct);
        if (!names.Contains(req.Name)) throw new ArgumentException($"Unknown game rule '{req.Name}'");
        if (!RuleArgRx().IsMatch(req.Value)) throw new ArgumentException("Bad value");
        var before = ParseRuleValue(await _rcon.TrySendAsync($"gamerule {req.Name}", ct));
        var all = Originals();
        var mine = all.TryGetValue(LevelName, out var d) ? d : all[LevelName] = new();
        if (before != null && !mine.ContainsKey(req.Name)) mine[req.Name] = before;
        if (mine.TryGetValue(req.Name, out var first) && first == req.Value) mine.Remove(req.Name);
        try { JsonFile.Save(OriginalsPath, all); } catch { }
        var cmd = $"gamerule {req.Name} {req.Value}";
        _console.Add("> " + cmd, "command");
        var output = await _rcon.SendAsync(cmd, ct);
        if (output.Length > 0) _console.Add(output, "response");
        _activity.Add("world", "info", $"Game rule {req.Name} set to {req.Value}");
        return output;
    }
}
