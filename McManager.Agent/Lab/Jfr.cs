using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace McManager.Agent.Lab;

/// <summary>One event from `jfr print` (fields as text, plus the stack for samples).</summary>
public sealed class JfrEvent
{
    public string Type { get; set; } = "";
    public Dictionary<string, string> Fields { get; } = new();
    public List<string> Stack { get; } = new();

    public string? Thread => Fields.TryGetValue("sampledThread", out var t) || Fields.TryGetValue("eventThread", out t)
        ? Jfr.Unquote(t) : null;
}

/// <summary>
/// Java Flight Recorder via the JDK's own tools: jcmd starts/stops a recording inside the test
/// server, `jfr print` turns it into text that we stream-parse (recordings can be large).
/// </summary>
public static partial class Jfr
{
    public static async Task StartAsync(int pid, string name, string settings, CancellationToken ct)
    {
        var r = await Shell.RunAsync("jcmd", new[] { pid.ToString(), "JFR.start", $"name={name}", $"settings={settings}" }, timeout: TimeSpan.FromSeconds(30), ct: ct);
        if (!r.Ok || r.StdOut.Contains("Could not", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Couldn't start Java Flight Recorder: " + r.Combined.Trim());
    }

    public static async Task StopAsync(int pid, string name, string file, CancellationToken ct)
    {
        var r = await Shell.RunAsync("jcmd", new[] { pid.ToString(), "JFR.stop", $"name={name}", $"filename={file}" }, timeout: TimeSpan.FromMinutes(2), ct: ct);
        if (!r.Ok || !File.Exists(file)) throw new IOException("Couldn't save the Flight Recorder recording: " + r.Combined.Trim());
    }

    /// <summary>Streams `jfr print --events X` and calls <paramref name="onEvent"/> for each event.</summary>
    public static async Task ReadAsync(string file, string events, int stackDepth, Action<JfrEvent> onEvent, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("jfr") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("print");
        psi.ArgumentList.Add("--events");
        psi.ArgumentList.Add(events);
        if (stackDepth > 0)
        {
            psi.ArgumentList.Add("--stack-depth");
            psi.ArgumentList.Add(stackDepth.ToString());
        }
        psi.ArgumentList.Add(file);
        using var proc = Process.Start(psi) ?? throw new IOException("Couldn't run the jfr tool");
        var errTask = proc.StandardError.ReadToEndAsync(ct);

        JfrEvent? cur = null;
        var depth = 0;
        var inStack = false;
        while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            var t = line.Trim();
            if (cur == null)
            {
                if (t.EndsWith(" {") && !t.Contains('='))
                {
                    cur = new JfrEvent { Type = t[..^2].Trim() };
                    depth = 1;
                    inStack = false;
                }
                continue;
            }
            if (inStack)
            {
                if (t == "]") { inStack = false; continue; }
                if (t.Length > 0 && t != "...") cur.Stack.Add(FrameName(t));
                continue;
            }
            if (t.EndsWith("= [")) { inStack = true; continue; }
            if (t.EndsWith("{")) { depth++; continue; }
            if (t == "}" || t == "},")
            {
                depth--;
                if (depth == 0) { onEvent(cur); cur = null; }
                continue;
            }
            if (depth == 1)
            {
                var eq = t.IndexOf(" = ", StringComparison.Ordinal);
                if (eq > 0) cur.Fields[t[..eq]] = t[(eq + 3)..];
            }
        }
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0) throw new IOException("jfr print failed: " + (await errTask).Trim());
    }

    /// <summary>"net.minecraft.Foo.bar(BlockPos) line: 12" -> "net.minecraft.Foo.bar".</summary>
    public static string FrameName(string frame)
    {
        var p = frame.IndexOf('(');
        return (p > 0 ? frame[..p] : frame).Trim();
    }

    public static string Unquote(string s)
    {
        var a = s.IndexOf('"');
        var b = a >= 0 ? s.IndexOf('"', a + 1) : -1;
        return a >= 0 && b > a ? s[(a + 1)..b] : s;
    }

    [GeneratedRegex(@"^([\d.,]+)\s*(ns|us|µs|ms|s|m|h)$")]
    private static partial Regex DurRx();
    [GeneratedRegex(@"^([\d.,]+)\s*(bytes|kB|KB|MB|GB|TB)$")]
    private static partial Regex SizeRx();

    /// <summary>JFR duration text ("5.23 ms", "1.2 s", "850 us") to milliseconds.</summary>
    public static double? Ms(string? s)
    {
        if (s == null) return null;
        var m = DurRx().Match(s.Trim());
        if (!m.Success) return null;
        var v = double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch { "ns" => v / 1e6, "us" or "µs" => v / 1e3, "ms" => v, "s" => v * 1e3, "m" => v * 60e3, "h" => v * 3600e3, _ => null };
    }

    /// <summary>JFR size text ("1.2 GB", "512.0 MB") to megabytes.</summary>
    public static double? Mb(string? s)
    {
        if (s == null) return null;
        var m = SizeRx().Match(s.Trim());
        if (!m.Success) return null;
        var v = double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        return m.Groups[2].Value switch { "bytes" => v / 1048576, "kB" or "KB" => v / 1024, "MB" => v, "GB" => v * 1024, "TB" => v * 1048576, _ => null };
    }
}

