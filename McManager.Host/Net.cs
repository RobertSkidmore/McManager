using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McManager.Host;

/// <summary>Shared HTTP client with a generic user agent (no personal details).</summary>
public static class Net
{
    public static readonly HttpClient Http = Make();

    static HttpClient Make()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("McManager-Host/1.0");
        return h;
    }

    public static async Task<JsonNode> Json(string url, CancellationToken ct = default)
    {
        using var r = await Http.GetAsync(url, ct);
        r.EnsureSuccessStatusCode();
        return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)) ?? throw new InvalidDataException($"Empty JSON from {url}");
    }

    public static async Task<T?> Json<T>(string url, CancellationToken ct = default) => await Http.GetFromJsonAsync<T>(url, ct);

    /// <summary>Downloads to a temp file then moves it into place, reporting 0..1 progress.</summary>
    public static async Task Download(string url, string dest, Action<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var tmp = dest + ".part";
        using (var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            r.EnsureSuccessStatusCode();
            var total = r.Content.Headers.ContentLength ?? -1;
            await using var src = await r.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(tmp);
            var buf = new byte[1 << 16]; long got = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                if (total > 0 && (DateTime.UtcNow - last).TotalMilliseconds > 150) { progress?.Invoke((double)got / total); last = DateTime.UtcNow; }
            }
        }
        File.Move(tmp, dest, true);
        progress?.Invoke(1);
    }

    public static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}
