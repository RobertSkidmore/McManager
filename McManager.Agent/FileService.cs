using System.Text;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Hosting-panel style file manager, sandboxed to the server folder. Nothing is ever destroyed:
/// deletes and overwrites move the old copy into ~/mcmanager/trash/&lt;timestamp&gt;/ (kept 7 days).
/// Symlinks that point outside the server folder are refused.
/// </summary>
public partial class FileService
{
    private readonly AgentConfig _cfg;
    private readonly ActivityLog _activity;
    private readonly ServerControl _server;
    private readonly string _root;
    private readonly string _trash;

    public const long MaxTextBytes = 2 * 1024 * 1024;
    public const long MaxUploadBytes = 250L * 1024 * 1024;

    public FileService(AgentConfig cfg, ActivityLog activity, ServerControl server)
    {
        _cfg = cfg;
        _activity = activity;
        _server = server;
        _root = Path.GetFullPath(cfg.ServerDir).TrimEnd('/', '\\');
        _trash = Path.Combine(AgentConfig.DataDir, "trash");
        PurgeTrash();
    }

    private void PurgeTrash()
    {
        try
        {
            if (!Directory.Exists(_trash)) return;
            foreach (var d in Directory.GetDirectories(_trash))
                if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-7)) Directory.Delete(d, recursive: true);
        }
        catch (Exception ex) { Console.Error.WriteLine($"trash purge: {ex.Message}"); }
    }

    /// <summary>Maps a client path ("", "config/foo.yml") to an absolute path inside the server folder.</summary>
    public string Resolve(string? rel)
    {
        rel = (rel ?? "").Replace('\\', '/').Trim('/');
        if (rel.Split('/').Any(seg => seg is ".." or "." ) || rel.Contains('\0'))
            throw new ArgumentException("Invalid path");
        var full = Path.GetFullPath(Path.Combine(_root, rel));
        if (full != _root && !full.StartsWith(_root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Path is outside the server folder");
        // Refuse symlinks (anywhere along the path) that lead outside the server folder.
        var probe = full;
        while (probe.Length > _root.Length)
        {
            FileSystemInfo fi = Directory.Exists(probe) ? new DirectoryInfo(probe) : new FileInfo(probe);
            if (fi.Exists && fi.LinkTarget != null)
            {
                var target = fi.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                if (target == null || (target != _root && !target.StartsWith(_root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
                    throw new ArgumentException("Path leads outside the server folder");
            }
            probe = Path.GetDirectoryName(probe) ?? _root;
        }
        return full;
    }

    private string Rel(string full) => full == _root ? "" : Path.GetRelativePath(_root, full).Replace('\\', '/');

    public FsListing List(string? rel)
    {
        var dir = Resolve(rel);
        if (!Directory.Exists(dir)) throw new FileNotFoundException("Folder not found");
        var di = new DirectoryInfo(dir);
        var entries = new List<FsEntry>();
        foreach (var d in di.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            entries.Add(new FsEntry { Name = d.Name, Path = Rel(d.FullName), IsDir = true, Modified = d.LastWriteTime });
        foreach (var f in di.EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            entries.Add(new FsEntry { Name = f.Name, Path = Rel(f.FullName), IsDir = false, Size = f.Length, Modified = f.LastWriteTime });
        return new FsListing { Path = Rel(dir), Entries = entries };
    }

    public static bool LooksBinary(ReadOnlySpan<byte> head)
    {
        foreach (var b in head) if (b == 0) return true;
        return false;
    }

    public FileContent ReadText(string rel)
    {
        var path = Resolve(rel);
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new FileNotFoundException("File not found");
        if (fi.Length > MaxTextBytes) throw new InvalidOperationException($"File is too large to edit here ({fi.Length / 1048576.0:0.0} MB) - download it instead");
        var bytes = File.ReadAllBytes(path);
        if (LooksBinary(bytes.AsSpan(0, Math.Min(bytes.Length, 8192)))) throw new InvalidOperationException("This is a binary file - download it instead");
        return new FileContent { Path = Rel(path), Content = Encoding.UTF8.GetString(bytes) };
    }

    private string TrashSlot()
    {
        var slot = Path.Combine(_trash, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(slot);
        return slot;
    }

    /// <summary>Moves a file or folder under the server folder to the manager's trash (kept 7 days).</summary>
    public void Trash(string full) => MoveToTrash(Resolve(Rel(full)));

    private const string TrashNote = ".mcm-item";

    private void MoveToTrash(string full)
    {
        var slot = TrashSlot();
        var dest = Path.Combine(slot, Rel(full));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllText(Path.Combine(slot, TrashNote), $"deleted\n{Rel(full)}");
        if (Directory.Exists(full)) Directory.Move(full, dest);
        else File.Move(full, dest);
    }

    private void CopyToTrash(string full)
    {
        var slot = TrashSlot();
        var dest = Path.Combine(slot, Rel(full));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllText(Path.Combine(slot, TrashNote), $"edited\n{Rel(full)}");
        File.Copy(full, dest, overwrite: true);
    }

    /// <summary>What a trash slot holds: (why, relative path). Older slots have no note, so the path is worked out.</summary>
    private static (string why, string rel)? SlotItem(string slot)
    {
        var note = Path.Combine(slot, TrashNote);
        if (File.Exists(note))
        {
            var l = File.ReadAllLines(note);
            if (l.Length >= 2) return (l[0], l[1]);
        }
        var files = Directory.GetFiles(slot, "*", SearchOption.AllDirectories);
        if (files.Length == 0) return null;
        var rel = Path.GetRelativePath(slot, files[0]).Replace('\\', '/');
        if (files.Length > 1) rel = rel.Split('/')[0];
        return ("deleted", rel);
    }

    private string SlotPath(string id)
    {
        if (!Regex.IsMatch(id, @"^\d{8}-\d{6}-\d{3}$")) throw new ArgumentException("Bad trash item");
        var slot = Path.Combine(_trash, id);
        if (!Directory.Exists(slot)) throw new FileNotFoundException("That item is no longer in the trash");
        return slot;
    }

    public List<object> TrashList()
    {
        var list = new List<object>();
        PurgeTrash();
        if (!Directory.Exists(_trash)) return list;
        foreach (var slot in Directory.GetDirectories(_trash).OrderByDescending(d => d))
        {
            if (SlotItem(slot) is not { } it) continue;
            var full = Path.Combine(slot, it.rel);
            var isDir = Directory.Exists(full);
            long size = isDir ? Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : File.Exists(full) ? new FileInfo(full).Length : 0;
            var at = DateTime.TryParseExact(Path.GetFileName(slot), "yyyyMMdd-HHmmss-fff", null, System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : Directory.GetLastWriteTime(slot);
            list.Add(new { id = Path.GetFileName(slot), path = it.rel, why = it.why, isDir, size, at, expires = at.AddDays(7) });
        }
        return list;
    }

    /// <summary>Puts a trashed item back. An edited file's old copy replaces the current one (which goes to the trash itself).</summary>
    public string TrashRestore(string id)
    {
        var slot = SlotPath(id);
        var it = SlotItem(slot) ?? throw new FileNotFoundException("That item is empty");
        var src = Path.Combine(slot, it.rel);
        var target = Resolve(it.rel);
        if (Directory.Exists(target)) throw new IOException("A folder with that name is already there. Rename or delete it first");
        if (File.Exists(target))
        {
            if (Directory.Exists(src)) throw new IOException("A file with that name is already there. Rename or delete it first");
            CopyToTrash(target);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (Directory.Exists(src)) Directory.Move(src, target);
        else File.Move(src, target, overwrite: true);
        Directory.Delete(slot, true);
        _activity.Add("files", "info", $"Restored {it.rel} from the trash");
        return it.rel;
    }

    public void TrashDelete(string id)
    {
        var slot = SlotPath(id);
        var rel = SlotItem(slot)?.rel ?? id;
        Directory.Delete(slot, true);
        _activity.Add("files", "warn", $"Deleted {rel} for good");
    }

    public void WriteText(string rel, string content)
    {
        var path = Resolve(rel);
        if (Directory.Exists(path)) throw new InvalidOperationException("That's a folder");
        if (Encoding.UTF8.GetByteCount(content) > MaxTextBytes) throw new InvalidOperationException("Content too large");
        if (File.Exists(path)) CopyToTrash(path);
        var tmp = path + ".mcm-tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
        _activity.Add("files", "info", $"Edited {Rel(path)}");
    }

    [GeneratedRegex(@"^[^/\\:*?""<>|\x00-\x1f]{1,200}$")]
    private static partial Regex NameRx();

    private static string CheckName(string name)
    {
        name = name.Trim();
        if (name is "." or ".." || !NameRx().IsMatch(name)) throw new ArgumentException("Invalid file name");
        return name;
    }

    public async Task<string> UploadAsync(string dirRel, string fileName, Stream body, CancellationToken ct)
    {
        var dir = Resolve(dirRel);
        if (!Directory.Exists(dir)) throw new FileNotFoundException("Folder not found");
        var name = CheckName(Path.GetFileName(fileName));
        var path = Resolve(Path.Combine(Rel(dir), name));
        var tmp = path + ".mcm-upload";
        long total = 0;
        await using (var fs = File.Create(tmp))
        {
            var buf = new byte[81920];
            int n;
            while ((n = await body.ReadAsync(buf, ct)) > 0)
            {
                total += n;
                if (total > MaxUploadBytes) { fs.Close(); File.Delete(tmp); throw new InvalidOperationException("Upload too large (max 250 MB)"); }
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
            }
        }
        if (File.Exists(path)) MoveToTrash(path);
        File.Move(tmp, path);
        _activity.Add("files", "info", $"Uploaded {Rel(path)} ({total / 1048576.0:0.0} MB)");
        return Rel(path);
    }

    public (string full, string name) ForDownload(string rel)
    {
        var path = Resolve(rel);
        if (!File.Exists(path)) throw new FileNotFoundException("File not found");
        return (path, Path.GetFileName(path));
    }

    private bool IsProtected(string full)
    {
        var level = PropertiesFile.Load(Path.Combine(_root, "server.properties")).Get("level-name") ?? "world";
        var rel = Rel(full);
        if (rel.Length == 0) return true;
        // Nothing inside the live world can be removed/renamed while the server runs (it would corrupt it).
        if (_server.IsUp && (rel == level || rel.StartsWith(level + "/")))
            return true;
        return rel is "fabric-server-launch.jar" or "server.properties" or "eula.txt";
    }

    public void Delete(string rel)
    {
        var path = Resolve(rel);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("Not found");
        if (IsProtected(path)) throw new InvalidOperationException("That item is protected (stop the server first for the world folder; core files can't be deleted here)");
        MoveToTrash(path);
        _activity.Add("files", "warn", $"Deleted {Rel(path)} (moved to trash, kept 7 days)");
    }

    public string Rename(string rel, string newName)
    {
        var path = Resolve(rel);
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("Not found");
        if (IsProtected(path)) throw new InvalidOperationException("That item is protected");
        var target = Resolve(Path.Combine(Path.GetDirectoryName(Rel(path)) ?? "", CheckName(newName)));
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("Something with that name already exists");
        if (Directory.Exists(path)) Directory.Move(path, target);
        else File.Move(path, target);
        _activity.Add("files", "info", $"Renamed {Rel(path)} -> {Path.GetFileName(target)}");
        return Rel(target);
    }

    public string MakeDir(string parentRel, string name)
    {
        var target = Resolve(Path.Combine(Rel(Resolve(parentRel)), CheckName(name)));
        Directory.CreateDirectory(target);
        return Rel(target);
    }
}
