using System.Text.Json;
using System.Text.Json.Serialization;

namespace McManager.Shared;

// Everything the agent (on the Linux box) and the desktop app exchange. Plain mutable classes so
// System.Text.Json can round-trip them without any constructor gymnastics.

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };
}

public enum ServerState { Unknown, Stopped, Starting, Running, Paused, Stopping, Crashed }

public class StatusDto
{
    public ServerState State { get; set; }
    public string ServiceState { get; set; } = "";
    public int? Pid { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public int PlayersOnline { get; set; }
    public int MaxPlayers { get; set; }
    public List<string> OnlinePlayers { get; set; } = new();
    public string McVersion { get; set; } = "";
    public string LoaderVersion { get; set; } = "";
    public string Motd { get; set; } = "";
    public double? Mspt { get; set; }
    public double? Tps { get; set; }
    public double? HeapUsedMb { get; set; }
    public double? HeapMaxMb { get; set; }
    public bool RconConnected { get; set; }
    public string? RconError { get; set; }
    public UpdatePhase UpdatePhase { get; set; }
    public string UpdateMessage { get; set; } = "";
    public int CrashesLast24h { get; set; }
    public int ServerPort { get; set; }
    public int? BedrockPort { get; set; }
    public DateTimeOffset? LastBackup { get; set; }
    public DateTimeOffset? NextRestart { get; set; }
    /// <summary>The next scheduled restart will be skipped (one time).</summary>
    public bool RestartSkipped { get; set; }
    public double DiskFreeGb { get; set; }
    public ChunkyStatus? Chunky { get; set; }
    /// <summary>Plan summary when an update is waiting for approval (so the dashboard can offer Approve).</summary>
    public string? PendingApprovalPlanId { get; set; }
    public string? PendingApprovalSummary { get; set; }
    /// <summary>Name of the Test lab test running right now (null when idle).</summary>
    public string? LabRunning { get; set; }
    public double? LabProgress { get; set; }
    public string? LabPhase { get; set; }
    public string AgentVersion { get; set; } = "";
    public DateTimeOffset Now { get; set; }
    public int UnreadNotifications { get; set; }
}

// ---------- Console ----------

public class ConsoleLine
{
    public long Seq { get; set; }
    public DateTimeOffset Time { get; set; }
    public string Text { get; set; } = "";
    /// <summary>log | command | response | agent | error</summary>
    public string Kind { get; set; } = "log";
}

public class ConsolePage
{
    public long Next { get; set; }
    public List<ConsoleLine> Lines { get; set; } = new();
}

public class CommandRequest { public string Command { get; set; } = ""; }

public class CommandResult
{
    public bool Ok { get; set; }
    public string Output { get; set; } = "";
    public string? Error { get; set; }
}

// ---------- Metrics ----------

public class MetricsSample
{
    public DateTimeOffset T { get; set; }
    /// <summary>Server process CPU as % of the whole machine (0-100).</summary>
    public double? ProcCpu { get; set; }
    public double? ProcRssMb { get; set; }
    public double? HeapUsedMb { get; set; }
    public double? HeapCommittedMb { get; set; }
    public double? HeapMaxMb { get; set; }
    public int? Threads { get; set; }
    public double SysCpu { get; set; }
    public double SysMemUsedMb { get; set; }
    public double SysMemTotalMb { get; set; }
    public double Load1 { get; set; }
    public double DiskFreeGb { get; set; }
    public double? Mspt { get; set; }
    public double? P50 { get; set; }
    public double? P95 { get; set; }
    public double? P99 { get; set; }
    public double? Tps { get; set; }
    public bool Paused { get; set; }
    public int Players { get; set; }
    /// <summary>Loaded entities across all dimensions (sampled every ~30 s).</summary>
    public int? Entities { get; set; }
    /// <summary>Dropped item entities (a classic lag source).</summary>
    public int? ItemEntities { get; set; }
}

// ---------- Activity timeline ----------

public class ActivityEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>server | crash | player | update | backup | mod | config | alert | world</summary>
    public string Kind { get; set; } = "server";
    /// <summary>info | good | warn | bad</summary>
    public string Severity { get; set; } = "info";
    public string Title { get; set; } = "";
    public string? Detail { get; set; }
}

