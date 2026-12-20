using System.Reflection;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>Builds the status snapshot shared by GET /api/status and the live stream.</summary>
public partial class StatusBuilder(AgentConfig cfg, ServerControl server, PlayerService players, MonitorService mon,
    ModService mods, UpdateService updates, RconClient rcon, BackupService backups, SettingsStore settings, WorldService world,
    SchedulerService scheduler, Lab.LabService lab, Notifier notifier)
{
    public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    private int? _bedrockPort;
    private DateTime _bedrockAt = DateTime.MinValue;

    [GeneratedRegex(@"bedrock:\s*\n(?:[ \t]+.*\n)*?[ \t]+port:\s*(\d+)")]
    private static partial Regex GeyserPortRx();

    private int? BedrockPort()
    {
        if (DateTime.UtcNow - _bedrockAt < TimeSpan.FromMinutes(5)) return _bedrockPort;
        _bedrockAt = DateTime.UtcNow;
        try
        {
            var f = Path.Combine(cfg.ServerDir, "config", "Geyser-Fabric", "config.yml");
            if (File.Exists(f))
            {
                var m = GeyserPortRx().Match(File.ReadAllText(f).Replace("\r\n", "\n"));
                _bedrockPort = m.Success ? int.Parse(m.Groups[1].Value) : 19132;
            }
            else _bedrockPort = null;
        }
        catch { _bedrockPort = null; }
        return _bedrockPort;
    }

    public static DateTimeOffset? NextOccurrence(string? hhmm)
    {
        if (!TimeSpan.TryParse(hhmm, out var t)) return null;
        var today = DateTime.Today + t;
        return today > DateTime.Now ? today : today.AddDays(1);
    }

    public StatusDto Build()
    {
        var (mc, loader) = mods.InstalledVersions();
        var props = PropertiesFile.Load(Path.Combine(cfg.ServerDir, "server.properties"));
        var u = updates.Snapshot();
        var online = players.OnlineNames.ToList();
        var pending = u.Phase == UpdatePhase.AwaitingApproval && u.ActivePlanId != null
            ? u.Plans.FirstOrDefault(p => p.Id == u.ActivePlanId) : null;
        var labRun = lab.Running;
        return new StatusDto
        {
            State = server.State,
            ServiceState = server.ActiveState + (server.SubState.Length > 0 ? $" ({server.SubState})" : ""),
            Pid = server.Pid,
            StartedAt = server.IsUp ? server.StartedAt : null,
            PlayersOnline = online.Count,
            MaxPlayers = players.MaxPlayers > 0 ? players.MaxPlayers : int.TryParse(props.Get("max-players"), out var mp) ? mp : 0,
            OnlinePlayers = online,
            McVersion = mc,
            LoaderVersion = loader,
            Motd = props.Get("motd") ?? "",
            Mspt = mon.Mspt,
            Tps = mon.Tps,
            HeapUsedMb = mon.Latest?.HeapUsedMb,
            HeapMaxMb = mon.Latest?.HeapMaxMb,
            RconConnected = rcon.Connected,
            RconError = rcon.LastError,
            UpdatePhase = u.Phase,
            UpdateMessage = u.Message,
            CrashesLast24h = mon.CrashesLast24h,
            ServerPort = int.TryParse(props.Get("server-port"), out var sp) ? sp : 25565,
            BedrockPort = BedrockPort(),
            LastBackup = backups.LastAny,
            NextRestart = NextOccurrence(settings.Current.DailyRestartTime),
            RestartSkipped = scheduler.IsNextRestartSkipped,
            DiskFreeGb = mon.Latest?.DiskFreeGb ?? 0,
            Chunky = world.ChunkySnapshot(),
            PendingApprovalPlanId = pending?.Id,
            PendingApprovalSummary = pending?.Summary,
            LabRunning = labRun?.Name,
            LabProgress = labRun?.Progress,
            LabPhase = labRun?.Phase,
            AgentVersion = Version,
            Now = DateTimeOffset.Now,
            UnreadNotifications = notifier.Unread,
        };
    }
}
