using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Several Java resource packs, offered as one (agent 2.5). Minecraft servers can offer only one pack,
/// so the packs are kept in ~/mcmanager/data/resourcepacks and combined into one zip in the web folder
/// (www/McManager_Server_Pack.zip) whenever the list changes.
///
/// The list is ordered like Minecraft's own resource pack screen: the top pack wins when two packs
/// contain the same file. Language files and sounds.json are merged key by key, and atlas files get
/// all packs' sources, so one pack doesn't wipe out another's text, sounds or textures.
/// </summary>
public static class ResourceMerge
{
    /// <summary>Combines packs (highest priority first) into one zip at <paramref name="dest"/>.</summary>
    public static void Combine(IReadOnlyList<(string Name, string Path)> packsTopFirst, string dest)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        JsonObject? meta = null;
        var overlays = new JsonArray();
        var overlayDirs = new HashSet<string>();
        // Lowest priority first, so higher packs overwrite.
        foreach (var (name, path) in packsTopFirst.Reverse())
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var e in zip.Entries)
            {
                if (e.FullName.EndsWith('/') || e.Length == 0 && e.Name.Length == 0) continue;
                var key = e.FullName.Replace('\\', '/').TrimStart('/');
                if (key.Contains("../")) continue;
                byte[] data;
                using (var s = e.Open()) using (var ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
                if (key == "pack.mcmeta")
                {
                    var m = Parse(data) as JsonObject;
                    if (m == null) continue;
                    if (m["overlays"]?["entries"] is JsonArray entries)
                        foreach (var o in entries)
                            if (o?["directory"]?.GetValue<string>() is { } dir && overlayDirs.Add(dir)) overlays.Add(o.DeepClone());
                    meta = m; // the highest pack's metadata (formats) wins
                    continue;
                }
                if (files.TryGetValue(key, out var lower) && MergeJson(key, lower, data) is { } merged) data = merged;
                files[key] = data;
            }
        }
        meta ??= new JsonObject { ["pack"] = new JsonObject { ["pack_format"] = 46 } };
        meta = (JsonObject)meta.DeepClone();
        if (meta["pack"] is JsonObject pack)
            pack["description"] = packsTopFirst.Count == 1 ? packsTopFirst[0].Name : $"Server pack: {string.Join(", ", packsTopFirst.Select(p => p.Name))}";
        if (overlays.Count > 0) meta["overlays"] = new JsonObject { ["entries"] = overlays };
        files["pack.mcmeta"] = JsonSerializer.SerializeToUtf8Bytes(meta, new JsonSerializerOptions { WriteIndented = true });

        var tmp = dest + ".building";
        using (var fs = File.Create(tmp))
        using (var outZip = new ZipArchive(fs, ZipArchiveMode.Create))
            foreach (var (key, data) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                var e = outZip.CreateEntry(key, CompressionLevel.Optimal);
                using var s = e.Open();
                s.Write(data);
            }
        File.Move(tmp, dest, overwrite: true);
    }

    /// <summary>Merges the files that are lists or maps rather than single assets; null = just replace.</summary>
    public static byte[]? MergeJson(string key, byte[] lower, byte[] higher)
    {
        var kind = key.Contains("/lang/") && key.EndsWith(".json") ? "lang"
                 : key.EndsWith("/sounds.json") ? "sounds"
                 : key.Contains("/atlases/") && key.EndsWith(".json") ? "atlas" : null;
        if (kind == null) return null;
        if (Parse(lower) is not JsonObject lo || Parse(higher) is not JsonObject hi) return null;
        if (kind == "atlas")
        {
            var sources = new JsonArray();
            foreach (var src in new[] { lo, hi })
                if (src["sources"] is JsonArray a) foreach (var x in a) sources.Add(x?.DeepClone());
            var outAtlas = (JsonObject)hi.DeepClone();
            outAtlas["sources"] = sources;
            return JsonSerializer.SerializeToUtf8Bytes(outAtlas);
        }
        // lang and sounds: keys from both, the higher pack's value wins
        var outObj = (JsonObject)lo.DeepClone();
        foreach (var (k, v) in hi) outObj[k] = v?.DeepClone();
        return JsonSerializer.SerializeToUtf8Bytes(outObj);
    }

    private static JsonNode? Parse(byte[] data)
    {
        try
        {
            var text = System.Text.Encoding.UTF8.GetString(data).TrimStart('﻿');
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch { return null; }
    }
}

public partial class PackService
{
    public const string CombinedName = "McManager_Server_Pack.zip";
    private string StackDir => Path.Combine(AgentConfig.DataDir, "data", "resourcepacks");
    private string StackPath => Path.Combine(StackDir, "stack.json");
    private readonly object _stackGate = new();

    private class StackEntry
    {
        public string FileName { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Enabled { get; set; } = true;
    }
    private class StackState
    {
        public List<StackEntry> Packs { get; set; } = new();
        /// <summary>"http://host:8080/" - kept so packs can be offered again after "stop offering".</summary>
        public string? BaseUrl { get; set; }
        public bool Initialized { get; set; }
    }

