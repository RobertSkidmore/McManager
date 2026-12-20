using System.Text;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Tails logs/latest.log into a ring buffer (the "console" the app shows), interleaved with RCON
/// commands/responses and agent messages, and raises structured events parsed from log lines.
/// Handles log rotation (Minecraft gzips latest.log and starts a new one on every boot).
/// </summary>
public partial class ConsoleLog : BackgroundService
{
    private const int Capacity = 3000;
    private readonly string _logPath;
    private readonly LinkedList<ConsoleLine> _lines = new();
    private readonly object _gate = new();
    private long _seq;

    private long _position;
    private byte[] _fingerprint = Array.Empty<byte>();
    private readonly StringBuilder _partial = new();

    /// <summary>Has the current server run printed "Done (...)!" yet?</summary>
    public bool DoneSinceStart { get; private set; }
    /// <summary>Server announced "Server empty for N seconds, pausing" and nobody joined since.</summary>
    public bool Paused { get; private set; }
    public DateTimeOffset? LastDoneAt { get; private set; }

    public event Action<string>? PlayerJoined;
    public event Action<string>? PlayerLeft;
    public event Action<ChatLine>? ChatEvent;
    public event Action? ServerBooting;
    public event Action? ServerDone;
    public event Action<string>? LineLogged;

    [GeneratedRegex(@"^\[[\d:]+\] \[[^\]]+\]: (?:System chat: )?(?<name>[^\s<>\[\]]+) joined the game")]
    private static partial Regex JoinRx();
    [GeneratedRegex(@"^\[[\d:]+\] \[[^\]]+\]: (?:System chat: )?(?<name>[^\s<>\[\]]+) left the game")]
    private static partial Regex LeaveRx();
    [GeneratedRegex(@"^\[[\d:]+\] \[[^\]]+\]: (?:\[Not Secure\] )?(?:(?:Player )?[Cc]hat: )?<(?<name>[^>]+)> (?<msg>.*)$")]
    private static partial Regex ChatRx();
    [GeneratedRegex(@"^\[[\d:]+\] \[Server thread/INFO\]: (?:System chat: )?(?<name>[^\s<>\[\]]+) has (?:made the advancement|completed the challenge|reached the goal) \[(?<adv>.+)\]")]
    private static partial Regex AdvancementRx();
    [GeneratedRegex(@"\]: Done \([\d.,]+s\)!")]
    private static partial Regex DoneRx();

    public ConsoleLog(AgentConfig cfg)
    {
        _logPath = Path.Combine(cfg.ServerDir, "logs", "latest.log");
    }

    public void Agent(string text) => Add(text, "agent");
    public void Error(string text) => Add(text, "error");

    public void Add(string text, string kind)
    {
        lock (_gate)
        {
            _lines.AddLast(new ConsoleLine { Seq = ++_seq, Time = DateTimeOffset.Now, Text = text, Kind = kind });
            while (_lines.Count > Capacity) _lines.RemoveFirst();
        }
    }

    public ConsolePage Read(long after, int max = 1000)
    {
        lock (_gate)
        {
            var page = new ConsolePage { Next = _seq };
            // If the client is behind by more than the buffer, it just gets the most recent lines.
            var items = _lines.Where(l => l.Seq > after).ToList();
            if (items.Count > max) items = items.GetRange(items.Count - max, max);
            page.Lines = items;
            return page;
        }
    }

    public List<string> RecentLogLines(int count)
    {
        lock (_gate)
            return _lines.Where(l => l.Kind == "log").Reverse().Take(count).Reverse().Select(l => l.Text).ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Prime: replay the current log silently so state (Done/paused) is right after an agent restart.
        Prime();
        while (!stoppingToken.IsCancellationRequested)
        {
            try { Poll(); }
            catch (Exception ex) { Console.Error.WriteLine($"log tail: {ex.Message}"); }
            await Task.Delay(500, stoppingToken);
        }
    }

    /// <summary>First bytes of the file (the boot timestamp line) - changes when the log rotates.</summary>
    private static byte[] ReadFingerprint(FileStream fs)
    {
        var buf = new byte[(int)Math.Min(fs.Length, 200)];
        fs.Position = 0;
        fs.ReadExactly(buf);
        return buf;
    }

