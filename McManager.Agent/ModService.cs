using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Reads the mods folder (fabric.mod.json inside each jar), identifies each mod on Modrinth
/// (exact file hash first, then a user override, then "slug == mod id"), and handles
/// enable/disable/install. Also reports the installed Minecraft + Fabric loader versions.
/// </summary>
public class ModService
{
    private readonly AgentConfig _cfg;
    private readonly Modrinth _mr;
    private readonly SettingsStore _settings;
    private readonly ConsoleLog _console;

    // Built-in hints for mods whose Fabric mod id differs from their Modrinth slug.
    private static readonly Dictionary<string, string> KnownSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["geyser-fabric"] = "geyser",
        ["floodgate"] = "floodgate",
        ["adventure-platform-fabric"] = "adventure-platform-mod",
        ["voxyworldgenv3"] = "voxy-worldgen",
        ["moonrise"] = "moonrise-opt",
    };

    private record HashCacheEntry(long Size, DateTime Modified, string Sha1, string Sha512);
    private readonly Dictionary<string, HashCacheEntry> _hashCache = new();

    private record Identity(string? ProjectId, string? Slug, string? Title, string? IconUrl, string MatchedBy, string? VersionNumber, DateTime At);
    private readonly Dictionary<string, Identity> _identity = new(); // key: sha1 + "|" + override
    private readonly SemaphoreSlim _scanLock = new(1, 1);

    private readonly ActivityLog _activity;

    public ModService(AgentConfig cfg, Modrinth mr, SettingsStore settings, ConsoleLog console, ActivityLog activity)
    {
        _activity = activity;
        _cfg = cfg;
        _mr = mr;
        _settings = settings;
        _console = console;
    }

    public string ModsDir => Path.Combine(_cfg.ServerDir, "mods");
    public string LauncherPath => Path.Combine(_cfg.ServerDir, "fabric-server-launch.jar");

    // ---------------- versions ----------------

    public (string Mc, string Loader) InstalledVersions() => ReadInstallInfo(LauncherPath);

    public static (string Mc, string Loader) ReadInstallInfo(string launcherJar)
    {
        try
        {
            using var zip = ZipFile.OpenRead(launcherJar);
            var entry = zip.GetEntry("install.properties");
            if (entry == null) return ("?", "?");
            using var r = new StreamReader(entry.Open());
            string mc = "?", loader = "?";
            while (r.ReadLine() is { } line)
            {
                if (line.StartsWith("game-version=")) mc = line[13..].Trim();
                else if (line.StartsWith("fabric-loader-version=")) loader = line[22..].Trim();
            }
            return (mc, loader);
        }
        catch
        {
            return ("?", "?");
        }
    }

    // ---------------- scanning ----------------

    public class LocalMod
    {
        public string Path { get; set; } = "";
        public ModInfo Info { get; set; } = new();
        public string Sha512 { get; set; } = "";
        public bool HasFabricMeta { get; set; }
    }

    public List<LocalMod> ScanLocal(string? modsDir = null)
    {
        var dir = modsDir ?? ModsDir;
        var result = new List<LocalMod>();
        if (!Directory.Exists(dir)) return result;
        foreach (var f in new DirectoryInfo(dir).GetFiles()
                     .Where(f => f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.Name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var info = new ModInfo
            {
                FileName = f.Name,
                Enabled = f.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase),
                SizeBytes = f.Length,
                Modified = f.LastWriteTime,
                ModId = System.IO.Path.GetFileNameWithoutExtension(f.Name.Replace(".disabled", "")),
                Name = f.Name,
            };
            var hasMeta = false;
            try { hasMeta = ReadFabricMeta(f.FullName, info); }
            catch (Exception ex) { info.Description = $"(could not read fabric.mod.json: {ex.Message})"; }
            var (sha1, sha512) = Hash(f);
            info.Sha1 = sha1;
            info.Pinned = _settings.Current.PinnedMods.Contains(info.ModId, StringComparer.OrdinalIgnoreCase);
            result.Add(new LocalMod { Path = f.FullName, Info = info, Sha512 = sha512, HasFabricMeta = hasMeta });
        }
        return result;
    }

    private (string, string) Hash(FileInfo f)
    {
        lock (_hashCache)
        {
            if (_hashCache.TryGetValue(f.FullName, out var c) && c.Size == f.Length && c.Modified == f.LastWriteTimeUtc)
                return (c.Sha1, c.Sha512);
        }
        var bytes = File.ReadAllBytes(f.FullName);
        var sha1 = Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();
        var sha512 = Convert.ToHexString(SHA512.HashData(bytes)).ToLowerInvariant();
        lock (_hashCache) _hashCache[f.FullName] = new HashCacheEntry(f.Length, f.LastWriteTimeUtc, sha1, sha512);
        return (sha1, sha512);
    }

    private static bool ReadFabricMeta(string jar, ModInfo info)
    {
        using var zip = ZipFile.OpenRead(jar);
        var entry = zip.GetEntry("fabric.mod.json");
        if (entry == null) { info.Description = "(no fabric.mod.json - not a Fabric mod?)"; return false; }
        using var s = entry.Open();
        using var reader = new StreamReader(s);
        // Some mods ship fabric.mod.json with raw control characters (tabs/newlines) inside strings.
        var text = reader.ReadToEnd();
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.TryGetProperty("id", out var id)) info.ModId = id.GetString() ?? info.ModId;
        if (root.TryGetProperty("name", out var name)) info.Name = name.GetString() ?? info.ModId;
        if (root.TryGetProperty("version", out var ver)) info.Version = ver.GetString() ?? "";
        if (root.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String) info.Description = desc.GetString();
        if (root.TryGetProperty("environment", out var env)) info.Environment = env.GetString();
        if (root.TryGetProperty("depends", out var deps) && deps.ValueKind == JsonValueKind.Object &&
            deps.TryGetProperty("minecraft", out var mc))
        {
            info.MinecraftDependency = mc.ValueKind == JsonValueKind.Array
                ? string.Join(" || ", mc.EnumerateArray().Select(e => e.GetString()))
                : mc.GetString();
        }
        return true;
    }

    /// <summary>Hash of the live mods folder + launcher jar; used to detect changes between test and apply.</summary>
    public string LiveSignature()
    {
        var sb = new StringBuilder();
        foreach (var m in ScanLocal()) sb.Append(m.Info.FileName).Append(':').Append(m.Info.Sha1).Append('\n');
        if (File.Exists(LauncherPath)) sb.Append("launcher:").Append(Hash(new FileInfo(LauncherPath)).Item1);
        // The active world's data packs: an update tested against other packs isn't installed.
        var level = PropertiesFile.Load(System.IO.Path.Combine(_cfg.ServerDir, "server.properties")).Get("level-name") ?? "world";
        var packs = new DirectoryInfo(System.IO.Path.Combine(_cfg.ServerDir, level, "datapacks"));
        if (packs.Exists)
            foreach (var e in packs.EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
                sb.Append("pack:").Append(e.Name).Append(':').Append(e is FileInfo f ? f.Length : 0).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    /// <summary>Scans mods and fills in Modrinth identity (cached for an hour per file).</summary>
    public async Task<List<LocalMod>> ScanAsync(CancellationToken ct)
    {
        await _scanLock.WaitAsync(ct);
        try
        {
            var mods = ScanLocal();
            try { await IdentifyAsync(mods, ct); }
            catch (Exception ex) { _console.Error($"Modrinth lookup failed: {ex.Message}"); }
            return mods;
        }
        finally { _scanLock.Release(); }
    }

    private async Task IdentifyAsync(List<LocalMod> mods, CancellationToken ct)
    {
        var overrides = _settings.Current.ModrinthOverrides;
        string Key(LocalMod m) => m.Info.Sha1 + "|" + (overrides.TryGetValue(m.Info.ModId, out var o) ? o : "");

        var stale = mods.Where(m => !_identity.TryGetValue(Key(m), out var id) || DateTime.UtcNow - id.At > TimeSpan.FromHours(1)).ToList();
        if (stale.Count > 0)
        {
            var byHash = await _mr.VersionsFromHashesAsync(stale.Select(m => m.Info.Sha1), ct);
            var found = new Dictionary<LocalMod, (string projectId, string matchedBy, string? versionNumber)>();
            foreach (var m in stale)
            {
                if (overrides.TryGetValue(m.Info.ModId, out var ov) && !string.IsNullOrWhiteSpace(ov))
                {
                    var p = await _mr.ProjectAsync(ov, ct);
                    if (p != null)
                    {
                        found[m] = (p.Id, "override", byHash.TryGetValue(m.Info.Sha1, out var hv) && hv.ProjectId == p.Id ? hv.VersionNumber : null);
                        continue;
                    }
                }
                if (byHash.TryGetValue(m.Info.Sha1, out var v))
                {
                    found[m] = (v.ProjectId, "hash", v.VersionNumber);
                    continue;
                }
                // Fallback: Modrinth slug usually equals the Fabric mod id.
                var slug = KnownSlugs.TryGetValue(m.Info.ModId, out var known) ? known : m.Info.ModId;
                var proj = await _mr.ProjectAsync(slug, ct);
                if (proj != null && proj.Loaders.Contains("fabric"))
                    found[m] = (proj.Id, "slug", null);
            }

            var projects = (await _mr.ProjectsAsync(found.Values.Select(v => v.projectId), ct)).ToDictionary(p => p.Id);
            foreach (var m in stale)
            {
                if (found.TryGetValue(m, out var f) && projects.TryGetValue(f.projectId, out var p))
                    _identity[Key(m)] = new Identity(p.Id, p.Slug, p.Title, p.IconUrl, f.matchedBy, f.versionNumber, DateTime.UtcNow);
                else
                    _identity[Key(m)] = new Identity(null, null, null, null, "none", null, DateTime.UtcNow);
            }
        }

        foreach (var m in mods)
        {
            if (!_identity.TryGetValue(Key(m), out var id)) continue;
            m.Info.ModrinthProjectId = id.ProjectId;
            m.Info.ModrinthSlug = id.Slug;
            m.Info.ModrinthTitle = id.Title;
            m.Info.IconUrl = id.IconUrl;
            m.Info.MatchedBy = id.MatchedBy;
        }
    }

    // ---------------- mutations ----------------

    public string Toggle(string fileName, bool enable)
    {
        if (fileName.Contains('/') || fileName.Contains('\\') || fileName.Contains("..")) throw new ArgumentException("Bad file name");
        var path = Path.Combine(ModsDir, fileName);
        if (!File.Exists(path)) throw new FileNotFoundException(fileName);
        string target;
        if (enable && fileName.EndsWith(".jar.disabled")) target = path[..^".disabled".Length];
        else if (!enable && fileName.EndsWith(".jar")) target = path + ".disabled";
        else return fileName;
        if (File.Exists(target)) throw new IOException($"{Path.GetFileName(target)} already exists");
        File.Move(path, target);
        _console.Agent($"{(enable ? "Enabled" : "Disabled")} mod {fileName} (takes effect after restart)");
        _activity.Add("mod", "info", $"{(enable ? "Enabled" : "Disabled")} mod {fileName}", "Takes effect after a restart");
        return Path.GetFileName(target);
    }

    public void UpdateModSettings(ModSettingsRequest req)
    {
        _settings.Mutate(s =>
        {
            if (req.Pinned is bool pin)
            {
                s.PinnedMods.RemoveAll(m => m.Equals(req.ModId, StringComparison.OrdinalIgnoreCase));
                if (pin) s.PinnedMods.Add(req.ModId);
            }
            if (req.ModrinthProject != null)
            {
                if (req.ModrinthProject.Trim().Length == 0) s.ModrinthOverrides.Remove(req.ModId);
                else s.ModrinthOverrides[req.ModId] = req.ModrinthProject.Trim();
            }
        });
    }

    public async Task<List<ModSearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        var (mc, _) = InstalledVersions();
        var hits = await _mr.SearchAsync(query, mc, ct);
        return hits.Select(h => new ModSearchHit
        {
            ProjectId = h.ProjectId,
            Slug = h.Slug,
            Title = h.Title,
            Description = h.Description,
            Downloads = h.Downloads,
            IconUrl = h.IconUrl,
            ServerSide = h.ServerSide,
            CompatibleWithCurrent = h.Versions.Contains(mc),
        }).ToList();
    }

    /// <summary>
    /// Picks the newest build for loader+game. Releases are preferred; a beta is only picked when
    /// betas are allowed in settings, or when <paramref name="allowBetaFallback"/> is set (the
    /// installed copy is already a pre-release, or the user is explicitly installing a new mod).
    /// Alpha builds are never picked automatically.
    /// </summary>
    public Modrinth.MrVersion? PickVersion(List<Modrinth.MrVersion> versions, bool allowBetaFallback = false)
    {
        var release = versions.FirstOrDefault(v => v.VersionType == "release");
        var beta = versions.FirstOrDefault(v => v.VersionType == "beta");
        if (_settings.Current.IncludeBetaMods && beta != null && (release == null || beta.DatePublished > release.DatePublished))
            return beta;
        return release ?? (allowBetaFallback ? beta : null);
    }

    /// <summary>Installs a mod (and its required dependencies) for the current Minecraft version.</summary>
    public async Task<List<string>> InstallAsync(string project, CancellationToken ct)
    {
        var (mc, _) = InstalledVersions();
        var installedProjects = (await ScanAsync(ct)).Select(m => m.Info.ModrinthProjectId).Where(p => p != null).ToHashSet();
        var installed = new List<string>();
        await InstallRecursiveAsync(project, mc, installedProjects, installed, 0, ct);
        return installed;
    }

    private async Task InstallRecursiveAsync(string project, string mc, HashSet<string?> have, List<string> installed, int depth, CancellationToken ct)
    {
        if (depth > 4) return;
        var p = await _mr.ProjectAsync(project, ct) ?? throw new InvalidOperationException($"Modrinth project '{project}' not found");
        if (have.Contains(p.Id))
        {
            if (depth == 0) throw new InvalidOperationException($"{p.Title} is already installed");
            return;
        }
        var v = PickVersion(await _mr.ProjectVersionsAsync(p.Id, "fabric", mc, ct), allowBetaFallback: true)
            ?? throw new InvalidOperationException($"{p.Title} has no Fabric build for Minecraft {mc}");
        var file = v.PrimaryFile ?? throw new InvalidOperationException($"{p.Title} {v.VersionNumber} has no files");
        var dest = Path.Combine(ModsDir, Path.GetFileName(file.Filename));
        if (File.Exists(dest)) throw new IOException($"{file.Filename} already exists in mods/");
        await DownloadVerifiedAsync(file, dest, ct);
        have.Add(p.Id);
        installed.Add($"{p.Title} {v.VersionNumber}");
        _console.Agent($"Installed {p.Title} {v.VersionNumber} -> mods/{file.Filename} (takes effect after restart)");
        _activity.Add("mod", "good", $"Installed {p.Title} {v.VersionNumber}", depth > 0 ? "Required dependency" : "Takes effect after a restart");
        foreach (var dep in v.Dependencies.Where(d => d.DependencyType == "required" && d.ProjectId != null))
            await InstallRecursiveAsync(dep.ProjectId!, mc, have, installed, depth + 1, ct);
    }

    public async Task DownloadVerifiedAsync(Modrinth.MrFile file, string dest, CancellationToken ct)
    {
        var data = await _mr.DownloadAsync(file.Url, ct);
        if (file.Hashes.TryGetValue("sha512", out var want512))
        {
            var got = Convert.ToHexString(SHA512.HashData(data)).ToLowerInvariant();
            if (got != want512.ToLowerInvariant()) throw new IOException($"Hash mismatch downloading {file.Filename}");
        }
        else if (file.Hashes.TryGetValue("sha1", out var want1))
        {
            var got = Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant();
            if (got != want1.ToLowerInvariant()) throw new IOException($"Hash mismatch downloading {file.Filename}");
        }
        var tmp = dest + ".download";
        await File.WriteAllBytesAsync(tmp, data, ct);
        File.Move(tmp, dest, overwrite: true);
    }
}
