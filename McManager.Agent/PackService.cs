using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Packs (agent 2.4): the active world's data packs, the server resource pack offered to Java players,
/// and Geyser's resource packs for Bedrock players.
///
/// Data packs live in &lt;world&gt;/datapacks. On/off goes through /datapack while the server runs (it
/// applies at once and the game stores it in level.dat); with the server stopped the switches are
/// read-only, since editing level.dat by hand risks the world. Adding or removing a pack while the
/// server runs is followed by /reload, which picks up new packs and drops missing ones.
///
/// Packs come from Modrinth (matched by file hash) or Vanilla Tweaks (matched by its file names,
/// "armor statues v2.8.24 (MC 26.3).zip"); both can be searched, installed and updated. Updates go
/// through the normal update plans (UpdateService): staged on a copy, test-booted, approved, applied.
///
/// The resource pack file is served by the minecraft-packs web service from &lt;server&gt;/www; the
/// server.properties resource-pack URL points at it. Replacing the pack rewrites the checksum and the
/// pack id (so players download the new one) and applies on the next restart.
/// </summary>
public partial class PackService
{
    private readonly AgentConfig _cfg;
    private readonly Modrinth _mr;
    private readonly ModService _mods;
    private readonly RconClient _rcon;
    private readonly ServerControl _server;
    private readonly ConsoleLog _console;
    private readonly ActivityLog _activity;
    private readonly FileService _files;
    private static readonly HttpClient _vt = CreateVt();
    private static HttpClient CreateVt()
    {
        var h = new HttpClient { BaseAddress = new Uri("https://vanillatweaks.net/"), Timeout = TimeSpan.FromSeconds(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("mcmanager-agent/1.0 (self-hosted Minecraft server manager)");
        return h;
    }
    private DateTimeOffset? _resourceChangedAt;

    public PackService(AgentConfig cfg, Modrinth mr, ModService mods, RconClient rcon, ServerControl server, ConsoleLog console,
        ActivityLog activity, FileService files)
    {
        _cfg = cfg; _mr = mr; _mods = mods; _rcon = rcon; _server = server; _console = console; _activity = activity; _files = files;
    }

    private PropertiesFile Props() => PropertiesFile.Load(Path.Combine(_cfg.ServerDir, "server.properties"));
    public string LevelName => Props().Get("level-name") ?? "world";
    public string DatapacksDir => Path.Combine(_cfg.ServerDir, LevelName, "datapacks");
    private string WebDir => Path.Combine(_cfg.ServerDir, "www");
    private string GeyserDir => Path.Combine(_cfg.ServerDir, "config", "Geyser-Fabric");
    private string BedrockDir => Path.Combine(GeyserDir, "packs");
    /// <summary>The server is up and has finished starting, so /datapack and /reload work.</summary>
    public bool Live => _server.IsUp && _console.DoneSinceStart;

    public async Task<PacksDto> GetAsync(CancellationToken ct) => new()
    {
        World = LevelName,
        ServerRunning = Live,
        Datapacks = await DatapacksAsync(ct),
        ResourcePack = ResourceInfo(),
        GeyserInstalled = Directory.Exists(GeyserDir),
        BedrockPacks = BedrockPacks(),
        MobVolume = MobVolume(),
    };

    // ===================================================================== data packs

    public record LocalPack(string Path, DatapackInfo Info, string? Sha1, string? VtName, string? VtVersion, string? VtMc);

    [GeneratedRegex(@"^(?<name>.+?) v(?<ver>\d+(?:\.\d+)+) \(MC (?<mc>[^)]+)\)\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex VtNameRx();

    [GeneratedRegex(@"^(?<name>.+?)[ _-]+v?(?<ver>\d+(?:\.\d+)+[\w.+-]*)$")]
    private static partial Regex VersionTailRx();

    /// <summary>The packs in the active world's datapacks folder (no network).</summary>
    public List<LocalPack> ScanLocal(string? dir = null)
    {
        dir ??= DatapacksDir;
        var list = new List<LocalPack>();
        if (!Directory.Exists(dir)) return list;
        foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var isDir = e is DirectoryInfo;
            if (!isDir && !e.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (isDir && !File.Exists(Path.Combine(e.FullName, "pack.mcmeta"))) continue;
            var info = new DatapackInfo { FileName = e.Name, IsFolder = isDir };
            string? sha1 = null, vtName = null, vtVer = null, vtMc = null;
            if (e is FileInfo f)
            {
                info.SizeBytes = f.Length;
                sha1 = Sha1Of(f.FullName);
                var vt = VtNameRx().Match(f.Name);
                if (vt.Success) { vtName = vt.Groups["name"].Value; vtVer = vt.Groups["ver"].Value; vtMc = vt.Groups["mc"].Value; }
            }
            else info.SizeBytes = DirSize((DirectoryInfo)e);
            info.Description = ReadDescription(e.FullName, isDir);
            if (vtName != null)
            {
                info.Name = Title(vtName);
                info.Version = vtVer;
                // Vanilla Tweaks writes "vanillatweaks.net" into every pack's description.
                if (info.Description?.Contains("vanillatweaks.net", StringComparison.OrdinalIgnoreCase) == true || info.Description == null)
                    info.Source = "vanillatweaks";
                else vtName = null;
                if (info.Description != null) info.Description = info.Description.Replace("vanillatweaks.net", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (string.Equals(info.Description, info.Name, StringComparison.OrdinalIgnoreCase)) info.Description = null;
            }
            else
            {
                var bare = isDir ? e.Name : Path.GetFileNameWithoutExtension(e.Name);
                var m = VersionTailRx().Match(bare);
                info.Name = Title((m.Success ? m.Groups["name"].Value : bare).Replace('_', ' ').Replace('-', ' ').Trim());
                info.Version = m.Success ? m.Groups["ver"].Value : null;
            }
            if (info.Description != null)
            {
                info.Description = info.Description.Replace("vanillatweaks.net", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (info.Description.Length == 0) info.Description = null;
            }
            list.Add(new LocalPack(e.FullName, info, sha1, vtName, vtVer, vtMc));
        }
        return list;
    }

    private readonly Dictionary<string, (Modrinth.MrVersion V, Modrinth.MrProject? P, DateTime At)> _mrCache = new();

    /// <summary>The data packs with their on/off state and (cached) Modrinth identity.</summary>
    public async Task<List<DatapackInfo>> DatapacksAsync(CancellationToken ct)
    {
        var local = ScanLocal();
        var (enabled, disabled) = await SelectionAsync(ct);
        foreach (var p in local)
        {
            var id = "file/" + p.Info.FileName;
            // Packs the world hasn't seen yet are turned on when the server next starts (or /reload).
            p.Info.Enabled = enabled != null ? enabled.Contains(id) : !disabled.Contains(id);
        }
        try { await IdentifyAsync(local, ct); } catch (Exception ex) { _console.Error($"Packs: Modrinth lookup failed: {ex.Message}"); }
        // Vanilla Tweaks packs only carry their own name inside: take the description from its catalog.
        if (local.Any(p => p.VtName != null))
            try
            {
                var cat = await VtCatalogAsync(local.First(p => p.VtMc != null).VtMc!, ct);
                var byName = cat?.SelectMany(c => c.Packs).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                foreach (var p in local.Where(p => p.VtName != null))
                    if (byName != null && byName.TryGetValue(p.VtName!, out var x))
                    {
                        p.Info.Name = x.Display;
                        if (string.IsNullOrEmpty(p.Info.Description)) p.Info.Description = x.Description;
                    }
            }
            catch (Exception ex) { _console.Error($"Packs: Vanilla Tweaks lookup failed: {ex.Message}"); }
        return local.Select(p => p.Info).ToList();
    }

    private async Task IdentifyAsync(List<LocalPack> local, CancellationToken ct)
    {
        var need = local.Where(p => p.Sha1 != null && p.Info.Source == null).ToList();
        var unknown = need.Where(p => { lock (_mrCache) return !_mrCache.TryGetValue(p.Sha1!, out var c) || DateTime.UtcNow - c.At > TimeSpan.FromHours(6); })
            .Select(p => p.Sha1!).ToList();
        if (unknown.Count > 0)
        {
            var found = await _mr.VersionsFromHashesAsync(unknown, ct);
            var projects = (await _mr.ProjectsAsync(found.Values.Select(v => v.ProjectId), ct)).ToDictionary(p => p.Id);
            lock (_mrCache)
                foreach (var h in unknown)
                    _mrCache[h] = found.TryGetValue(h, out var v) ? (v, projects.GetValueOrDefault(v.ProjectId), DateTime.UtcNow) : (null!, null, DateTime.UtcNow);
        }
        foreach (var p in need)
        {
            (Modrinth.MrVersion V, Modrinth.MrProject? P, DateTime At) c;
            lock (_mrCache) if (!_mrCache.TryGetValue(p.Sha1!, out c)) continue;
            if (c.V == null) continue;
            p.Info.Source = "modrinth";
            p.Info.ModrinthProjectId = c.V.ProjectId;
            p.Info.Version = c.V.VersionNumber;
            if (c.P != null) { p.Info.Name = c.P.Title; p.Info.ModrinthSlug = c.P.Slug; p.Info.IconUrl = c.P.IconUrl; }
        }
    }

    /// <summary>Enabled packs from the running server (null when it isn't up), and the disabled ones from level.dat.</summary>
    private async Task<(HashSet<string>? Enabled, HashSet<string> Disabled)> SelectionAsync(CancellationToken ct)
    {
        var (datEnabled, datDisabled) = FromLevelDat();
        _ = datEnabled;
        if (!Live) return (null, datDisabled);
        var reply = await _rcon.TrySendAsync("datapack list enabled", ct);
        if (reply == null) return (null, datDisabled);
        var on = PackIdRx().Matches(reply).Select(m => m.Groups[1].Value).ToHashSet();
        return (on, datDisabled);
    }

    // "[file/armor statues v2.8.24 (MC 26.3).zip (world)]"
    [GeneratedRegex(@"\[(file/.+?) \(world\)\]")]
    private static partial Regex PackIdRx();

    private (HashSet<string> Enabled, HashSet<string> Disabled) FromLevelDat()
    {
        var on = new HashSet<string>(); var off = new HashSet<string>();
        try
        {
            var dat = Path.Combine(_cfg.ServerDir, LevelName, "level.dat");
            if (!File.Exists(dat)) return (on, off);
            var root = Nbt.ReadFile(dat);
            foreach (var (key, set) in new[] { ("Enabled", on), ("Disabled", off) })
                if (Nbt.Get(root, "Data", "DataPacks", key) is IEnumerable<object?> xs)
                    foreach (var x in xs) if (x is string s) set.Add(s);
        }
        catch (Exception ex) { _console.Error($"Packs: couldn't read level.dat: {ex.Message}"); }
        return (on, off);
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private string CheckPackName(string fileName)
    {
        var name = Path.GetFileName(fileName ?? "");
        if (name.Length == 0 || name.Length > 160 || name.Contains('\0') || name is "." or "..") throw new ArgumentException("Invalid pack name");
        return name;
    }

    public async Task<string> ToggleAsync(DatapackToggleRequest req, CancellationToken ct)
    {
        var name = CheckPackName(req.FileName);
        if (!ScanLocal().Any(p => p.Info.FileName == name)) throw new FileNotFoundException("That data pack isn't in the world's datapacks folder");
        if (!Live) throw new InvalidOperationException("Start the server to turn data packs on or off (it's done in-game with /datapack)");
        var reply = await _rcon.SendAsync($"datapack {(req.Enabled ? "enable" : "disable")} {Quote("file/" + name)}", ct);
        if (reply.Contains("Unknown", StringComparison.OrdinalIgnoreCase) || reply.Contains("not enabled", StringComparison.OrdinalIgnoreCase) && req.Enabled)
            throw new InvalidOperationException(reply.Trim());
        _activity.Add("world", "info", $"Data pack {(req.Enabled ? "turned on" : "turned off")}: {name}");
        return reply.Trim();
    }

    /// <summary>Adds an uploaded data pack (.zip with pack.mcmeta) to the active world.</summary>
    public async Task<string> AddDatapackAsync(string fileName, Stream body, CancellationToken ct)
    {
        var name = CheckPackName(fileName);
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Data packs must be .zip files");
        Directory.CreateDirectory(DatapacksDir);
        var tmp = Path.Combine(DatapacksDir, name + ".mcm-upload");
        await SaveLimitedAsync(body, tmp, ct);
        if (!ZipHas(tmp, "pack.mcmeta")) { File.Delete(tmp); throw new InvalidOperationException($"{name} isn't a data pack (no pack.mcmeta inside)"); }
        return await PlaceDatapackAsync(tmp, name, ct);
    }

    private async Task<string> PlaceDatapackAsync(string tmp, string name, CancellationToken ct)
    {
        var dest = Path.Combine(DatapacksDir, name);
        if (File.Exists(dest)) _files.Trash(dest);
        File.Move(tmp, dest);
        _activity.Add("world", "info", $"Data pack added: {name}");
        if (Live) await _rcon.TrySendAsync("reload", ct);
        return name;
    }

    public async Task RemoveDatapackAsync(string fileName, CancellationToken ct)
    {
        var name = CheckPackName(fileName);
        var path = Path.Combine(DatapacksDir, name);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("That data pack isn't in the world's datapacks folder");
        if (Live) await _rcon.TrySendAsync($"datapack disable {Quote("file/" + name)}", ct);
        _files.Trash(path);
        _activity.Add("world", "warn", $"Data pack removed: {name} (kept in the trash for 7 days)");
        if (Live) await _rcon.TrySendAsync("reload", ct);
    }

    // ---- search + install (Modrinth and Vanilla Tweaks)

    public async Task<List<ModSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var (mc, _) = _mods.InstalledVersions();
        var hits = new List<ModSearchHit>();
        var q = query.Trim();
        try
        {
            var cat = await VtCatalogAsync(mc, ct);
            if (cat != null)
                hits.AddRange(cat.SelectMany(c => c.Packs.Select(p => (c.Category, p)))
                    .Where(x => q.Length == 0 || x.p.Display.Contains(q, StringComparison.OrdinalIgnoreCase) || x.p.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Take(15)
                    .Select(x => new ModSearchHit
                    {
                        ProjectId = $"vt:{x.Category}|{x.p.Name}", Slug = x.p.Name, Title = x.p.Display, Description = x.p.Description,
                        Source = "vanillatweaks", CompatibleWithCurrent = true,
                    }));
        }
        catch (Exception ex) { _console.Error($"Packs: Vanilla Tweaks search failed: {ex.Message}"); }
        foreach (var h in await _mr.SearchAsync(q, mc, ct, projectType: "datapack"))
            hits.Add(new ModSearchHit
            {
                ProjectId = h.ProjectId, Slug = h.Slug, Title = h.Title, Description = h.Description, Downloads = h.Downloads,
                IconUrl = h.IconUrl, Source = "modrinth", CompatibleWithCurrent = h.Versions.Contains(mc),
            });
        return hits;
    }

    public async Task<string> InstallAsync(string project, CancellationToken ct)
    {
        var (mc, _) = _mods.InstalledVersions();
        Directory.CreateDirectory(DatapacksDir);
        if (project.StartsWith("vt:"))
        {
            var (category, name) = SplitVt(project);
            var (bytes, file) = await VtDownloadAsync(category, name, mc, ct);
            var tmp = Path.Combine(DatapacksDir, file + ".mcm-upload");
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            // Same pack, older version already there: replace it rather than run both.
            foreach (var old in ScanLocal().Where(p => p.VtName != null && p.VtName.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Info.FileName != file))
                _files.Trash(old.Path);
            return await PlaceDatapackAsync(tmp, file, ct);
        }
        var proj = await _mr.ProjectAsync(project, ct) ?? throw new FileNotFoundException("Not found on Modrinth");
        var v = _mods.PickVersion(await _mr.ProjectVersionsAsync(proj.Id, "datapack", mc, ct), allowBetaFallback: true)
                ?? throw new InvalidOperationException($"{proj.Title} has no data pack for Minecraft {mc}");
        var f = v.PrimaryFile ?? throw new InvalidOperationException($"{proj.Title} {v.VersionNumber} has no files");
        var fileName = CheckPackName(f.Filename);
        var tmp2 = Path.Combine(DatapacksDir, fileName + ".mcm-upload");
        await _mods.DownloadVerifiedAsync(f, tmp2, ct);
        if (!ZipHas(tmp2, "pack.mcmeta")) { File.Delete(tmp2); throw new InvalidOperationException($"{proj.Title} isn't a data pack zip"); }
        return await PlaceDatapackAsync(tmp2, fileName, ct);
    }

    private static (string Category, string Name) SplitVt(string project)
    {
        var parts = project[3..].Split('|', 2);
        if (parts.Length != 2) throw new ArgumentException("Bad Vanilla Tweaks pack id");
        return (parts[0], parts[1]);
    }

    // ---- Vanilla Tweaks API

    public class VtPack
    {
        public string Name { get; set; } = "";
        public string Display { get; set; } = "";
        public string Version { get; set; } = "";
        public string Description { get; set; } = "";
    }
    public class VtCategory
    {
        public string Category { get; set; } = "";
        public List<VtPack> Packs { get; set; } = new();
    }
    private class VtCatalogFile { public List<VtCategory> Categories { get; set; } = new(); }

    private readonly Dictionary<string, (List<VtCategory>? Cat, DateTime At)> _vtCache = new();

    /// <summary>Vanilla Tweaks' data pack list for a Minecraft version, or null when it doesn't support that version (yet).</summary>
    public async Task<List<VtCategory>?> VtCatalogAsync(string mc, CancellationToken ct)
    {
        lock (_vtCache) if (_vtCache.TryGetValue(mc, out var c) && DateTime.UtcNow - c.At < TimeSpan.FromHours(6)) return c.Cat;
        using var resp = await _vt.GetAsync($"assets/resources/json/{Uri.EscapeDataString(mc)}/dpcategories.json", ct);
        List<VtCategory>? cat = null;
        if (resp.IsSuccessStatusCode)
        {
            var file = await resp.Content.ReadFromJsonAsync<VtCatalogFile>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct);
            cat = file?.Categories;
        }
        else if (resp.StatusCode != System.Net.HttpStatusCode.NotFound) resp.EnsureSuccessStatusCode();
        lock (_vtCache) _vtCache[mc] = (cat, DateTime.UtcNow);
        return cat;
    }

    /// <summary>Downloads one Vanilla Tweaks data pack: (zip bytes, its file name).</summary>
    public static async Task<(byte[] Bytes, string FileName)> VtDownloadAsync(string category, string name, string mc, CancellationToken ct)
    {
        var packs = new JsonObject { [category] = new JsonArray(name) };
        using var resp = await _vt.PostAsync("assets/server/zipdatapacks.php", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["packs"] = packs.ToJsonString(), ["version"] = mc,
        }), ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (doc.RootElement.GetProperty("status").GetString() != "success" || doc.RootElement.GetProperty("link").GetString() is not { } link)
            throw new IOException($"Vanilla Tweaks couldn't build {name} for Minecraft {mc}");
        var bundle = await _vt.GetByteArrayAsync(link.TrimStart('/'), ct);
        // The download is a zip holding the pack zip ("armor statues v2.8.24 (MC 26.3).zip").
        using var zip = new ZipArchive(new MemoryStream(bundle), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !e.FullName.Contains('/'))
                    ?? throw new IOException("Unexpected Vanilla Tweaks download");
        using var ms = new MemoryStream();
        await using (var s = entry.Open()) await s.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        using (var inner = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            if (inner.GetEntry("pack.mcmeta") == null) throw new IOException($"{entry.Name} isn't a data pack");
        var file = Path.GetFileName(entry.Name);
        if (file.Length == 0 || file.Length > 160) throw new IOException("Unexpected Vanilla Tweaks file name");
        return (bytes, file);
    }

    // ---- updates (used by UpdateService when it builds a plan)

    /// <summary>Adds one change per data pack to an update plan (status update/current/incompatible/unknown/disabled).</summary>
    public async Task AddPlanChangesAsync(UpdatePlanDto plan, bool allowUnverified, CancellationToken ct)
    {
        var upgrade = plan.ToMc != plan.FromMc;
        var local = ScanLocal();
        if (local.Count == 0) return;
        var (enabled, disabled) = await SelectionAsync(ct);
        await IdentifyAsync(local, ct);
        List<VtCategory>? vt = null;
        if (local.Any(p => p.VtName != null)) vt = await VtCatalogAsync(plan.ToMc, ct);

        foreach (var p in local)
        {
            var c = new ModChange
            {
                Kind = "datapack", FileName = p.Info.FileName, Name = $"{p.Info.Name} (data pack)",
                ModId = p.Info.ModrinthProjectId ?? p.VtName ?? p.Info.FileName,
                FromVersion = p.Info.Version ?? "", ToVersion = p.Info.Version ?? "",
            };
            plan.Changes.Add(c);
            var id = "file/" + p.Info.FileName;
            if (enabled != null ? !enabled.Contains(id) : disabled.Contains(id)) { c.Status = "disabled"; c.Note = "Turned off - not checked and left as is"; continue; }

            if (p.VtName != null)
            {
                var hit = vt?.SelectMany(cat => cat.Packs.Select(x => (cat.Category, x))).FirstOrDefault(x => x.x.Name.Equals(p.VtName, StringComparison.OrdinalIgnoreCase));
                if (hit is not { } h || h.x == null)
                {
                    Unverified(c, upgrade ? $"Vanilla Tweaks has no {p.Info.Name} for Minecraft {plan.ToMc} yet" : "No longer listed on Vanilla Tweaks; keeping it");
                    continue;
                }
                if (!upgrade && string.Equals(h.x.Version, p.VtVersion, StringComparison.OrdinalIgnoreCase) && p.VtMc == plan.ToMc) { c.Status = "current"; c.Note = "Up to date"; continue; }
                c.Status = "update";
                c.ToVersion = h.x.Version;
                c.Url = $"vt:{h.Category}|{h.x.Name}";
                c.ChangelogUrl = "https://vanillatweaks.net/picker/datapacks/";
                c.Note = $"Vanilla Tweaks, for Minecraft {plan.ToMc}";
                continue;
            }

            if (p.Info.ModrinthProjectId != null)
            {
                var candidates = await _mr.ProjectVersionsAsync(p.Info.ModrinthProjectId, "datapack", plan.ToMc, ct);
                var pick = _mods.PickVersion(candidates);
                var file = pick?.PrimaryFile;
                if (pick == null || file == null) { Unverified(c, upgrade ? $"No data pack release for Minecraft {plan.ToMc} yet" : "No newer release on Modrinth; keeping it"); continue; }
                var sha1 = file.Hashes.GetValueOrDefault("sha1", "");
                if (sha1.Equals(p.Sha1, StringComparison.OrdinalIgnoreCase)) { c.Status = "current"; c.Note = "Up to date"; continue; }
                c.Status = "update";
                c.ToVersion = pick.VersionNumber;
                c.Url = file.Url; c.Sha1 = sha1; c.Sha512 = file.Hashes.GetValueOrDefault("sha512"); c.Size = file.Size;
                c.ToFileName = CheckPackName(file.Filename);
                c.Changelog = string.IsNullOrWhiteSpace(pick.Changelog) ? null : pick.Changelog.Length > 6000 ? pick.Changelog[..6000] + "\n..." : pick.Changelog;
                c.ChangelogUrl = $"https://modrinth.com/datapack/{p.Info.ModrinthSlug ?? p.Info.ModrinthProjectId}/version/{pick.Id}";
                c.Note = $"{pick.VersionType}, published {pick.DatePublished:yyyy-MM-dd}";
                continue;
            }

            Unverified(c, "Not from Modrinth or Vanilla Tweaks - can't be checked automatically");
        }

        // Data packs never block a plan: one that doesn't load just reports errors in the test boot
        // (which then fails the test), and a custom pack can't be checked anywhere.
        void Unverified(ModChange c, string why)
        {
            c.Status = upgrade ? "unknown" : "current";
            c.Note = upgrade ? why + "; relying on the test boot" : why;
            _ = allowUnverified;
        }
    }

    /// <summary>Downloads a planned data pack update into a datapacks folder (the staged world's), replacing the old file.</summary>
    public async Task StageChangeAsync(ModChange c, string datapacksDir, string mc, CancellationToken ct)
    {
        byte[] bytes; string file;
        if (c.Url!.StartsWith("vt:"))
        {
            var (category, name) = SplitVt(c.Url);
            (bytes, file) = await VtDownloadAsync(category, name, mc, ct);
        }
        else
        {
            file = c.ToFileName ?? c.FileName;
            var tmp = Path.Combine(datapacksDir, file + ".download-check");
            await _mods.DownloadVerifiedAsync(new Modrinth.MrFile
            {
                Url = c.Url, Filename = file,
                Hashes = new Dictionary<string, string> { ["sha1"] = c.Sha1 ?? "", ["sha512"] = c.Sha512 ?? "" }
                    .Where(kv => kv.Value.Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value),
            }, tmp, ct);
            bytes = await File.ReadAllBytesAsync(tmp, ct);
            File.Delete(tmp);
        }
        var old = Path.Combine(datapacksDir, c.FileName);
        if (File.Exists(old)) File.Delete(old); else if (Directory.Exists(old)) Directory.Delete(old, true);
        await File.WriteAllBytesAsync(Path.Combine(datapacksDir, file), bytes, ct);
        c.ToFileName = file;
    }

    // ===================================================================== resource pack (Java)

    public ResourcePackInfo ResourceInfo()
    {
        var props = Props();
        var info = new ResourcePackInfo
        {
            Url = props.Get("resource-pack") ?? "",
            Sha1Set = NullIfEmpty(props.Get("resource-pack-sha1")),
            Required = props.Get("require-resource-pack") == "true",
            Prompt = props.Get("resource-pack-prompt") ?? "",
        };
        try { lock (_stackGate) info.Packs = StackItems(LoadStack()); }
        catch (Exception ex) { _console.Error($"Packs: resource pack list: {ex.Message}"); }
        info.RestartNeeded = _resourceChangedAt != null && _server.IsUp && (_server.StartedAt == null || _server.StartedAt < _resourceChangedAt);
        if (info.Url.Length == 0) { info.Check = "none"; return info; }
        var local = LocalFileFor(info.Url);
        if (local == null) { info.Check = "external"; return info; }
        info.FileName = Path.GetFileName(local);
        if (!File.Exists(local)) { info.Check = "missing"; return info; }
        info.SizeBytes = new FileInfo(local).Length;
        info.Sha1Actual = Sha1Of(local);
        info.Check = info.Sha1Set == null || info.Sha1Set.Equals(info.Sha1Actual, StringComparison.OrdinalIgnoreCase) ? "ok" : "mismatch";
        return info;
    }

    /// <summary>The file in the www folder a pack URL points at ("http://host:8080/Pack.zip" -> www/Pack.zip), or null for other hosts.</summary>
    /// <summary>Host mode: McManager serves packs itself and writes their web address here ("http://ip:47803/packs/id/").</summary>
    private static string? HostPackBase()
    {
        var f = Path.Combine(AgentConfig.DataDir, "pack-base-url.txt");
        try { return File.Exists(f) && File.ReadAllText(f).Trim() is { Length: > 0 } b && b.EndsWith('/') ? b : null; } catch { return null; }
    }

    private string? LocalFileFor(string url)
    {
        if (HostPackBase() is { } hb)
        {
            // Any address McManager has used for this server (home network or public) points at www/.
            var at = url.IndexOf("/packs/", StringComparison.Ordinal);
            var tail = at < 0 ? null : url[(at + 7)..];
            var slash = tail?.IndexOf('/') ?? -1;
            if (slash > 0)
            {
                var n = Uri.UnescapeDataString(tail![(slash + 1)..]);
                if (n.Length > 0 && !n.Contains('/') && !n.Contains('\\') && !n.Contains("..")) return Path.Combine(WebDir, n);
            }
            if (hb.Length > 0 && !url.StartsWith(hb)) return null;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Port != 8080) return null;
        var name = Uri.UnescapeDataString(u.AbsolutePath.TrimStart('/'));
        if (name.Length == 0 || name.Contains('/') || name.Contains('\\') || name.Contains("..")) return null;
        return Path.Combine(WebDir, name);
    }

    public (string Path, string Name) ResourceDownload()
    {
        var local = LocalFileFor(Props().Get("resource-pack") ?? "");
        if (local == null || !File.Exists(local)) throw new FileNotFoundException("The resource pack file isn't on this server");
        return (local, Path.GetFileName(local));
    }

    public ResourcePackInfo ResourceSettings(ResourcePackSettingsRequest req)
    {
        var props = Props();
        if (req.Remove)
        {
            // "Stop offering": every pack in the list is turned off (they stay in the list).
            lock (_stackGate)
            {
                var st = LoadStack();
                foreach (var p in st.Packs) p.Enabled = false;
                Rebuild(st);
            }
            props = Props();
            _activity.Add("server", "warn", "Resource packs no longer offered (applies on the next restart)");
        }
        if (req.Required is bool r) props.Set("require-resource-pack", r ? "true" : "false");
        if (req.Prompt != null)
        {
            var prompt = req.Prompt.Replace("\r", "").Replace("\n", " ").Trim();
            if (prompt.Length > 200) throw new ArgumentException("Keep the message under 200 characters");
            props.Set("resource-pack-prompt", prompt);
        }
        props.Save();
        _resourceChangedAt = DateTimeOffset.Now;
        return ResourceInfo();
    }

    // ===================================================================== Bedrock packs (Geyser)

    public List<BedrockPackInfo> BedrockPacks()
    {
        var list = new List<BedrockPackInfo>();
        if (!Directory.Exists(BedrockDir)) return list;
        foreach (var f in new DirectoryInfo(BedrockDir).GetFiles().Where(f => f.Extension.ToLowerInvariant() is ".mcpack" or ".zip").OrderBy(f => f.Name))
        {
            var p = new BedrockPackInfo { FileName = f.Name, Name = Path.GetFileNameWithoutExtension(f.Name), SizeBytes = f.Length };
            try
            {
                using var zip = ZipFile.OpenRead(f.FullName);
                if (zip.GetEntry("manifest.json") is { } e)
                {
                    using var doc = JsonDocument.Parse(new StreamReader(e.Open()).ReadToEnd(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.TryGetProperty("header", out var h))
                    {
                        if (h.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } nm && !nm.StartsWith("pack.")) p.Name = nm;
                        if (h.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Array) p.Version = string.Join(".", v.EnumerateArray().Select(x => x.ToString()));
                    }
                }
            }
            catch { }
            list.Add(p);
        }
        return list;
    }

    public async Task<string> AddBedrockAsync(string fileName, Stream body, CancellationToken ct)
    {
        var name = CheckPackName(fileName);
        if (!(name.EndsWith(".mcpack", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Bedrock packs are .mcpack (or .zip) files");
        if (!Directory.Exists(GeyserDir)) throw new InvalidOperationException("Geyser isn't installed, so Bedrock players can't join");
        Directory.CreateDirectory(BedrockDir);
        var tmp = Path.Combine(BedrockDir, name + ".mcm-upload");
        await SaveLimitedAsync(body, tmp, ct);
        if (!ZipHas(tmp, "manifest.json")) { File.Delete(tmp); throw new InvalidOperationException($"{name} isn't a Bedrock pack (no manifest.json inside). Java packs don't work on Bedrock."); }
        var dest = Path.Combine(BedrockDir, name);
        if (File.Exists(dest)) _files.Trash(dest);
        File.Move(tmp, dest);
        _activity.Add("server", "info", $"Bedrock pack added: {name} (applies on the next restart)");
        return name;
    }

    public void RemoveBedrock(string fileName)
    {
        var path = Path.Combine(BedrockDir, CheckPackName(fileName));
        if (!File.Exists(path)) throw new FileNotFoundException("That pack isn't in Geyser's packs folder");
        _files.Trash(path);
        _activity.Add("server", "warn", $"Bedrock pack removed: {fileName} (applies on the next restart)");
    }

    // ===================================================================== helpers

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task SaveLimitedAsync(Stream body, string path, CancellationToken ct)
    {
        long total = 0;
        await using var fs = File.Create(path);
        var buf = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(buf, ct)) > 0)
        {
            total += n;
            if (total > FileService.MaxUploadBytes) { fs.Close(); File.Delete(path); throw new InvalidOperationException("Pack too large (max 250 MB)"); }
            await fs.WriteAsync(buf.AsMemory(0, n), ct);
        }
    }

    private static bool ZipHas(string path, string entry)
    {
        try { using var zip = ZipFile.OpenRead(path); return zip.GetEntry(entry) != null; }
        catch { return false; }
    }

    private static string Sha1Of(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
    }

    private static long DirSize(DirectoryInfo d)
    {
        try { return d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch { return 0; }
    }

    private static string Title(string s)
    {
        if (s.Any(char.IsUpper)) return s;
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>pack.description from pack.mcmeta: a string, a text component, or a list of them.</summary>
    public static string? ReadDescription(string path, bool isFolder)
    {
        try
        {
            string json;
            if (isFolder) json = File.ReadAllText(Path.Combine(path, "pack.mcmeta"));
            else
            {
                using var zip = ZipFile.OpenRead(path);
                var e = zip.GetEntry("pack.mcmeta");
                if (e == null) return null;
                using var r = new StreamReader(e.Open());
                json = r.ReadToEnd();
            }
            var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var text = Flatten(node?["pack"]?["description"]);
            text = FormatCodeRx().Replace(text, "").Replace("\r", "").Trim();
            text = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return text.Length == 0 ? null : text.Length > 300 ? text[..300] + "..." : text;
        }
        catch { return null; }
    }

    [GeneratedRegex("§.")]
    private static partial Regex FormatCodeRx();

    private static string Flatten(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v => v.TryGetValue<string>(out var s) ? s : v.ToString(),
        JsonArray a => string.Concat(a.Select(Flatten)),
        JsonObject o => Flatten(o["text"]) + Flatten(o["extra"]),
        _ => "",
    };
}