    private StackState LoadStack()
    {
        Directory.CreateDirectory(StackDir);
        var st = JsonFile.Load<StackState>(StackPath);
        if (st.Initialized) return st;
        // First use: the pack offered today becomes the first entry. Nothing is rebuilt until the list changes.
        var url = Props().Get("resource-pack") ?? "";
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Port == 8080) st.BaseUrl = $"{u.Scheme}://{u.Authority}/";
        if (HostPackBase() is { } hb) st.BaseUrl = hb;
        if (LocalFileFor(url) is { } local && File.Exists(local))
        {
            var name = Path.GetFileName(local);
            File.Copy(local, Path.Combine(StackDir, name), overwrite: true);
            st.Packs.Add(new StackEntry { FileName = name, Name = DisplayName(name), Enabled = true });
        }
        st.Initialized = true;
        JsonFile.Save(StackPath, st);
        return st;
    }

    private static string DisplayName(string file) => Path.GetFileNameWithoutExtension(file).Replace('_', ' ').Trim();

    private List<ResourceStackItem> StackItems(StackState st) => st.Packs.Select(p =>
    {
        var path = Path.Combine(StackDir, p.FileName);
        return new ResourceStackItem
        {
            FileName = p.FileName, Name = p.Name, Enabled = p.Enabled,
            SizeBytes = File.Exists(path) ? new FileInfo(path).Length : 0,
            Description = File.Exists(path) ? ReadDescription(path, false)?.Replace("vanillatweaks.net", "", StringComparison.OrdinalIgnoreCase).Trim() : "File missing",
        };
    }).ToList();

    /// <summary>Adds a pack at the top of the list and rebuilds the combined pack.</summary>
    public async Task<ResourcePackInfo> UploadResourceAsync(string fileName, Stream body, CancellationToken ct)
    {
        var name = CheckPackName(fileName).Replace(' ', '_');
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Resource packs must be .zip files");
        if (name.Equals(CombinedName, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Rename the file first (that name is used for the combined pack)");
        Directory.CreateDirectory(StackDir);
        var tmp = Path.Combine(StackDir, name + ".mcm-upload");
        await SaveLimitedAsync(body, tmp, ct);
        if (!ZipHas(tmp, "pack.mcmeta")) { File.Delete(tmp); throw new InvalidOperationException($"{name} isn't a resource pack (no pack.mcmeta inside)"); }
        lock (_stackGate)
        {
            var st = LoadStack();
            File.Move(tmp, Path.Combine(StackDir, name), overwrite: true);
            st.Packs.RemoveAll(p => p.FileName.Equals(name, StringComparison.OrdinalIgnoreCase));
            st.Packs.Insert(0, new StackEntry { FileName = name, Name = DisplayName(name), Enabled = true });
            Rebuild(st);
        }
        _activity.Add("server", "info", $"Resource pack added: {name} (applies on the next restart)");
        return ResourceInfo();
    }

    /// <summary>New order / on-off for the list. Packs left out are removed (moved to the trash folder).</summary>
    public ResourcePackInfo SetStack(ResourceStackRequest req)
    {
        lock (_stackGate)
        {
            var st = LoadStack();
            var keep = new List<StackEntry>();
            foreach (var r in req.Packs)
            {
                var e = st.Packs.FirstOrDefault(p => p.FileName == r.FileName) ?? throw new FileNotFoundException($"{r.FileName} isn't in the list");
                if (keep.Contains(e)) continue;
                e.Enabled = r.Enabled;
                keep.Add(e);
            }
            foreach (var gone in st.Packs.Except(keep))
            {
                var path = Path.Combine(StackDir, gone.FileName);
                if (File.Exists(path))
                {
                    var trash = Path.Combine(StackDir, "removed");
                    Directory.CreateDirectory(trash);
                    File.Move(path, Path.Combine(trash, $"{DateTime.Now:yyyyMMdd-HHmmss}-{gone.FileName}"), overwrite: true);
                }
                _activity.Add("server", "warn", $"Resource pack removed: {gone.Name}");
            }
            st.Packs = keep;
            Rebuild(st);
        }
        return ResourceInfo();
    }

    /// <summary>Combines the turned-on packs into the web folder and points server.properties at it.</summary>
    private void Rebuild(StackState st)
    {
        var props = Props();
        var current = props.Get("resource-pack") ?? "";
        if (Uri.TryCreate(current, UriKind.Absolute, out var u) && u.Port == 8080) st.BaseUrl = $"{u.Scheme}://{u.Authority}/";
        if (HostPackBase() is { } hb) st.BaseUrl = hb;
        var on = st.Packs.Where(p => p.Enabled && File.Exists(Path.Combine(StackDir, p.FileName))).ToList();
        if (on.Count == 0)
        {
            props.Set("resource-pack", ""); props.Set("resource-pack-sha1", ""); props.Set("resource-pack-id", "");
        }
        else
        {
            if (st.BaseUrl == null)
                throw new InvalidOperationException("The server has no pack web address yet (port 8080). Set resource-pack in Settings > Server once.");
            Directory.CreateDirectory(WebDir);
            var dest = Path.Combine(WebDir, CombinedName);
            ResourceMerge.Combine(on.Select(p => (p.Name, Path.Combine(StackDir, p.FileName))).ToList(), dest);
            props.Set("resource-pack", st.BaseUrl + CombinedName);
            props.Set("resource-pack-sha1", Sha1Of(dest));
            // A new id makes players' games download it again instead of using their cached copy.
            props.Set("resource-pack-id", Guid.NewGuid().ToString());
        }
        props.Save();
        JsonFile.Save(StackPath, st);
        _resourceChangedAt = DateTimeOffset.Now;
    }
}
