using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>
/// Free public address through playit.gg. One approval per machine ("claim"), then one tunnel per server.
/// API shapes follow the open-source playit agent (packages/api_client/src/api.rs, v2.1.1).
/// </summary>
public static class Playit
{
    const string Api = "https://api.playit.gg";
    const string Version = "v2.1.1";
    static string Dir => Paths.Dir(Path.Combine(Paths.Data, "playit"));
    static string SecretFile => Path.Combine(Dir, "secret.txt");
    static Process? daemon;

    public static string? Secret => File.Exists(SecretFile) ? File.ReadAllText(SecretFile).Trim() : null;

    static async Task<JsonNode?> Call(string path, object body, string? secret, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Api + path) { Content = JsonContent.Create(body) };
        if (secret != null) req.Headers.TryAddWithoutValidation("Authorization", "Agent-Key " + secret);
        using var r = await Net.Http.SendAsync(req, ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        var j = JsonNode.Parse(text);
        var status = j?["status"]?.GetValue<string>();
        if (status == "success") return j!["data"];
        throw new PlayitError(path, j?["data"]?.ToJsonString() ?? text);
    }

    public class PlayitError(string path, string detail) : Exception($"playit.gg {path}: {detail}") { public string Detail { get; } = detail; }

    public record Claim(string Code, string Url);

    public static Claim NewClaim()
    {
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
        return new Claim(code, $"https://playit.gg/claim/{code}");
    }