// ---------- Player profile ----------

public class NamedCount
{
    public string Name { get; set; } = "";
    public long Count { get; set; }
}

public class PlayerDetails
{
    public string Name { get; set; } = "";
    public string? Uuid { get; set; }
    public bool Online { get; set; }
    public bool HasStats { get; set; }
    public double PlayHours { get; set; }
    public long Deaths { get; set; }
    public long MobKills { get; set; }
    public long PlayerKills { get; set; }
    public double DistanceKm { get; set; }
    public long BlocksMined { get; set; }
    public long ItemsCrafted { get; set; }
    public long Jumps { get; set; }
    public double DamageDealt { get; set; }
    public double DamageTaken { get; set; }
    public int Advancements { get; set; }
    public List<NamedCount> TopMined { get; set; } = new();
    public List<NamedCount> TopKilled { get; set; } = new();
    public List<NamedCount> TopUsed { get; set; } = new();
    public List<NamedCount> KilledBy { get; set; } = new();
    // Last known state (live via RCON when online, else from the saved player .dat)
    public double[]? Position { get; set; }
    public string? Dimension { get; set; }
    public double? Health { get; set; }
    public int? FoodLevel { get; set; }
    public int? XpLevel { get; set; }
    public string? GameMode { get; set; }
    public DateTimeOffset? DataSavedAt { get; set; }
}

// ---------- World ----------

public class DimensionInfo
{
    public string Id { get; set; } = "";
    public long SizeBytes { get; set; }
    public int RegionFiles { get; set; }
    public int? Entities { get; set; }
}

public class ChunkyStatus
{
    public bool Running { get; set; }
    public string? World { get; set; }
    public double? Percent { get; set; }
    public long? Chunks { get; set; }
    public string? Eta { get; set; }
    public double? Rate { get; set; }
    public string? LastLine { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

public class WorldInfo
{
    public string LevelName { get; set; } = "";
    public string? Seed { get; set; }
    public double? BorderSize { get; set; }
    public long TotalSizeBytes { get; set; }
    public int? ItemEntities { get; set; }
    public List<DimensionInfo> Dimensions { get; set; } = new();
    public ChunkyStatus Chunky { get; set; } = new();
}

public class ChunkyRequest
{
    /// <summary>start | pause | continue | cancel</summary>
    public string Action { get; set; } = "start";
    public string World { get; set; } = "minecraft:overworld";
    public int Radius { get; set; } = 2000;
    public double CenterX { get; set; }
    public double CenterZ { get; set; }
    /// <summary>square | circle</summary>
    public string Shape { get; set; } = "square";
}

public class GameRuleInfo
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public bool IsBool => Value is "true" or "false";
    /// <summary>The value before McManager first changed it (only set while it differs).</summary>
    public string? Original { get; set; }
}

public class GameRuleSet { public string Name { get; set; } = ""; public string Value { get; set; } = ""; }

// ---------- Files ----------

public class FsEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsDir { get; set; }
    public long Size { get; set; }
    public DateTimeOffset Modified { get; set; }
}

public class FsListing
{
    public string Path { get; set; } = "";
    public List<FsEntry> Entries { get; set; } = new();
}

public class FsOp
{
    public string Path { get; set; } = "";
    public string? NewName { get; set; }
    public string? Content { get; set; }
}

// ---------- Live stream ----------

/// <summary>One Server-Sent-Events message from /api/stream.</summary>
public class StreamEnvelope
{
    /// <summary>status | console | activity | notification</summary>
    public string Type { get; set; } = "";
    public StatusDto? Status { get; set; }
    public List<ConsoleLine>? Lines { get; set; }
    public ActivityEntry? Activity { get; set; }
    public NotificationDto? Notification { get; set; }
}

// ---------- Notifications (replace ntfy, app 5.2 / agent 2.3) ----------

