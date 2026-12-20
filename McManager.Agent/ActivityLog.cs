using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Persistent timeline of everything notable that happens to the server (starts/stops, crashes,
/// joins, updates, backups, config changes, alerts). Shown on the app's Activity page and pushed
/// live over /api/stream.
/// </summary>
public class ActivityLog
{
    private const int Capacity = 2000;
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<ActivityEntry> _entries;
    private long _nextId;
    private DateTime _lastSave = DateTime.MinValue;
    private bool _dirty;

    public event Action<ActivityEntry>? Added;

    public ActivityLog(AgentConfig cfg)
    {
        _path = Path.Combine(cfg.StateDir, "activity.json");
        _entries = JsonFile.Load<List<ActivityEntry>>(_path);
        _nextId = _entries.Count > 0 ? _entries.Max(e => e.Id) + 1 : 1;
    }

    public ActivityEntry Add(string kind, string severity, string title, string? detail = null)
    {
        var e = new ActivityEntry { Id = 0, At = DateTimeOffset.Now, Kind = kind, Severity = severity, Title = title, Detail = detail };
        lock (_gate)
        {
            e.Id = _nextId++;
            _entries.Add(e);
            if (_entries.Count > Capacity) _entries.RemoveRange(0, _entries.Count - Capacity);
            _dirty = true;
            // Player join/leave can be chatty; batch those writes, save important ones right away.
            if (kind != "player" || DateTime.UtcNow - _lastSave > TimeSpan.FromMinutes(1)) SaveLocked();
        }
        try { Added?.Invoke(e); } catch { }
        return e;
    }

    private void SaveLocked()
    {
        if (!_dirty) return;
        try
        {
            JsonFile.Save(_path, _entries);
            _dirty = false;
            _lastSave = DateTime.UtcNow;
        }
        catch (Exception ex) { Console.Error.WriteLine($"activity save: {ex.Message}"); }
    }

    public void Flush() { lock (_gate) SaveLocked(); }

    public List<ActivityEntry> Recent(int max, string? kind = null, long? before = null)
    {
        lock (_gate)
        {
            IEnumerable<ActivityEntry> q = _entries;
            if (!string.IsNullOrEmpty(kind)) q = q.Where(e => e.Kind == kind);
            if (before is long b) q = q.Where(e => e.Id < b);
            return q.Reverse().Take(Math.Clamp(max, 1, 1000)).ToList();
        }
    }
}
