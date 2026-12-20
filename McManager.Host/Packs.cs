using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>
/// Server resource packs. Players' games download the pack from a web address, so the host serves each server's
/// combined pack (www/) read-only on its own port: GET /packs/{serverId}/{file}.zip and nothing else.
/// At home that's this PC's network address; when the server is public, one plain-TCP playit tunnel (per machine)
/// points at the same port. The agent reads the address from pack-base-url.txt each time it rebuilds the pack.
/// </summary>
public static class Packs
{
    public static readonly int Port = int.TryParse(Environment.GetEnvironmentVariable("MCM_PACK_PORT"), out var p) ? p : 47803;
    static string AddressFile => Path.Combine(Paths.Data, "playit", "pack-address.txt");
    static string? PublicAddress => File.Exists(AddressFile) ? File.ReadAllText(AddressFile).Trim() is { Length: > 0 } a ? a : null : null;

    public static string BaseUrl(ServerProcess s) =>
        $"http://{(s.Info.PublicAddress != null && PublicAddress is { } pub ? pub : $"{Jobs.LanIp()}:{Port}")}/packs/{s.Info.Id}/";

    /// <summary>Tells the server's agent where its packs are served (read on every rebuild).</summary>
    public static void WriteBase(ServerProcess s) =>
        File.WriteAllText(Path.Combine(Agents.Home(s.Info), "pack-base-url.txt"), BaseUrl(s));

    /// <summary>For a public server: make sure the pack port has a public address too. Not fatal.</summary>
    public static async Task EnsurePublic(ServerProcess s, CancellationToken ct)
    {
        if (s.Info.PublicAddress == null || Playit.Secret == null || PublicAddress != null) return;
        try
        {
            var addr = await Playit.EnsureTunnel("McManager packs", Port, null, "tcp", ct);
            Directory.CreateDirectory(Path.GetDirectoryName(AddressFile)!);
            File.WriteAllText(AddressFile, addr);
        }
        catch (Exception e) { Console.Error.WriteLine($"playit packs: {e.Message}"); }
    }

    /// <summary>After the address changed (went public): point the server at the new address if it offers packs.</summary>
    public static async Task Refresh(ServerProcess s, CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(s.Dir, "www"))) return;
        await EnsurePublic(s, ct);
        WriteBase(s);
        try
        {
            var info = await Agents.Get(s.Info.Id, "/api/packs", ct);
            var list = info?["resourcePack"]?["packs"] as JsonArray;
            if (list == null || list.Count == 0) return;
            var packs = list.Select(x => new { fileName = x?["fileName"]?.GetValue<string>(), enabled = x?["enabled"]?.GetValue<bool>() ?? false }).ToArray();
            await Agents.Post(s.Info.Id, "/api/packs/resource/stack", new { packs }, ct);
        }
        catch (Exception e) { Console.Error.WriteLine($"packs refresh: {e.Message}"); }
    }

    public static async Task<JsonNode?> Upload(ServerProcess s, string name, byte[] data, CancellationToken ct)
    {
        await EnsurePublic(s, ct);
        WriteBase(s);
        using var res = await Agents.Send(s.Info.Id, HttpMethod.Post, $"/api/packs/resource/upload?name={Uri.EscapeDataString(name)}", new ByteArrayContent(data), ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            string? err = null; try { err = JsonNode.Parse(text)?["error"]?.GetValue<string>(); } catch { }
            throw new InvalidOperationException(err ?? $"Couldn't add the pack ({(int)res.StatusCode})");
        }
        return JsonNode.Parse(text);
    }

    /// <summary>The only thing the pack port answers: a .zip from one server's www folder.</summary>
    public static async Task Serve(HttpContext ctx)
    {
        var parts = (ctx.Request.Path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (ctx.Request.Method is not ("GET" or "HEAD") || parts.Length != 3 || parts[0] != "packs" ||
            ServerManager.Get(parts[1]) is not { } s || !parts[2].EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
            parts[2].Contains("..") || parts[2].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ctx.Response.StatusCode = 404; return;
        }
        var file = Path.Combine(s.Dir, "www", parts[2]);
        if (!File.Exists(file)) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.ContentType = "application/zip";
        ctx.Response.ContentLength = new FileInfo(file).Length;
        if (ctx.Request.Method == "HEAD") return;
        await ctx.Response.SendFileAsync(file, ctx.RequestAborted);
    }
}