/// <summary>A button on a notification, e.g. Approve -> verb "approve", arg = plan id.</summary>
public class NotificationAction
{
    public string Label { get; set; } = "";
    public string Verb { get; set; } = "";
    public string Arg { get; set; } = "";
    /// <summary>The main choice (drawn as the primary button).</summary>
    public bool Primary { get; set; }
}

public class NotificationDto
{
    public string Id { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>info | good | warn | bad</summary>
    public string Severity { get; set; } = "info";
    /// <summary>What it is about: update | crash | lag | player | lab | test | server</summary>
    public string Kind { get; set; } = "server";
    public List<NotificationAction> Actions { get; set; } = new();
    public bool Read { get; set; }
    /// <summary>Set once one of its actions was taken (or the thing it asked about was settled elsewhere), e.g. "Approved from the phone".</summary>
    public string? Resolved { get; set; }
}

public class NotificationList
{
    public List<NotificationDto> Items { get; set; } = new();
    public int Unread { get; set; }
}

/// <summary>Ids to mark read; null or empty marks everything read.</summary>
public class NotificationReadRequest { public List<string>? Ids { get; set; } }
public class NotificationActRequest
{
    public string Id { get; set; } = "";
    public string Verb { get; set; } = "";
    /// <summary>desktop | phone (shown in the activity log)</summary>
    public string Source { get; set; } = "app";
}
/// <summary>Reply to POST /api/notifications/act: what the notification now says ("Approved (phone)").</summary>
public class NotificationActResult
{
    public string Resolved { get; set; } = "";
}
public class PushRegisterRequest
{
    public string Token { get; set; } = "";
    public string Device { get; set; } = "";
}
public class PushStatusDto
{
    /// <summary>A Firebase service-account key is installed on the server.</summary>
    public bool Configured { get; set; }
    public string? ProjectId { get; set; }
    public List<string> Devices { get; set; } = new();
    public string? LastError { get; set; }
    public DateTimeOffset? LastSent { get; set; }
}

// ---------- Players ----------

public class PlayerInfo
{
    public string Name { get; set; } = "";
    public string? Uuid { get; set; }
    public bool Online { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastSeen { get; set; }
    public DateTimeOffset? SessionStart { get; set; }
    public double PlaytimeHours { get; set; }
    public int Sessions { get; set; }
    public int? OpLevel { get; set; }
    public bool Whitelisted { get; set; }
    public bool Banned { get; set; }
    public string? BanReason { get; set; }
    /// <summary>Floodgate (Bedrock via Geyser) players get a "." name prefix and a 0000... uuid.</summary>
    public bool IsBedrock { get; set; }
}

public class ChatLine
{
    public DateTimeOffset Time { get; set; }
    public string Player { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>chat | join | leave | death | advancement</summary>
    public string Kind { get; set; } = "chat";
}

public class PlayersDto
{
    public List<PlayerInfo> Players { get; set; } = new();
    public bool WhitelistEnabled { get; set; }
    public List<ChatLine> RecentEvents { get; set; } = new();
}

public class PlayerActionRequest
{
    /// <summary>op, deop, kick, ban, pardon, whitelist-add, whitelist-remove, gamemode, msg, tp-spawn</summary>
    public string Action { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Arg { get; set; }
}

// ---------- Mods ----------

public class ModInfo
{
    public string FileName { get; set; } = "";
    public string ModId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string? Description { get; set; }
    public bool Enabled { get; set; }
    public long SizeBytes { get; set; }
    public string Sha1 { get; set; } = "";
    public string? Environment { get; set; }
    public string? MinecraftDependency { get; set; }
    public string? ModrinthProjectId { get; set; }
    public string? ModrinthSlug { get; set; }
    public string? ModrinthTitle { get; set; }
    public string? IconUrl { get; set; }
    /// <summary>How the Modrinth project was identified: hash | override | slug | none</summary>
    public string MatchedBy { get; set; } = "none";
    public bool Pinned { get; set; }
    public DateTimeOffset Modified { get; set; }
}

public class ModSettingsRequest
{
    public string ModId { get; set; } = "";
    public bool? Pinned { get; set; }
    /// <summary>Modrinth slug or id. Empty string clears the override.</summary>
    public string? ModrinthProject { get; set; }
}

public class ModToggleRequest { public string FileName { get; set; } = ""; public bool Enabled { get; set; } }

public class ModSearchHit
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public long Downloads { get; set; }
    public string? IconUrl { get; set; }
    public string ServerSide { get; set; } = "";
    public bool CompatibleWithCurrent { get; set; }
    /// <summary>modrinth | vanillatweaks (data pack search)</summary>
    public string Source { get; set; } = "modrinth";
}

public class ModInstallRequest { public string Project { get; set; } = ""; }

// ---------- Packs (data packs of the active world, server resource pack, Geyser's Bedrock packs) ----------

public class DatapackInfo
{
    /// <summary>File or folder name inside &lt;world&gt;/datapacks.</summary>
    public string FileName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public string? Description { get; set; }
    public long SizeBytes { get; set; }
    public bool IsFolder { get; set; }
    public bool Enabled { get; set; }
    public string? ModrinthProjectId { get; set; }
    public string? ModrinthSlug { get; set; }
    public string? IconUrl { get; set; }
    /// <summary>modrinth | vanillatweaks | null (custom; can't be updated automatically)</summary>
    public string? Source { get; set; }
}

public class ResourcePackInfo
{
    /// <summary>server.properties resource-pack (empty = no pack).</summary>
    public string Url { get; set; } = "";
    /// <summary>The file behind the URL when it is served from this server's pack folder, else null.</summary>
    public string? FileName { get; set; }
    public long SizeBytes { get; set; }
    public string? Sha1Set { get; set; }
    public string? Sha1Actual { get; set; }
    /// <summary>ok | mismatch | missing (file gone) | external (hosted elsewhere) | none</summary>
    public string Check { get; set; } = "none";
    public bool Required { get; set; }
    public string Prompt { get; set; } = "";
    /// <summary>True when the server.properties values differ from what the running server loaded (restart to apply).</summary>
    public bool RestartNeeded { get; set; }
    /// <summary>The packs combined into the offered pack, highest priority first.</summary>
    public List<ResourceStackItem> Packs { get; set; } = new();
}

public class ResourceStackItem
{
    public string FileName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public long SizeBytes { get; set; }
    public bool Enabled { get; set; } = true;
}

/// <summary>The whole list in its new order; packs left out are removed.</summary>
public class ResourceStackRequest { public List<ResourceStackEntry> Packs { get; set; } = new(); }
public class ResourceStackEntry { public string FileName { get; set; } = ""; public bool Enabled { get; set; } = true; }

public class BedrockPackInfo
{
    public string FileName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public long SizeBytes { get; set; }
}

public class PacksDto
{
    public string World { get; set; } = "";
    /// <summary>Data pack switches need the server running (they go through /datapack).</summary>
    public bool ServerRunning { get; set; }
    public List<DatapackInfo> Datapacks { get; set; } = new();
    public ResourcePackInfo ResourcePack { get; set; } = new();
    public bool GeyserInstalled { get; set; }
    public List<BedrockPackInfo> BedrockPacks { get; set; } = new();
    /// <summary>Mob Volume mod: server default sound levels (agent 2.6). Null on older agents.</summary>
    public MobVolumeDto? MobVolume { get; set; }
}

/// <summary>
/// The Mob Volume server mod lets each player set how loud chickens, cows, pigs, sheep, pistons,
/// dispensers, minecarts and rain are with /sounds. These are the defaults for players who haven't.
/// </summary>
public class MobVolumeDto
{
    /// <summary>mob-volume-*.jar is in the mods folder.</summary>
    public bool Installed { get; set; }
    /// <summary>Changes apply right away (the agent runs /mobvolume reload); otherwise on the next start.</summary>
    public bool ServerRunning { get; set; }
    /// <summary>The allowed steps in percent (0 = off, 100 = normal).</summary>
    public List<int> Levels { get; set; } = new();
    public List<MobVolumeGroup> Groups { get; set; } = new();
    /// <summary>Packs the mod made (it sends them itself, one per player's levels; they aren't in the lists above).</summary>
    public int JavaPacks { get; set; }
    public long JavaBytes { get; set; }
    public int BedrockPacks { get; set; }
    public long BedrockBytes { get; set; }
}

public class MobVolumeGroup
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public int Default { get; set; }
    /// <summary>How many players picked their own level for this group (they don't follow the default).</summary>
    public int PlayersChanged { get; set; }
}

/// <summary>Group id -> default level. Groups left out keep their current default.</summary>
public class MobVolumeDefaultsRequest { public Dictionary<string, int> Defaults { get; set; } = new(); }

public class DatapackToggleRequest { public string FileName { get; set; } = ""; public bool Enabled { get; set; } }
public class PackFileRequest { public string FileName { get; set; } = ""; }
public class ResourcePackSettingsRequest
{
    public bool? Required { get; set; }
    public string? Prompt { get; set; }
    /// <summary>Stop offering a pack (clears resource-pack; the file stays in the pack folder).</summary>
    public bool Remove { get; set; }
}

// ---------- Updates ----------

public enum UpdatePhase { Idle, Checking, Testing, AwaitingApproval, WaitingForEmpty, Applying, Succeeded, Failed, Blocked }

public class ModChange
{
    /// <summary>mod | datapack (datapack: FileName is in the active world's datapacks folder).</summary>
    public string Kind { get; set; } = "mod";
    /// <summary>Data packs: the new file's name when it differs (names carry the version).</summary>
    public string? ToFileName { get; set; }
    public string FileName { get; set; } = "";
    public string ModId { get; set; } = "";
    public string Name { get; set; } = "";
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    /// <summary>update | current | incompatible | unknown | pinned | disabled</summary>
    public string Status { get; set; } = "";
    public string? Note { get; set; }
    public string? Url { get; set; }
    public string? Sha1 { get; set; }
    public string? Sha512 { get; set; }
    public long Size { get; set; }
    /// <summary>Release notes of the new version (Markdown, from Modrinth).</summary>
    public string? Changelog { get; set; }
    public string? ChangelogUrl { get; set; }
}

public class TestResultDto
{
    public bool Passed { get; set; }
    public DateTimeOffset At { get; set; }
    public double BootSeconds { get; set; }
    public List<string> Problems { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> LoadedMods { get; set; } = new();
    public string LogTail { get; set; } = "";
}

public class UpdatePlanDto
{
    public string Id { get; set; } = "";
    /// <summary>mods (same Minecraft version) | upgrade (new Minecraft version)</summary>
    public string Kind { get; set; } = "mods";
    public string FromMc { get; set; } = "";
    public string ToMc { get; set; } = "";
    public string FromLoader { get; set; } = "";
    public string ToLoader { get; set; } = "";
    public List<ModChange> Changes { get; set; } = new();
    public List<string> Blockers { get; set; } = new();
    public bool Compatible => Blockers.Count == 0;
    public bool HasChanges => FromMc != ToMc || FromLoader != ToLoader || Changes.Any(c => c.Status == "update");
    /// <summary>Hash of the live mods folder + launcher when the plan was made; apply refuses if it changed.</summary>
    public string LiveSignature { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public TestResultDto? Test { get; set; }
    public string Summary { get; set; } = "";
}

public class UpdateStateDto
{
    public UpdatePhase Phase { get; set; }
    public string Message { get; set; } = "";
    public DateTimeOffset? LastCheck { get; set; }
    public string CurrentMc { get; set; } = "";
    public string CurrentLoader { get; set; } = "";
    public string? LatestStableMc { get; set; }
    public string? LatestLoader { get; set; }
    public List<UpdatePlanDto> Plans { get; set; } = new();
    public string? ActivePlanId { get; set; }
    public List<string> Log { get; set; } = new();
    public List<UpdateHistoryEntry> History { get; set; } = new();
}

public class UpdateHistoryEntry
{
    public DateTimeOffset At { get; set; }
    public string Summary { get; set; } = "";
    public string Outcome { get; set; } = "";
}

public class UpdateCheckRequest { public string? TargetMc { get; set; } }
public class PlanRequest { public string PlanId { get; set; } = ""; }

// ---------- Backups ----------

public class BackupInfo
{
    public string Name { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>auto | manual | pre-update | pre-restore | legacy</summary>
    public string Kind { get; set; } = "";
}

public class BackupRequest { public string? Label { get; set; } }
public class RestoreRequest { public string Name { get; set; } = ""; }

// ---------- Config / files / logs ----------

public class PropertiesDto
{
    public string Raw { get; set; } = "";
    public Dictionary<string, string> Values { get; set; } = new();
}

public class FileContent
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
}

public class FileEntry
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset Modified { get; set; }
    public string? Summary { get; set; }
}

public class ServerActionRequest
{
    /// <summary>Seconds of in-game countdown before stopping/restarting (0 = immediately).</summary>
    public int CountdownSeconds { get; set; }
}

// ---------- Agent settings (editable from the app) ----------

public class ScheduledCommand
{
    public bool Enabled { get; set; } = true;
    /// <summary>Local time on the server, "HH:mm".</summary>
    public string Time { get; set; } = "12:00";
    public string Command { get; set; } = "";
}

public class AgentSettings
{
    // Notifications: kept in the agent's list (desktop + phone apps) and pushed to registered phones via Firebase.
    // The Ntfy* fields are left over from agent 2.2 and no longer used.
    public bool NotificationsEnabled { get; set; } = true;
    public string NtfyServer { get; set; } = "https://ntfy.sh";
    public string NtfyTopic { get; set; } = "";
    public string NtfyReplyTopic { get; set; } = "";
    public bool NotifyOnCrash { get; set; } = true;
    public bool NotifyOnJoin { get; set; } = false;
    public bool NotifyOnLowTps { get; set; } = true;
    public double LowTpsMsptThreshold { get; set; } = 45;

