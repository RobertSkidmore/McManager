using System.IO.Compression;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>Lists logs and crash reports, and pulls a short "what probably caused this" summary
/// out of Fabric crash reports (the "Suspected Mods" section + the first exception line).</summary>
public class CrashReports
{
    private readonly AgentConfig _cfg;
    public CrashReports(AgentConfig cfg) => _cfg = cfg;

    private string CrashDir => Path.Combine(_cfg.ServerDir, "crash-reports");
    private string LogDir => Path.Combine(_cfg.ServerDir, "logs");

    public List<FileEntry> ListCrashes() => List(CrashDir, "*.txt", withSummary: true);
    public List<FileEntry> ListLogs() => List(LogDir, "*.*", withSummary: false);

    private static List<FileEntry> List(string dir, string pattern, bool withSummary)
    {
        if (!Directory.Exists(dir)) return new();
        return new DirectoryInfo(dir).GetFiles(pattern)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(200)
            .Select(f => new FileEntry
            {
                Name = f.Name,
                Size = f.Length,
                Modified = f.LastWriteTime,
                Summary = withSummary ? Summarize(File.ReadAllText(f.FullName)) : null,
            }).ToList();
    }

    public FileEntry? Newest(TimeSpan within)
    {
        var e = ListCrashes().FirstOrDefault();
        return e != null && e.Modified > DateTimeOffset.Now - within ? e : null;
    }

    public static string Summarize(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var parts = new List<string>();
        var desc = lines.FirstOrDefault(l => l.StartsWith("Description:"));
        if (desc != null) parts.Add(desc.Trim());
        var idx = lines.FindIndex(l => l.StartsWith("Description:"));
        if (idx >= 0)
        {
            var ex = lines.Skip(idx + 1).FirstOrDefault(l => l.Trim().Length > 0);
            if (ex != null) parts.Add(ex.Trim());
        }
        var sus = lines.FindIndex(l => l.Contains("Suspected Mod"));
        if (sus >= 0)
        {
            var mods = lines.Skip(sus + 1).TakeWhile(l => l.StartsWith('\t') || l.StartsWith("  "))
                .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("at ")).Take(3);
            parts.Add("Suspected: " + string.Join("; ", mods));
        }
        return string.Join(" | ", parts);
    }

    /// <summary>Reads a log (plain or .gz) or crash report, refusing anything outside those folders.</summary>
    public string? Read(string kind, string name)
    {
        if (name.Contains('/') || name.Contains('\\') || name.Contains("..")) return null;
        var dir = kind == "crash" ? CrashDir : LogDir;
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return null;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Stream s = name.EndsWith(".gz") ? new GZipStream(fs, CompressionMode.Decompress) : fs;
        using var reader = new StreamReader(s);
        var text = reader.ReadToEnd();
        // Cap at ~4 MB so a runaway log can't blow up the app.
        return text.Length > 4_000_000 ? "[... truncated ...]\n" + text[^4_000_000..] : text;
    }

    public static readonly Regex ErrorLine = new(@"\] \[[^\]]*/(ERROR|FATAL)\]", RegexOptions.Compiled);
}
