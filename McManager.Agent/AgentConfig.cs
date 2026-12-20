using System.Security.Cryptography;
using System.Text.Json;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Machine-local agent config (~/mcmanager/agent.json). Holds the API token and paths; it is NOT
/// editable through the API on purpose, so a leaked app token can't repoint the agent at other files.
/// </summary>
public class AgentConfig
{
    public string Token { get; set; } = "";
    public int Port { get; set; } = 8765;
    public string ServerDir { get; set; } = "";
    public string ServiceName { get; set; } = "minecraft.service";
    public string RconHost { get; set; } = "127.0.0.1";
    public string BackupDir { get; set; } = "";

    // ---- host mode (McManager friends edition): the agent runs Java itself instead of using systemd.
    /// <summary>"systemd" (default, the original setup) or "process" (the agent starts and owns the Java process).</summary>
    public string Control { get; set; } = "systemd";
    public string JavaPath { get; set; } = "java";
    public List<string> JavaArgs { get; set; } = new();
    /// <summary>Address the API listens on. Host mode uses 127.0.0.1 (the host proxies to it).</summary>
    public string Bind { get; set; } = "0.0.0.0";
    public bool ProcessMode => Control == "process";

    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>~/mcmanager, or MCM_AGENT_HOME when the McManager host runs one agent per server.</summary>
    public static string DataDir => Environment.GetEnvironmentVariable("MCM_AGENT_HOME") is { Length: > 0 } h ? h : Path.Combine(Home, "mcmanager");
    public static string ConfigPath => Path.Combine(DataDir, "agent.json");

    public string StagingDir => Path.Combine(DataDir, "staging");
    public string RollbackDir => Path.Combine(DataDir, "rollback");
    public string StateDir => Path.Combine(DataDir, "data");

    public static AgentConfig LoadOrCreate()
    {
        Directory.CreateDirectory(DataDir);
        AgentConfig cfg;
        if (File.Exists(ConfigPath))
            cfg = JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath), Json.Options) ?? new AgentConfig();
        else
            cfg = new AgentConfig();

        var changed = false;
        if (string.IsNullOrWhiteSpace(cfg.Token)) { cfg.Token = RandomToken(32); changed = true; }
        if (string.IsNullOrWhiteSpace(cfg.ServerDir)) { cfg.ServerDir = Path.Combine(Home, "minecraft"); changed = true; }
        if (string.IsNullOrWhiteSpace(cfg.BackupDir)) { cfg.BackupDir = Path.Combine(Home, "backups"); changed = true; }
        if (changed) cfg.Save();

        Directory.CreateDirectory(cfg.StateDir);
        Directory.CreateDirectory(cfg.BackupDir);
        return cfg;
    }

    public void Save()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Json.Pretty));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ConfigPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    /// <summary>URL-safe random string (used for the API token, ntfy topics and plan ids).</summary>
    public static string RandomToken(int bytes)
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
            .Replace('+', 'x').Replace('/', 'y').TrimEnd('=');
    }
}

/// <summary>Atomic JSON persistence for small state files.</summary>
public static class JsonFile
{
    private static readonly object Gate = new();

    public static T Load<T>(string path) where T : new()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) ?? new T();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Could not read {path}: {ex.Message}");
            }
            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        lock (Gate)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json.Pretty));
            File.Move(tmp, path, overwrite: true);
        }
    }
}

/// <summary>Live-editable settings (exposed to the app through /api/settings).</summary>
public class SettingsStore
{
    private readonly string _path;
    private AgentSettings _current;
    public event Action<AgentSettings>? Changed;

    public SettingsStore(AgentConfig cfg)
    {
        _path = Path.Combine(cfg.StateDir, "settings.json");
        _current = JsonFile.Load<AgentSettings>(_path);
        var changed = false;
        if (string.IsNullOrWhiteSpace(_current.NtfyTopic)) { _current.NtfyTopic = "mcm-" + AgentConfig.RandomToken(12); changed = true; }
        if (string.IsNullOrWhiteSpace(_current.NtfyReplyTopic)) { _current.NtfyReplyTopic = "mcm-r-" + AgentConfig.RandomToken(12); changed = true; }
        if (changed || !File.Exists(_path)) JsonFile.Save(_path, _current);
    }

    public AgentSettings Current => _current;

    public void Update(AgentSettings next)
    {
        // Topics are generated secrets; never let an empty value from the client wipe them.
        if (string.IsNullOrWhiteSpace(next.NtfyTopic)) next.NtfyTopic = _current.NtfyTopic;
        if (string.IsNullOrWhiteSpace(next.NtfyReplyTopic)) next.NtfyReplyTopic = _current.NtfyReplyTopic;
        next.UpdateCheckHours = Math.Clamp(next.UpdateCheckHours, 0, 168);
        next.BackupKeep = Math.Clamp(next.BackupKeep, 1, 200);
        next.BackupKeepRecent = Math.Clamp(next.BackupKeepRecent, 1, next.BackupKeep);
        next.BackupKeepDailyDays = Math.Clamp(next.BackupKeepDailyDays, 0, 365);
        next.BackupKeepSpacingDays = Math.Clamp(next.BackupKeepSpacingDays, 1, 365);
        next.BackupIntervalHours = Math.Clamp(next.BackupIntervalHours, 0, 168);
        next.RestartWarningSeconds = Math.Clamp(next.RestartWarningSeconds, 0, 600);
        next.TestBootTimeoutSeconds = Math.Clamp(next.TestBootTimeoutSeconds, 120, 3600);
        _current = next;
        JsonFile.Save(_path, next);
        Changed?.Invoke(next);
    }

    public void Mutate(Action<AgentSettings> change)
    {
        var copy = JsonSerializer.Deserialize<AgentSettings>(JsonSerializer.Serialize(_current, Json.Options), Json.Options)!;
        change(copy);
        Update(copy);
    }
}