    /// <summary>Waits for the person to approve in their browser, then saves the agent secret for this machine.</summary>
    public static async Task<string> WaitForClaim(Claim c, Action<string> status, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(15);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The approval wasn't finished in time");
            var s = (await Call("/claim/setup", new { code = c.Code, agent_type = "self-managed", version = "mcmanager 1.0" }, null, ct))?.GetValue<string>();
            status(s ?? "");
            if (s == "UserAccepted") break;
            if (s == "UserRejected") throw new OperationCanceledException("The approval was declined");
            await Task.Delay(1500, ct);
        }
        for (var i = 0; i < 30; i++)
        {
            try
            {
                var d = await Call("/claim/exchange", new { code = c.Code }, null, ct);
                var key = d?["secret_key"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(key)) { File.WriteAllText(SecretFile, key); return key; }
            }
            catch (PlayitError e) when (e.Detail.Contains("NotAccepted") || e.Detail.Contains("NotSetup")) { }
            await Task.Delay(2000, ct);
        }
        throw new TimeoutException("playit.gg didn't hand over the key");
    }

    /// <summary>Creates (or finds) a Minecraft Java tunnel to this server's port and returns the public address.</summary>
    public static Task<string> EnsureTunnel(ServerProcess s, CancellationToken ct) => EnsureTunnel(s, s.Info.Port, false, ct);

    /// <summary>Java (TCP) or Bedrock (UDP) tunnel to a local port; returns the public address.</summary>
    public static Task<string> EnsureTunnel(ServerProcess s, int port, bool bedrock, CancellationToken ct) =>
        EnsureTunnel((s.Info.Name.Length > 22 ? s.Info.Name[..22] : s.Info.Name) + (bedrock ? " Bedrock" : ""), port,
            bedrock ? "minecraft-bedrock" : "minecraft-java", bedrock ? "udp" : "tcp", ct);

    /// <summary>Any tunnel (kind null = plain TCP, e.g. the resource pack web port); returns the public address.</summary>
    public static async Task<string> EnsureTunnel(string name, int port, string? kind, string portType, CancellationToken ct)
    {
        var secret = Secret ?? throw new InvalidOperationException("Not connected to playit.gg");
        var run = await Call("/agents/rundata", new { }, secret, ct);
        var agentId = run!["agent_id"]!.GetValue<string>();
        var existing = FindTunnel(run, port, kind);
        if (existing == null)
        {
            await Call("/tunnels/create", new
            {
                name,
                tunnel_type = kind,
                port_type = portType,
                port_count = 1,
                origin = new { type = "agent", data = new { agent_id = agentId, local_ip = "127.0.0.1", local_port = port } },
                enabled = true,
                alloc = (object?)null,
                firewall_id = (object?)null,
                proxy_protocol = (object?)null,
            }, secret, ct);
        }
        // The public address is assigned shortly after creation.
        for (var i = 0; i < 40; i++)
        {
            run = await Call("/agents/rundata", new { }, secret, ct);
            var t = FindTunnel(run!, port, kind);
            var addr = t == null ? null : Address(t, kind != "minecraft-java");
            if (addr != null) return addr;
            await Task.Delay(1500, ct);
        }
        throw new TimeoutException("playit.gg made the tunnel but no address arrived yet");
    }

    /// <summary>Deletes the tunnel to a local port (if there is one).</summary>
    public static async Task RemoveTunnel(int port, string? kind, CancellationToken ct)
    {
        var secret = Secret ?? throw new InvalidOperationException("Not connected to playit.gg");
        var run = await Call("/agents/rundata", new { }, secret, ct);
        if (FindTunnel(run!, port, kind)?["id"]?.GetValue<string>() is { } id) await Call("/tunnels/delete", new { tunnel_id = id }, secret, ct);
    }

    static JsonNode? FindTunnel(JsonNode run, int port, string? kind) =>
        run["tunnels"]?.AsArray().FirstOrDefault(t => t?["local_port"]?.GetValue<int>() == port &&
            (kind == null ? t?["tunnel_type"] is null : (t?["tunnel_type"]?.GetValue<string>() ?? "minecraft-java") == kind));

    static string? Address(JsonNode t, bool needsPort = false)
    {
        var custom = t["custom_domain"]?.GetValue<string>();
        var dom = string.IsNullOrEmpty(custom) ? t["assigned_domain"]?.GetValue<string>() : custom;
        if (string.IsNullOrEmpty(dom)) return null;
        var port = t["port"]?["from"]?.GetValue<int>();
        if (needsPort) return port is > 0 ? $"{dom}:{port}" : null; // Bedrock and plain TCP always need the port
        // joinmc.link names carry an SRV record, so players don't need the port.
        if (dom.EndsWith(".joinmc.link")) return dom;
        return port is > 0 and not 25565 ? $"{dom}:{port}" : dom;
    }

    /// <summary>Keeps the playit traffic daemon running (one per machine, for all servers).</summary>
    public static async Task EnsureDaemon(CancellationToken ct)
    {
        var secret = Secret;
        if (secret == null || daemon is { HasExited: false }) return;
        var win = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var exe = Path.Combine(Paths.Tools, win ? "playitd.exe" : "playitd");
        if (!File.Exists(exe))
        {
            var asset = win ? "playitd-windows-x86_64-signed.exe" : RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "playit-linux-aarch64" : "playit-linux-amd64";
            await Net.Download($"https://github.com/playit-cloud/playit-agent/releases/download/{Version}/{asset}", exe, null, ct);
            if (!win) File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("--secret-path"); psi.ArgumentList.Add(SecretFile);
        psi.ArgumentList.Add("--socket-path"); psi.ArgumentList.Add(win ? @"\\.\pipe\mcmanager-playitd" : Path.Combine(Dir, "playitd.sock"));
        psi.ArgumentList.Add("-l"); psi.ArgumentList.Add(Path.Combine(Paths.Logs, "playit.log"));
        daemon = Process.Start(psi);
        daemon!.OutputDataReceived += (_, _) => { };
        daemon.ErrorDataReceived += (_, _) => { };
        daemon.BeginOutputReadLine(); daemon.BeginErrorReadLine();
    }

    public static void StartFor(ServerProcess s)
    {
        if (s.Info.PublicAddress != null && Secret != null) _ = EnsureDaemon(CancellationToken.None);
    }

    public static void StopDaemon() { try { if (daemon is { HasExited: false }) daemon.Kill(true); } catch { } }
}