/// <summary>
/// Which mod owns a stack frame: built from the class packages inside every mod jar (including
/// jars nested in META-INF/jars, attributed to the mod that ships them) and from Mixin handler
/// method names, which Fabric tags with the mod id ("handler$abc000$lithium$tick").
/// </summary>
public sealed partial class ModIndex
{
    private readonly Dictionary<string, string> _pkg = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _alias = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>mod id -> ids of installed mods it requires.</summary>
    public Dictionary<string, HashSet<string>> Depends { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Transparent =
    {
        "java.", "javax.", "jdk.", "sun.", "com.sun.", "it.unimi.dsi.", "com.google.", "io.netty.", "org.apache.", "org.slf4j.",
        "org.joml.", "kotlin.", "kotlinx.", "org.spongepowered.", "net.fabricmc.loader.", "com.llamalad7.", "org.objectweb.", "com.mojang.serialization.",
        "com.mojang.datafixers.", "com.mojang.brigadier.", "oshi.", "org.lwjgl.", "org.jctools.",
    };

    public static ModIndex Build(string modsDir)
    {
        var idx = new ModIndex();
        if (!Directory.Exists(modsDir)) return idx;
        foreach (var jar in Directory.GetFiles(modsDir, "*.jar"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                var (id, name, deps, provides) = ReadMeta(zip);
                if (id == null) continue;
                idx.Names[id] = name ?? id;
                idx.Files[id] = Path.GetFileName(jar);
                idx._alias[id] = id;
                foreach (var p in provides) idx._alias[p] = id;
                idx.Depends[id] = deps;
                idx.AddPackages(zip, id, 0);
            }
            catch { }
        }
        // Map dependency ids (which may be nested/provided ids) onto installed top-level mods.
        foreach (var (id, deps) in idx.Depends.ToList())
            idx.Depends[id] = deps.Select(d => idx._alias.TryGetValue(d, out var top) ? top : null).Where(d => d != null && d != id).Select(d => d!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return idx;
    }

    private void AddPackages(ZipArchive zip, string owner, int depth)
    {
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith(".class", StringComparison.Ordinal) && !e.FullName.StartsWith("META-INF/"))
            {
                var slash = e.FullName.LastIndexOf('/');
                if (slash > 0) _pkg.TryAdd(e.FullName[..slash].Replace('/', '.'), owner);
            }
            else if (depth < 2 && e.FullName.StartsWith("META-INF/jars/") && e.FullName.EndsWith(".jar"))
            {
                try
                {
                    using var ms = new MemoryStream();
                    using (var s = e.Open()) s.CopyTo(ms);
                    ms.Position = 0;
                    using var nested = new ZipArchive(ms, ZipArchiveMode.Read);
                    var (nid, _, _, nprov) = ReadMeta(nested);
                    if (nid != null) _alias.TryAdd(nid, owner);
                    foreach (var p in nprov) _alias.TryAdd(p, owner);
                    AddPackages(nested, owner, depth + 1);
                }
                catch { }
            }
        }
    }

    private static (string? Id, string? Name, HashSet<string> Deps, List<string> Provides) ReadMeta(ZipArchive zip)
    {
        var entry = zip.GetEntry("fabric.mod.json");
        var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var provides = new List<string>();
        if (entry == null) return (null, null, deps, provides);
        using var r = new StreamReader(entry.Open());
        using var doc = JsonDocument.Parse(r.ReadToEnd(), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var id = root.TryGetProperty("id", out var i) ? i.GetString() : null;
        var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : id;
        if (root.TryGetProperty("depends", out var d) && d.ValueKind == JsonValueKind.Object)
            foreach (var p in d.EnumerateObject())
                if (p.Name is not ("minecraft" or "java" or "fabricloader")) deps.Add(p.Name);
        if (root.TryGetProperty("provides", out var pr) && pr.ValueKind == JsonValueKind.Array)
            foreach (var p in pr.EnumerateArray())
                if (p.GetString() is string s) provides.Add(s);
        return (id, name, deps, provides);
    }

    [GeneratedRegex(@"^(?:handler|redirect|modify\w*|wrap\w*|localvar|constant|inject\w*|instrument\w*)\$[a-z0-9]{4,8}\$([a-z0-9_\-]+)\$")]
    private static partial Regex MixinRx();

    /// <summary>"minecraft", a mod id, or null for frames that belong to Java/libraries (attributed to their caller).</summary>
    public string? Owner(string frame)
    {
        var dot = frame.LastIndexOf('.');
        if (dot <= 0) return null;
        var method = frame[(dot + 1)..];
        var cls = frame[..dot];
        if (method.Contains('$'))
        {
            var m = MixinRx().Match(method);
            if (m.Success) return _alias.TryGetValue(m.Groups[1].Value, out var top) ? top : m.Groups[1].Value;
        }
        if (cls.StartsWith("net.minecraft.", StringComparison.Ordinal) || cls.StartsWith("com.mojang.", StringComparison.Ordinal))
        {
            foreach (var t in Transparent) if (cls.StartsWith(t, StringComparison.Ordinal)) return null;
            return "minecraft";
        }
        foreach (var t in Transparent) if (cls.StartsWith(t, StringComparison.Ordinal)) return null;
        var pkgEnd = cls.LastIndexOf('.');
        var pkg = pkgEnd > 0 ? cls[..pkgEnd] : cls;
        for (var guard = 0; guard < 6 && pkg.Length > 0; guard++)
        {
            if (_pkg.TryGetValue(pkg, out var owner)) return owner;
            var d = pkg.LastIndexOf('.');
            if (d <= 0) break;
            pkg = pkg[..d];
        }
        return null;
    }

    public string NameOf(string id) => id == "minecraft" ? "Minecraft (vanilla code)" : Names.TryGetValue(id, out var n) ? n : id;

    /// <summary>Installed mods that other installed mods require (removing them alone would break the server).</summary>
    public Dictionary<string, List<string>> Libraries()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, deps) in Depends)
            foreach (var d in deps)
            {
                if (!result.TryGetValue(d, out var list)) result[d] = list = new List<string>();
                list.Add(NameOf(id));
            }
        return result;
    }
}