    // Updates
    public int UpdateCheckHours { get; set; } = 6;
    public bool AutoTestUpdates { get; set; } = true;
    public bool AllowVersionUpgrades { get; set; } = true;
    public bool ApplyOnlyWhenEmpty { get; set; } = true;
    public int MaxWaitForEmptyHours { get; set; } = 12;
    public bool IncludeBetaMods { get; set; } = false;
    public bool AllowUnverifiedModsOnUpgrade { get; set; } = false;
    public List<string> PinnedMods { get; set; } = new();
    public Dictionary<string, string> ModrinthOverrides { get; set; } = new();
    public string TestJvmArgs { get; set; } = "-Xms1G -Xmx4G";
    public int TestBootTimeoutSeconds { get; set; } = 900;

    // Restarts / backups / scheduled commands
    public string? DailyRestartTime { get; set; } = "05:00";
    public int RestartWarningSeconds { get; set; } = 60;
    public int BackupIntervalHours { get; set; } = 12;
    /// <summary>Total automatic + manual backups kept (safety backups before updates/restores/switches are kept separately).</summary>
    public int BackupKeep { get; set; } = 10;
    /// <summary>Always keep this many of the newest backups.</summary>
    public int BackupKeepRecent { get; set; } = 3;
    /// <summary>Then one per day for this many days (today included).</summary>
    public int BackupKeepDailyDays { get; set; } = 5;
    /// <summary>Then one every this many days until BackupKeep is reached.</summary>
    public int BackupKeepSpacingDays { get; set; } = 2;
    public List<ScheduledCommand> ScheduledCommands { get; set; } = new();

