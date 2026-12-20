using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace McManager.Host;

/// <summary>
/// "Let Bedrock players join" (phones, consoles, Windows Bedrock): Geyser + Floodgate as Fabric mods.
/// Each server gets its own port pair: UDP p (RakNet, plus TCP p for NetherNet signaling) and UDP p+1 (NetherNet),
/// because Geyser now needs both ("both" transport) and another server on the machine may already use 19132.
/// Bedrock players sign in with Xbox; Floodgate lets them in without a Java account.
/// </summary>
public static class Bedrock
{
    const string Geyser = "wKkoqHrH", Floodgate = "bWrNNfkb";
    static readonly Dictionary<string, (bool ok, DateTime at)> availCache = [];

    /// <summary>True when Geyser and Floodgate both have a Fabric build for this Minecraft version.</summary>
    public static async Task<bool> Available(string mc, CancellationToken ct)
    {
        lock (availCache) if (availCache.TryGetValue(mc, out var c) && DateTime.UtcNow - c.at < TimeSpan.FromHours(1)) return c.ok;
        var ok = true;
        foreach (var p in new[] { Geyser, Floodgate })
        {
            var url = $"https://api.modrinth.com/v2/project/{p}/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%22{Uri.EscapeDataString(mc)}%22%5D";
            var list = await Net.Json(url, ct);
            if (list is not JsonArray a || a.Count == 0) { ok = false; break; }
        }
        lock (availCache) availCache[mc] = (ok, DateTime.UtcNow);
        return ok;
    }

    public static async Task<JsonObject> Status(ServerProcess s, CancellationToken ct)
    {
        var mods = await InstalledMods(s, ct);
        var on = mods.Any(m => m.project == Geyser && m.enabled) && mods.Any(m => m.project == Floodgate && m.enabled);
        bool available;
        try { available = on || await Available(s.Info.Minecraft, ct); } catch { available = false; }
        return new JsonObject
        {
            ["available"] = available,
            ["enabled"] = on,
            ["minecraft"] = s.Info.Minecraft,
            ["port"] = s.Info.BedrockPort > 0 ? s.Info.BedrockPort : null,
            ["lanAddress"] = on && s.Info.BedrockPort > 0 ? Jobs.LanIp() : null,
            ["publicAddress"] = on ? s.Info.BedrockAddress : null,
        };
    }

    public static async Task<JsonObject> Set(ServerProcess s, bool enable, CancellationToken ct)
    {
        var mods = await InstalledMods(s, ct);
        if (enable)
        {
            if (!await Available(s.Info.Minecraft, ct))
                throw new InvalidOperationException($"Bedrock support isn't out for Minecraft {s.Info.Minecraft} yet. It usually follows within a few weeks");
            if (s.Info.BedrockPort == 0) { s.Info.BedrockPort = FreePortPair(s.Info.Id); ServerManager.Save(s); }
            foreach (var p in new[] { Geyser, Floodgate })
            {
                var have = mods.FirstOrDefault(m => m.project == p);
                if (have.file == null) await Agents.Post(s.Info.Id, "/api/mods/install", new { project = p }, ct);
                else if (!have.enabled) await Agents.Post(s.Info.Id, "/api/mods/toggle", new { fileName = have.file, enabled = true }, ct);
            }
            WriteConfig(s);
            if (Playit.Secret != null && s.Info.PublicAddress != null)
            {
                try { s.Info.BedrockAddress = await Playit.EnsureTunnel(s, s.Info.BedrockPort, bedrock: true, ct); ServerManager.Save(s); }
                catch (Exception e) { Console.Error.WriteLine($"playit bedrock: {e.Message}"); }
            }
        }
        else
        {
            foreach (var m in mods.Where(m => (m.project == Geyser || m.project == Floodgate) && m.enabled))
                await Agents.Post(s.Info.Id, "/api/mods/toggle", new { fileName = m.file, enabled = false }, ct);
        }
        await RestartIfRunning(s, ct);
        return await Status(s, ct);
    }

