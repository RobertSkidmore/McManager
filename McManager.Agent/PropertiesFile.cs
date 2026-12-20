using System.Text;

namespace McManager.Agent;

/// <summary>
/// server.properties reader/writer that preserves comments, ordering and unknown keys.
/// Handles the Java .properties escapes Minecraft actually writes (\: \= \\ and \uXXXX).
/// </summary>
public class PropertiesFile
{
    private readonly List<string> _lines;
    public string Path { get; }

    private PropertiesFile(string path, List<string> lines) { Path = path; _lines = lines; }

    public static PropertiesFile Load(string path)
    {
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
        return new PropertiesFile(path, lines);
    }

    public static PropertiesFile Parse(string path, string raw) =>
        new(path, raw.Replace("\r\n", "\n").Split('\n').ToList());

    public string Raw => string.Join("\n", _lines);

    public Dictionary<string, string> ToDictionary()
    {
        var d = new Dictionary<string, string>();
        foreach (var line in _lines)
            if (TrySplit(line, out var k, out var v)) d[k] = v;
        return d;
    }

    public string? Get(string key)
    {
        foreach (var line in _lines)
            if (TrySplit(line, out var k, out var v) && k == key) return v;
        return null;
    }

    public void Set(string key, string value)
    {
        var encoded = $"{key}={Escape(value)}";
        for (var i = 0; i < _lines.Count; i++)
        {
            if (TrySplit(_lines[i], out var k, out _) && k == key)
            {
                _lines[i] = encoded;
                return;
            }
        }
        // Insert before any trailing empty lines.
        var idx = _lines.Count;
        while (idx > 0 && string.IsNullOrWhiteSpace(_lines[idx - 1])) idx--;
        _lines.Insert(idx, encoded);
    }

    public void Save(string? path = null)
    {
        var target = path ?? Path;
        var tmp = target + ".tmp";
        File.WriteAllText(tmp, string.Join("\n", _lines).TrimEnd('\n') + "\n");
        File.Move(tmp, target, overwrite: true);
    }

    private static bool TrySplit(string line, out string key, out string value)
    {
        key = value = "";
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] == '#' || t[0] == '!') return false;
        var eq = -1;
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '\\') { i++; continue; }
            if (t[i] == '=' || t[i] == ':') { eq = i; break; }
        }
        if (eq < 0) return false;
        key = Unescape(t[..eq].Trim());
        value = Unescape(t[(eq + 1)..].TrimStart());
        return true;
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i == s.Length - 1) { sb.Append(s[i]); continue; }
            var c = s[++i];
            switch (c)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'u' when i + 4 < s.Length:
                    sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                    i += 4;
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case ':': sb.Append("\\:"); break;
                case '=': sb.Append("\\="); break;
                case '\n': sb.Append("\\n"); break;
                default:
                    if (c > 126) sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}
