using System.Text.Json;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Player list, sessions/playtime, ops/whitelist/bans. The live online set comes from log
/// join/leave events and is reconciled against RCON "list" every few seconds (authoritative).
/// Mutations go through console commands so the running server's in-memory state stays in sync.
/// </summary>
public partial class PlayerService
{
    public class PlayerRecord
    {
        public string Name { get; set; } = "";
        public string? Uuid { get; set; }
        public DateTimeOffset? FirstSeen { get; set; }
        public DateTimeOffset? LastSeen { get; set; }
        public double TotalSeconds { get; set; }
        public int Sessions { get; set; }
    }

    private readonly AgentConfig _cfg;
    private readonly RconClient _rcon;
    private readonly ConsoleLog _console;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Dictionary<string, PlayerRecord> _records;
    private readonly Dictionary<string, DateTimeOffset> _online = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<ChatLine> _events = new();
    private DateTime _lastSave = DateTime.UtcNow;

    public event Action<string>? Joined;

    [GeneratedRegex(@"There are (\d+) of a max(?: of)? (\d+) players online:?(.*)", RegexOptions.Singleline)]
    private static partial Regex ListRx();
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,40}$")]
    private static partial Regex NameRx();

    public int MaxPlayers { get; private set; }

    private readonly ActivityLog _activity;

    public PlayerService(AgentConfig cfg, RconClient rcon, ConsoleLog console, ActivityLog activity)
    {
        _cfg = cfg;
        _rcon = rcon;
        _console = console;
        _activity = activity;
        _path = Path.Combine(cfg.StateDir, "players.json");
        _records = JsonFile.Load<Dictionary<string, PlayerRecord>>(_path);

        console.PlayerJoined += OnJoin;
        console.PlayerLeft += OnLeave;
        console.ChatEvent += e => { lock (_gate) { _events.AddLast(e); while (_events.Count > 300) _events.RemoveFirst(); } };
        console.ServerBooting += () => { lock (_gate) { foreach (var n in _online.Keys.ToList()) EndSession(n); } };

        var marker = Path.Combine(cfg.StateDir, "players-imported");
        if (!File.Exists(marker))
        {
            try
            {
                ImportFromLogs();
                File.WriteAllText(marker, DateTimeOffset.Now.ToString("o"));
            }
            catch (Exception ex) { Console.Error.WriteLine($"player history import: {ex.Message}"); }
        }
    }

    [GeneratedRegex(@"^\[(\d\d):(\d\d):(\d\d)\]")]
    private static partial Regex TimeRx();
    [GeneratedRegex(@"\]: (?:System chat: )?([^\s<>\[\]]+) (joined|left) the game")]
    private static partial Regex JoinLeaveRx();

    /// <summary>One-time backfill of first/last seen, sessions and playtime from the server's old logs
    /// (logs/YYYY-MM-DD-N.log.gz + latest.log), so history doesn't start at zero.</summary>
    private void ImportFromLogs()
    {
        var dir = Path.Combine(_cfg.ServerDir, "logs");
        if (!Directory.Exists(dir)) return;
        var files = Directory.GetFiles(dir, "*.log.gz").OrderBy(f => f, StringComparer.Ordinal).ToList();
        var latest = Path.Combine(dir, "latest.log");
        if (File.Exists(latest)) files.Add(latest);

        var open = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        var imported = 0;
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var date = name.Length >= 10 && DateTime.TryParse(name[..10], out var d) ? d.Date : File.GetLastWriteTime(file).Date;
            // Sessions never span server restarts (one log file per boot).
            open.Clear();
            TimeSpan prev = TimeSpan.Zero;
            DateTimeOffset last = date;
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Stream s = file.EndsWith(".gz") ? new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress) : fs;
            using var r = new StreamReader(s);
            while (r.ReadLine() is { } line)
            {
                var tm = TimeRx().Match(line);
                if (!tm.Success) continue;
                var tod = new TimeSpan(int.Parse(tm.Groups[1].Value), int.Parse(tm.Groups[2].Value), int.Parse(tm.Groups[3].Value));
                if (tod < prev - TimeSpan.FromHours(1)) date = date.AddDays(1); // crossed midnight
                prev = tod;
                var at = new DateTimeOffset(date + tod);
                last = at;
                var m = JoinLeaveRx().Match(line);
                if (!m.Success) continue;
                var player = m.Groups[1].Value;
                var rec = Rec(player);
                if (rec.FirstSeen == null || rec.FirstSeen > at) rec.FirstSeen = at;
                if (rec.LastSeen == null || rec.LastSeen < at) rec.LastSeen = at;
                if (m.Groups[2].Value == "joined") { open[player] = at; rec.Sessions++; imported++; }
                else if (open.Remove(player, out var since)) rec.TotalSeconds += (at - since).TotalSeconds;
            }
            foreach (var (player, since) in open) Rec(player).TotalSeconds += (last - since).TotalSeconds;
        }
        JsonFile.Save(_path, _records);
        Console.WriteLine($"Imported {imported} historical sessions from {files.Count} log files");
    }

    public IReadOnlyList<string> OnlineNames { get { lock (_gate) return _online.Keys.OrderBy(n => n).ToList(); } }

    private PlayerRecord Rec(string name)
    {
        var key = name.ToLowerInvariant();
        if (!_records.TryGetValue(key, out var r))
        {
            r = new PlayerRecord { Name = name, FirstSeen = DateTimeOffset.Now };
            _records[key] = r;
        }
        r.Name = name;
        return r;
    }

    private void OnJoin(string name)
    {
        lock (_gate)
        {
            if (_online.ContainsKey(name)) return;
            _online[name] = DateTimeOffset.Now;
            var r = Rec(name);
            r.Sessions++;
            r.LastSeen = DateTimeOffset.Now;
            SaveSoon(force: true);
        }
        _activity.Add("player", "info", $"{name} joined");
        Joined?.Invoke(name);
    }

    private void OnLeave(string name)
    {
        TimeSpan? session = null;
        lock (_gate)
        {
            if (_online.TryGetValue(name, out var since)) session = DateTimeOffset.Now - since;
            EndSession(name);
        }
        _activity.Add("player", "info", $"{name} left" + (session is TimeSpan s ? $" after {(s.TotalHours >= 1 ? $"{s.TotalHours:0.0} h" : $"{s.TotalMinutes:0} min")}" : ""));
    }

    private void EndSession(string name)
    {
        if (!_online.Remove(name, out var since)) return;
        var r = Rec(name);
        r.TotalSeconds += (DateTimeOffset.Now - since).TotalSeconds;
        r.LastSeen = DateTimeOffset.Now;
        SaveSoon(force: true);
    }

    private void SaveSoon(bool force = false)
    {
        if (!force && DateTime.UtcNow - _lastSave < TimeSpan.FromMinutes(2)) return;
        _lastSave = DateTime.UtcNow;
        try { JsonFile.Save(_path, _records); } catch (Exception ex) { Console.Error.WriteLine($"players save: {ex.Message}"); }
    }

    /// <summary>Called every few seconds by the monitor. Returns false if RCON was unavailable.</summary>
    public async Task<bool> ReconcileAsync(CancellationToken ct)
    {
        var resp = await _rcon.TrySendAsync("list", ct);
        if (resp == null) return false;
        var m = ListRx().Match(resp);
        if (!m.Success) return false;
        MaxPlayers = int.Parse(m.Groups[2].Value);
        var names = m.Groups[3].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => Regex.Replace(n, @"\s*\(.*\)$", "")) // "name (uuid)" variant of list
            .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var n in names.Where(n => !_online.ContainsKey(n)))
            {
                _online[n] = DateTimeOffset.Now;
                var r = Rec(n);
                r.Sessions++;
                r.LastSeen = DateTimeOffset.Now;
            }
            foreach (var n in _online.Keys.Where(n => !names.Contains(n)).ToList()) EndSession(n);
            foreach (var n in _online.Keys) Rec(n).LastSeen = DateTimeOffset.Now;
            SaveSoon();
        }
        return true;
    }

    public void ServerStopped()
    {
        lock (_gate) foreach (var n in _online.Keys.ToList()) EndSession(n);
    }

    public PlayersDto Get()
    {
        var dir = _cfg.ServerDir;
        var ops = ReadList(Path.Combine(dir, "ops.json"));
        var wl = ReadList(Path.Combine(dir, "whitelist.json"));
        var bans = ReadList(Path.Combine(dir, "banned-players.json"));
        var cache = ReadList(Path.Combine(dir, "usercache.json"));
        var props = PropertiesFile.Load(Path.Combine(dir, "server.properties"));

        var result = new Dictionary<string, PlayerInfo>(StringComparer.OrdinalIgnoreCase);
        PlayerInfo P(string name)
        {
            if (!result.TryGetValue(name, out var p)) result[name] = p = new PlayerInfo { Name = name };
            return p;
        }

        foreach (var e in cache) { var p = P(e.Name); p.Uuid ??= e.Uuid; }
        lock (_gate)
        {
            foreach (var r in _records.Values)
            {
                var p = P(r.Name);
                p.FirstSeen = r.FirstSeen;
                p.LastSeen = r.LastSeen;
                p.Sessions = r.Sessions;
                p.PlaytimeHours = r.TotalSeconds / 3600.0;
            }
            foreach (var (n, since) in _online)
            {
                var p = P(n);
                p.Online = true;
                p.SessionStart = since;
                p.PlaytimeHours += (DateTimeOffset.Now - since).TotalHours;
            }
        }
        foreach (var e in ops) { var p = P(e.Name); p.OpLevel = e.Level ?? 4; p.Uuid ??= e.Uuid; }
        foreach (var e in wl) { var p = P(e.Name); p.Whitelisted = true; p.Uuid ??= e.Uuid; }
        foreach (var e in bans) { var p = P(e.Name); p.Banned = true; p.BanReason = e.Reason; p.Uuid ??= e.Uuid; }
        foreach (var p in result.Values)
            p.IsBedrock = p.Name.StartsWith('.') || (p.Uuid?.StartsWith("00000000-0000-0000-") ?? false);

        List<ChatLine> events;
        lock (_gate) events = _events.Reverse().Take(200).ToList();

        return new PlayersDto
        {
            Players = result.Values.OrderByDescending(p => p.Online).ThenByDescending(p => p.LastSeen).ThenBy(p => p.Name).ToList(),
            WhitelistEnabled = props.Get("white-list") == "true",
            RecentEvents = events,
        };
    }

    private record ListEntry(string Name, string? Uuid, int? Level, string? Reason);

    private static List<ListEntry> ReadList(string path)
    {
        var list = new List<ListEntry>();
        try
        {
            if (!File.Exists(path)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var name = e.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrEmpty(name)) continue;
                list.Add(new ListEntry(name,
                    e.TryGetProperty("uuid", out var u) ? u.GetString() : null,
                    e.TryGetProperty("level", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt32() : null,
                    e.TryGetProperty("reason", out var r) ? r.GetString() : null));
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"read {path}: {ex.Message}"); }
        return list;
    }

    public async Task<CommandResult> ActionAsync(PlayerActionRequest req, CancellationToken ct)
    {
        var name = req.Name.Trim();
        var needsName = req.Action is not ("whitelist-on" or "whitelist-off" or "say");
        if (needsName && !NameRx().IsMatch(name))
            return new CommandResult { Ok = false, Error = "Invalid player name" };
        var arg = (req.Arg ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();

        string? cmd = req.Action switch
        {
            "op" => $"op {name}",
            "deop" => $"deop {name}",
            "kick" => arg.Length > 0 ? $"kick {name} {arg}" : $"kick {name}",
            "ban" => arg.Length > 0 ? $"ban {name} {arg}" : $"ban {name}",
            "pardon" => $"pardon {name}",
            "whitelist-add" => $"whitelist add {name}",
            "whitelist-remove" => $"whitelist remove {name}",
            "whitelist-on" => "whitelist on",
            "whitelist-off" => "whitelist off",
            "gamemode" when arg is "survival" or "creative" or "adventure" or "spectator" => $"gamemode {arg} {name}",
            "msg" when arg.Length > 0 => $"tell {name} {arg}",
            "say" when arg.Length > 0 => $"say {arg}",
            _ => null,
        };
        if (cmd == null) return new CommandResult { Ok = false, Error = $"Unknown or incomplete action '{req.Action}'" };

        _console.Add("> " + cmd, "command");
        try
        {
            var output = await _rcon.SendAsync(cmd, ct);
            if (output.Length > 0) _console.Add(output, "response");
            if (req.Action is not ("msg" or "say"))
                _activity.Add("player", req.Action is "ban" or "kick" ? "warn" : "info", $"{req.Action} {name}".Trim(), string.IsNullOrWhiteSpace(output) ? null : output);
            return new CommandResult { Ok = true, Output = output };
        }
        catch (Exception ex)
        {
            _console.Error(ex.Message);
            return new CommandResult { Ok = false, Error = "Server must be running with RCON available: " + ex.Message };
        }
    }

    public void Flush() { lock (_gate) SaveSoon(force: true); }

    // ======================================================================= player profile

    private string WorldDir => Path.Combine(_cfg.ServerDir,
        PropertiesFile.Load(Path.Combine(_cfg.ServerDir, "server.properties")).Get("level-name") ?? "world");

    /// <summary>First existing path among the 26.x layout (world/players/...) and the legacy one.</summary>
    private string? FindPlayerFile(string uuid, params string[] relDirsAndExt)
    {
        for (var i = 0; i + 1 < relDirsAndExt.Length; i += 2)
        {
            var p = Path.Combine(WorldDir, relDirsAndExt[i], uuid + relDirsAndExt[i + 1]);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    [GeneratedRegex(@"\[\s*(-?[\d.E\-]+)d?,\s*(-?[\d.E\-]+)d?,\s*(-?[\d.E\-]+)d?\s*\]")]
    private static partial Regex PosRx();
    [GeneratedRegex(@"""([a-z0-9_.\-]+:[a-z0-9_./\-]+)""")]
    private static partial Regex DimRx();

    private static string Pretty(string id) => id.StartsWith("minecraft:") ? id[10..].Replace('_', ' ') : id;

    public async Task<PlayerDetails> GetDetailsAsync(string name, CancellationToken ct)
    {
        if (!NameRx().IsMatch(name)) throw new ArgumentException("Invalid player name");
        var dto = Get();
        var p = dto.Players.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException($"Unknown player {name}");
        var d = new PlayerDetails { Name = p.Name, Uuid = p.Uuid, Online = p.Online };
        if (p.Uuid is not string uuid) return d;

        // ---- statistics
        var statsPath = FindPlayerFile(uuid, "players/stats", ".json", "stats", ".json");
        if (statsPath != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(statsPath));
                if (doc.RootElement.TryGetProperty("stats", out var stats))
                {
                    d.HasStats = true;
                    Dictionary<string, long> Cat(string key)
                    {
                        var r = new Dictionary<string, long>();
                        if (stats.TryGetProperty(key, out var c) && c.ValueKind == JsonValueKind.Object)
                            foreach (var e in c.EnumerateObject())
                                if (e.Value.TryGetInt64(out var v)) r[e.Name] = v;
                        return r;
                    }
                    var custom = Cat("minecraft:custom");
                    long C(string k) => custom.GetValueOrDefault("minecraft:" + k);
                    d.PlayHours = Math.Round((C("play_time") > 0 ? C("play_time") : C("play_one_minute")) / 20.0 / 3600, 2);
                    d.Deaths = C("deaths");
                    d.MobKills = C("mob_kills");
                    d.PlayerKills = C("player_kills");
                    d.Jumps = C("jump");
                    d.DamageDealt = Math.Round(C("damage_dealt") / 20.0, 1); // tenths of half-hearts -> hearts
                    d.DamageTaken = Math.Round(C("damage_taken") / 20.0, 1);
                    d.DistanceKm = Math.Round(custom.Where(kv => kv.Key.EndsWith("_one_cm") && !kv.Key.Contains("fall")).Sum(kv => kv.Value) / 100_000.0, 2);
                    var mined = Cat("minecraft:mined");
                    d.BlocksMined = mined.Values.Sum();
                    d.ItemsCrafted = Cat("minecraft:crafted").Values.Sum();
                    List<NamedCount> Top(Dictionary<string, long> c) =>
                        c.OrderByDescending(kv => kv.Value).Take(6).Select(kv => new NamedCount { Name = Pretty(kv.Key), Count = kv.Value }).ToList();
                    d.TopMined = Top(mined);
                    d.TopKilled = Top(Cat("minecraft:killed"));
                    d.TopUsed = Top(Cat("minecraft:used"));
                    d.KilledBy = Top(Cat("minecraft:killed_by"));
                }
            }
            catch (Exception ex) { Console.Error.WriteLine($"stats {uuid}: {ex.Message}"); }
        }

        // ---- advancements (real ones, not recipe unlocks)
        var advPath = FindPlayerFile(uuid, "players/advancements", ".json", "advancements", ".json");
        if (advPath != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(advPath));
                d.Advancements = doc.RootElement.EnumerateObject().Count(e =>
                    !e.Name.Contains(":recipes/") && e.Value.ValueKind == JsonValueKind.Object &&
                    e.Value.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True);
            }
            catch { }
        }

        // ---- saved player data (.dat)
        var datPath = FindPlayerFile(uuid, "players/data", ".dat", "playerdata", ".dat");
        if (datPath != null)
        {
            try
            {
                var nbt = Nbt.ReadFile(datPath);
                d.DataSavedAt = File.GetLastWriteTime(datPath);
                if (nbt.GetValueOrDefault("Pos") is List<object?> pos && pos.Count == 3)
                    d.Position = pos.Select(v => Math.Round(Nbt.AsDouble(v) ?? 0, 1)).ToArray();
                d.Dimension = nbt.GetValueOrDefault("Dimension") as string;
                d.Health = Nbt.AsDouble(nbt.GetValueOrDefault("Health")) is double h ? Math.Round(h, 1) : null;
                d.FoodLevel = Nbt.AsInt(nbt.GetValueOrDefault("foodLevel"));
                d.XpLevel = Nbt.AsInt(nbt.GetValueOrDefault("XpLevel"));
                d.GameMode = Nbt.AsInt(nbt.GetValueOrDefault("playerGameType")) switch
                {
                    0 => "survival", 1 => "creative", 2 => "adventure", 3 => "spectator", _ => null,
                };
            }
            catch (Exception ex) { Console.Error.WriteLine($"playerdata {uuid}: {ex.Message}"); }
        }

        // ---- live position for online players
        if (p.Online)
        {
            var pos = await _rcon.TrySendAsync($"data get entity {p.Name} Pos", ct);
            var m = pos != null ? PosRx().Match(pos) : Match.Empty;
            if (m.Success)
                d.Position = new[] { 1, 2, 3 }.Select(i => Math.Round(double.Parse(m.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture), 1)).ToArray();
            var dim = await _rcon.TrySendAsync($"data get entity {p.Name} Dimension", ct);
            var dm = dim != null ? DimRx().Match(dim) : Match.Empty;
            if (dm.Success) d.Dimension = dm.Groups[1].Value;
            d.DataSavedAt = DateTimeOffset.Now;
        }
        return d;
    }
}