    /// <summary>Bedrock players aren't in Mojang's name list, so they go on Floodgate's own whitelist by gamertag.</summary>
    public static async Task<string> Allow(ServerProcess s, string gamertag, CancellationToken ct)
    {
        var before = (await ConsoleLines(s, ct)).Count;
        var r = await Agents.Post(s.Info.Id, "/api/console", new { command = $"fwhitelist add {gamertag}" }, ct);
        if (r?["ok"]?.GetValue<bool>() != true) throw new InvalidOperationException("Start the server first");
        // Floodgate looks the gamertag up in the background and answers in the server log.
        for (var i = 0; i < 16; i++)
        {
            await Task.Delay(500, ct);
            var lines = await ConsoleLines(s, ct);
            foreach (var l in lines.Skip(Math.Min(before, lines.Count)))
            {
                if (l.Contains("unable to find", StringComparison.OrdinalIgnoreCase) || l.Contains("Unable to find user", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Xbox doesn't know {gamertag} yet here. Ask them to try joining once (they'll be turned away), then add them again");
                if (l.Contains("already", StringComparison.OrdinalIgnoreCase) && l.Contains("whitelist", StringComparison.OrdinalIgnoreCase)) return "already";
                if (l.Contains("added", StringComparison.OrdinalIgnoreCase) && l.Contains("whitelist", StringComparison.OrdinalIgnoreCase)) return "added";
            }
        }
        return "sent";
    }

    static async Task<List<string>> ConsoleLines(ServerProcess s, CancellationToken ct) =>
        ((await Agents.Get(s.Info.Id, "/api/console", ct))?["lines"] as JsonArray ?? []).Select(l => l?["text"]?.ToString() ?? "").ToList();

    /// <summary>Geyser's settings: our port pair, both transports, Floodgate sign-in. Geyser fills in everything else.</summary>
    static void WriteConfig(ServerProcess s)
    {
        var dir = Path.Combine(s.Dir, "config", "Geyser-Fabric");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "config.yml");
        int p = s.Info.BedrockPort;
        if (!File.Exists(file))
        {
            File.WriteAllText(file, $"""
                bedrock:
                  address: 0.0.0.0
                  port: {p}
                  webrtc-port: {p + 1}
                  transport: both
                java:
                  auth-type: floodgate
                motd:
                  passthrough-motd: true
                  passthrough-player-counts: true
                gameplay:
                  server-name: "{s.Info.Name.Replace("\"", "")}"
                """ + "\n");
            return;
        }
        var t = File.ReadAllText(file);
        t = Regex.Replace(t, @"(?m)^(  port:) \d+", $"$1 {p}");
        t = Regex.Replace(t, @"(?m)^(  webrtc-port:) \d+", $"$1 {p + 1}");
        t = Regex.Replace(t, @"(?m)^(  transport:) \S+", "$1 both");
        t = Regex.Replace(t, @"(?m)^(  auth-type:) \S+", "$1 floodgate");
        File.WriteAllText(file, t);
    }

    static async Task RestartIfRunning(ServerProcess s, CancellationToken ct)
    {
        try
        {
            var st = await Agents.Get(s.Info.Id, "/api/status", ct);
            var state = st?["state"]?.GetValue<string>();
            if (state is "Running" or "Starting" or "Paused") await Agents.Post(s.Info.Id, "/api/server/restart", new { }, ct);
        }
        catch (Exception e) { Console.Error.WriteLine($"bedrock restart: {e.Message}"); }
    }

    static async Task<List<(string? project, string? file, bool enabled)>> InstalledMods(ServerProcess s, CancellationToken ct)
    {
        var list = await Agents.Get(s.Info.Id, "/api/mods", ct) as JsonArray ?? [];
        return list.Select(m => (m?["modrinthProjectId"]?.GetValue<string>(), m?["fileName"]?.GetValue<string>(), m?["enabled"]?.GetValue<bool>() ?? false)).ToList();
    }

    /// <summary>A UDP port p and p+1 (and TCP p) nobody uses: 19132 first, since that's what Bedrock tries by default.</summary>
    static int FreePortPair(string selfId)
    {
        var taken = ServerManager.List.Where(x => x.Info.Id != selfId).Select(x => x.Info.BedrockPort).Where(x => x > 0).ToHashSet();
        for (var p = 19132; p < 19132 + 400; p += 2)
            if (!taken.Contains(p) && !taken.Contains(p + 1) && !taken.Contains(p - 1) && UdpFree(p) && UdpFree(p + 1) && TcpFree(p)) return p;
        throw new InvalidOperationException("No free network port for Bedrock players");
    }

    static bool UdpFree(int p) { try { using var u = new UdpClient(new IPEndPoint(IPAddress.Any, p)); return true; } catch { return false; } }
    static bool TcpFree(int p) { try { var l = new TcpListener(IPAddress.Any, p); l.Start(); l.Stop(); return true; } catch { return false; } }
}