    // Test lab
    /// <summary>Run the backup fire drill automatically once a week (when nobody is online).</summary>
    public bool LabWeeklyDrill { get; set; } = false;
    public string LabWeeklyDay { get; set; } = "Sunday";
    public string LabWeeklyTime { get; set; } = "04:30";
    /// <summary>Phone notification when a long lab test finishes.</summary>
    public bool LabNotifyOnFinish { get; set; } = true;
}

// ---------- Test lab ----------

/// <summary>A test the lab can run, with the options the app should offer before starting it.</summary>
public class LabTestInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Performance tuning | Live server | Safety drills</summary>
    public string Group { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>WPF-UI symbol name for the icon.</summary>
    public string Icon { get; set; } = "BeakerEdit24";
    public string Duration { get; set; } = "";
    /// <summary>Runs a throwaway copy of the server (CPU/RAM heavy); only starts when nobody is online unless forced.</summary>
    public bool UsesSandbox { get; set; }
    /// <summary>Puts noticeable load on the machine; requires an empty server unless forced.</summary>
    public bool Heavy { get; set; }
    public List<LabOption> Options { get; set; } = new();
}

public class LabOption
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>bool | int | choice | text | hidden (filled in by the app itself, not shown)</summary>
    public string Kind { get; set; } = "text";
    public string Default { get; set; } = "";
    public List<string>? Choices { get; set; }
    /// <summary>Display labels for <see cref="Choices"/> (same order).</summary>
    public List<string>? ChoiceLabels { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public string? Help { get; set; }
}

public class LabRunRequest
{
    public string TestId { get; set; } = "";
    public Dictionary<string, string> Options { get; set; } = new();
    /// <summary>Run even though players are online.</summary>
    public bool Force { get; set; }
}

public class LabPoint
{
    public DateTimeOffset T { get; set; }
    public double? Mspt { get; set; }
    public double? P95 { get; set; }
    public int Bots { get; set; }
}

public class LabRunStatus
{
    public string RunId { get; set; } = "";
    public string TestId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>running | done | failed | cancelled</summary>
    public string State { get; set; } = "running";
    public string Phase { get; set; } = "";
    public double Progress { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? Eta { get; set; }
    public List<string> Log { get; set; } = new();
    public List<LabPoint> Live { get; set; } = new();
    public string? ReportId { get; set; }
}

public class LabCell
{
    public string Text { get; set; } = "";
    /// <summary>good | warn | bad | info | skip | null (plain)</summary>
    public string? Severity { get; set; }
    public string? Tooltip { get; set; }
}

public class LabTable
{
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public List<string> Columns { get; set; } = new();
    public List<List<LabCell>> Rows { get; set; } = new();
    public string? Note { get; set; }
    /// <summary>Render cells as a colored heatmap (severity = background) instead of a plain table.</summary>
    public bool Heatmap { get; set; }
}

public class LabFinding
{
    /// <summary>good | info | warn | bad</summary>
    public string Severity { get; set; } = "info";
    public string Text { get; set; } = "";
    public string? Detail { get; set; }
}

/// <summary>A one-click follow-up the app can perform from a report.</summary>
public class LabAction
{
    public string Label { get; set; } = "";
    /// <summary>properties (Args = server.properties keys) | chunky (Args = ChunkyRequest fields) | command (Args["command"]) | copy (Args["text"])</summary>
    public string Kind { get; set; } = "copy";
    public Dictionary<string, string> Args { get; set; } = new();
    /// <summary>Confirmation text shown before running (null = no confirmation).</summary>
    public string? Confirm { get; set; }
}

public class LabReport
{
    public string Id { get; set; } = "";
    public string TestId { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    /// <summary>good | warn | bad | failed | cancelled</summary>
    public string Outcome { get; set; } = "good";
    public string Headline { get; set; } = "";
    public List<LabFinding> Findings { get; set; } = new();
    public List<LabTable> Tables { get; set; } = new();
    public List<LabAction> Actions { get; set; } = new();
    public Dictionary<string, string> Options { get; set; } = new();
    /// <summary>Machine-readable results (e.g. for comparing hardware runs over time).</summary>
    public Dictionary<string, double> Metrics { get; set; } = new();
    public List<string> Log { get; set; } = new();
}

public class LabReportSummary
{
    public string Id { get; set; } = "";
    public string TestId { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset FinishedAt { get; set; }
    public string Outcome { get; set; } = "";
    public string Headline { get; set; } = "";
}

public class LabOverview
{
    public List<LabTestInfo> Tests { get; set; } = new();
    public LabRunStatus? Current { get; set; }
    public List<LabReportSummary> History { get; set; } = new();
}
