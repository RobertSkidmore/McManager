using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace McManager.Agent;

/// <summary>Thin client for the parts of the Modrinth v2 API and Fabric meta API the agent uses.</summary>
public class Modrinth
{
    private readonly HttpClient _http;

    public Modrinth()
    {
        _http = new HttpClient { BaseAddress = new Uri("https://api.modrinth.com/v2/"), Timeout = TimeSpan.FromSeconds(60) };
        // Modrinth asks for an identifying User-Agent.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("mcmanager-agent/1.0 (self-hosted Minecraft server manager)");
    }

    public class MrFile
    {
        [JsonPropertyName("hashes")] public Dictionary<string, string> Hashes { get; set; } = new();
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("filename")] public string Filename { get; set; } = "";
        [JsonPropertyName("primary")] public bool Primary { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    public class MrVersion
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("version_number")] public string VersionNumber { get; set; } = "";
        [JsonPropertyName("version_type")] public string VersionType { get; set; } = "";
        [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; } = new();
        [JsonPropertyName("loaders")] public List<string> Loaders { get; set; } = new();
        [JsonPropertyName("date_published")] public DateTimeOffset DatePublished { get; set; }
        [JsonPropertyName("files")] public List<MrFile> Files { get; set; } = new();
        [JsonPropertyName("dependencies")] public List<MrDependency> Dependencies { get; set; } = new();
        [JsonPropertyName("changelog")] public string? Changelog { get; set; }

        public MrFile? PrimaryFile => Files.FirstOrDefault(f => f.Primary) ?? Files.FirstOrDefault();
    }

    public class MrDependency
    {
        [JsonPropertyName("project_id")] public string? ProjectId { get; set; }
        [JsonPropertyName("version_id")] public string? VersionId { get; set; }
        [JsonPropertyName("dependency_type")] public string DependencyType { get; set; } = "";
    }

    public class MrProject
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("slug")] public string Slug { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("icon_url")] public string? IconUrl { get; set; }
        [JsonPropertyName("loaders")] public List<string> Loaders { get; set; } = new();
        [JsonPropertyName("server_side")] public string ServerSide { get; set; } = "";
        [JsonPropertyName("game_versions")] public List<string> GameVersions { get; set; } = new();
    }

    public class MrSearchResult
    {
        [JsonPropertyName("hits")] public List<MrHit> Hits { get; set; } = new();
    }

    public class MrHit
    {
        [JsonPropertyName("project_id")] public string ProjectId { get; set; } = "";
        [JsonPropertyName("slug")] public string Slug { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("downloads")] public long Downloads { get; set; }
        [JsonPropertyName("icon_url")] public string? IconUrl { get; set; }
        [JsonPropertyName("server_side")] public string ServerSide { get; set; } = "";
        [JsonPropertyName("versions")] public List<string> Versions { get; set; } = new();
    }

    /// <summary>sha1 -> version that file belongs to (only for files Modrinth knows).</summary>
    public async Task<Dictionary<string, MrVersion>> VersionsFromHashesAsync(IEnumerable<string> sha1s, CancellationToken ct)
    {
        var list = sha1s.Distinct().ToList();
        if (list.Count == 0) return new();
        using var resp = await _http.PostAsJsonAsync("version_files", new { hashes = list, algorithm = "sha1" }, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<Dictionary<string, MrVersion>>(cancellationToken: ct) ?? new();
    }

    public async Task<List<MrProject>> ProjectsAsync(IEnumerable<string> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return new();
        var q = Uri.EscapeDataString(JsonSerializer.Serialize(list));
        return await _http.GetFromJsonAsync<List<MrProject>>($"projects?ids={q}", ct) ?? new();
    }

    public async Task<MrProject?> ProjectAsync(string idOrSlug, CancellationToken ct)
    {
        using var resp = await _http.GetAsync($"project/{Uri.EscapeDataString(idOrSlug)}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<MrProject>(cancellationToken: ct);
    }

    /// <summary>All versions of a project for a loader + game version, newest first.</summary>
    public async Task<List<MrVersion>> ProjectVersionsAsync(string idOrSlug, string loader, string gameVersion, CancellationToken ct)
    {
        var loaders = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { loader }));
        var games = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion }));
        using var resp = await _http.GetAsync($"project/{Uri.EscapeDataString(idOrSlug)}/version?loaders={loaders}&game_versions={games}", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return new();
        resp.EnsureSuccessStatusCode();
        var list = await resp.Content.ReadFromJsonAsync<List<MrVersion>>(cancellationToken: ct) ?? new();
        return list.OrderByDescending(v => v.DatePublished).ToList();
    }

    public async Task<List<MrHit>> SearchAsync(string query, string gameVersion, CancellationToken ct, string projectType = "mod")
    {
        var facets = Uri.EscapeDataString(JsonSerializer.Serialize(projectType == "mod" ? new[]
        {
            new[] { "categories:fabric" },
            new[] { "project_type:mod" },
            new[] { "server_side:required", "server_side:optional" },
        } : new[] { new[] { "project_type:" + projectType } }));
        var r = await _http.GetFromJsonAsync<MrSearchResult>(
            $"search?query={Uri.EscapeDataString(query)}&facets={facets}&limit=25", ct);
        return r?.Hits ?? new();
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    // ---------------- Fabric meta ----------------

    public class FabricGame { [JsonPropertyName("version")] public string Version { get; set; } = ""; [JsonPropertyName("stable")] public bool Stable { get; set; } }
    public class FabricLoader { [JsonPropertyName("version")] public string Version { get; set; } = ""; [JsonPropertyName("stable")] public bool Stable { get; set; } }

    private static readonly HttpClient Meta = CreateMeta();
    private static HttpClient CreateMeta()
    {
        var h = new HttpClient { BaseAddress = new Uri("https://meta.fabricmc.net/v2/"), Timeout = TimeSpan.FromSeconds(60) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("mcmanager-agent/1.0");
        return h;
    }

    /// <summary>Stable Minecraft versions Fabric supports, newest first.</summary>
    public async Task<List<string>> FabricStableGameVersionsAsync(CancellationToken ct)
    {
        var list = await Meta.GetFromJsonAsync<List<FabricGame>>("versions/game", ct) ?? new();
        return list.Where(g => g.Stable).Select(g => g.Version).ToList();
    }

    public async Task<string?> FabricLatestLoaderAsync(CancellationToken ct)
    {
        var list = await Meta.GetFromJsonAsync<List<FabricLoader>>("versions/loader", ct) ?? new();
        return list.FirstOrDefault(l => l.Stable)?.Version;
    }

    public async Task<string?> FabricLatestInstallerAsync(CancellationToken ct)
    {
        var list = await Meta.GetFromJsonAsync<List<FabricLoader>>("versions/installer", ct) ?? new();
        return list.FirstOrDefault(l => l.Stable)?.Version;
    }

    /// <summary>Is there a loader build for this game version (i.e. does Fabric support it)?</summary>
    public async Task<bool> FabricSupportsAsync(string game, string loader, CancellationToken ct)
    {
        using var resp = await Meta.GetAsync($"versions/loader/{Uri.EscapeDataString(game)}/{Uri.EscapeDataString(loader)}", ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<byte[]> FabricServerLauncherAsync(string game, string loader, string installer, CancellationToken ct)
    {
        using var resp = await Meta.GetAsync(
            $"versions/loader/{Uri.EscapeDataString(game)}/{Uri.EscapeDataString(loader)}/{Uri.EscapeDataString(installer)}/server/jar", ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }
}