    private static bool SamePrefix(byte[] a, byte[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        return a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n));
    }

    private void Prime()
    {
        if (!File.Exists(_logPath)) return;
        using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        _fingerprint = ReadFingerprint(fs);
        fs.Position = 0;
        using var sr = new StreamReader(fs, Encoding.UTF8, false, 1 << 16, leaveOpen: true);
        var text = sr.ReadToEnd();
        _position = fs.Length;
        var lines = text.Split('\n');
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            UpdateFlags(line, raiseEvents: false);
        }
        foreach (var line in lines.TakeLast(400))
            if (line.TrimEnd('\r').Length > 0) Add(line.TrimEnd('\r'), "log");
        // Lines after the last newline are a partial line; re-read them on the next poll.
        if (!text.EndsWith('\n')) _position -= Encoding.UTF8.GetByteCount(lines[^1]);
    }

    private void Poll()
    {
        if (!File.Exists(_logPath)) return;
        using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length == 0) return;
        var fp = ReadFingerprint(fs);
        if (fs.Length < _position || !SamePrefix(fp, _fingerprint))
        {
            // Rotated (new boot): start from the top of the new file.
            _position = 0;
            _partial.Clear();
        }
        _fingerprint = fp;
        if (fs.Length == _position) return;

        fs.Position = _position;
        var buf = new byte[fs.Length - _position];
        fs.ReadExactly(buf);
        _position = fs.Length;
        _partial.Append(Encoding.UTF8.GetString(buf));

        var all = _partial.ToString();
        var lastNl = all.LastIndexOf('\n');
        if (lastNl < 0) return;
        var complete = all[..lastNl];
        _partial.Clear();
        _partial.Append(all[(lastNl + 1)..]);

        foreach (var raw in complete.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            Add(line, "log");
            UpdateFlags(line, raiseEvents: true);
            try { LineLogged?.Invoke(line); } catch { }
        }
    }

    private void UpdateFlags(string line, bool raiseEvents)
    {
        if (line.Contains("Starting minecraft server version") || line.Contains("Loading Minecraft ") && line.Contains("with Fabric Loader"))
        {
            DoneSinceStart = false;
            Paused = false;
            if (raiseEvents) Safe(() => ServerBooting?.Invoke());
            return;
        }
        if (!DoneSinceStart && DoneRx().IsMatch(line))
        {
            DoneSinceStart = true;
            LastDoneAt = DateTimeOffset.Now;
            if (raiseEvents) Safe(() => ServerDone?.Invoke());
            return;
        }
        if (line.Contains("Server empty for") && line.Contains("pausing")) { Paused = true; return; }

        var m = JoinRx().Match(line);
        if (m.Success)
        {
            Paused = false;
            if (raiseEvents)
            {
                var n = m.Groups["name"].Value;
                Safe(() => PlayerJoined?.Invoke(n));
                Safe(() => ChatEvent?.Invoke(new ChatLine { Time = DateTimeOffset.Now, Player = n, Kind = "join", Message = "joined the game" }));
            }
            return;
        }
        m = LeaveRx().Match(line);
        if (m.Success)
        {
            if (raiseEvents)
            {
                var n = m.Groups["name"].Value;
                Safe(() => PlayerLeft?.Invoke(n));
                Safe(() => ChatEvent?.Invoke(new ChatLine { Time = DateTimeOffset.Now, Player = n, Kind = "leave", Message = "left the game" }));
            }
            return;
        }
        if (!raiseEvents) return;
        m = ChatRx().Match(line);
        if (m.Success)
        {
            Safe(() => ChatEvent?.Invoke(new ChatLine { Time = DateTimeOffset.Now, Player = m.Groups["name"].Value, Message = m.Groups["msg"].Value, Kind = "chat" }));
            return;
        }
        m = AdvancementRx().Match(line);
        if (m.Success)
            Safe(() => ChatEvent?.Invoke(new ChatLine { Time = DateTimeOffset.Now, Player = m.Groups["name"].Value, Message = $"advancement [{m.Groups["adv"].Value}]", Kind = "advancement" }));
    }

    private static void Safe(Action a)
    {
        try { a(); } catch (Exception ex) { Console.Error.WriteLine($"event handler: {ex}"); }
    }
}
