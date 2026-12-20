using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using McManager.Shared;

namespace McManager.Agent;

/// <summary>
/// Notifications (agent 2.3, replaces ntfy).
///
/// Every notification is kept in one list (~/mcmanager/data/notifications.json, newest 300) that the
/// desktop and phone apps show in their Notifications tab, and is announced on the live stream.
/// When enabled, it is also pushed to every registered phone through Firebase Cloud Messaging
/// (HTTP v1 API, signed with the service-account key in ~/mcmanager/fcm-service-account.json).
///
/// Buttons (Approve / Decline) are not links: the app calls POST /api/notifications/act with the
/// notification id and the verb, over Tailscale with the normal API token. An action only counts if
/// it is one of that notification's own buttons and the notification isn't settled yet, and the
/// update service still checks that the plan id is the one awaiting approval.
/// </summary>
public class Notifier
{
    private const int Keep = 300;
    private readonly SettingsStore _settings;
    private readonly ConsoleLog _console;
    private readonly string _path, _devicesPath;
    private readonly object _gate = new();
    private readonly List<NotificationDto> _items;
    private readonly Dictionary<string, string> _devices; // FCM token -> device name
    private readonly Fcm _fcm;

    /// <summary>(verb, argument, source) e.g. ("approve", planId, "phone").</summary>
    public event Action<string, string, string>? ReplyReceived;
    public event Action<NotificationDto>? Added;
    public string? LastError => _fcm.LastError;

    public Notifier(AgentConfig cfg, SettingsStore settings, ConsoleLog console)
    {
        _settings = settings;
        _console = console;
        _path = Path.Combine(cfg.StateDir, "notifications.json");
        _devicesPath = Path.Combine(cfg.StateDir, "push-devices.json");
        _items = JsonFile.Load<List<NotificationDto>>(_path);
        _devices = JsonFile.Load<Dictionary<string, string>>(_devicesPath);
        _fcm = new Fcm(Path.Combine(AgentConfig.DataDir, "fcm-service-account.json"), console);
    }

    /// <summary>A button: Label shown, Body = "verb argument" (e.g. "approve plan-123").</summary>
    public record NtfyAction(string Label, string Body);

    /// <summary>
    /// Records a notification and pushes it to phones. Kept for the callers written for ntfy:
    /// priority 4 = warning, 5 = error; tags only pick the Kind.
    /// </summary>
    public async Task<bool> SendAsync(string title, string message, int priority = 3, string[]? tags = null,
        IEnumerable<NtfyAction>? actions = null, bool force = false)
    {
        var acts = (actions ?? []).Select((a, i) =>
        {
            var parts = a.Body.Split(' ', 2);
            return new NotificationAction { Label = a.Label, Verb = parts[0], Arg = parts.Length > 1 ? parts[1] : "", Primary = i == 0 };
        }).ToList();
        var n = new NotificationDto
        {
            Id = AgentConfig.RandomToken(9),
            At = DateTimeOffset.Now,
            Title = title,
            Message = message,
            Severity = priority >= 5 ? "bad" : priority == 4 || acts.Count > 0 ? "warn" : tags?.Any(t => t is "tada" or "white_check_mark") == true ? "good" : "info",
            Kind = KindFor(title, tags),
            Actions = acts,
        };
        lock (_gate)
        {
            _items.Insert(0, n);
            if (_items.Count > Keep) _items.RemoveRange(Keep, _items.Count - Keep);
            JsonFile.Save(_path, _items);
        }
        Added?.Invoke(n);

        if (!_settings.Current.NotificationsEnabled && !force) return true;
        return await PushAsync(n);
    }

    private static string KindFor(string title, string[]? tags)
    {
        var t = title.ToLowerInvariant();
        if (t.Contains("update") || t.Contains("upgrade") || t.Contains("minecraft 2")) return "update";
        if (t.Contains("crash")) return "crash";
        if (t.Contains("lag")) return "lag";
        if (t.Contains("player") || t.Contains("joined")) return "player";
        if (t.StartsWith("test lab")) return "lab";
        if (t.StartsWith("test notification")) return "test";
        return "server";
    }

    private async Task<bool> PushAsync(NotificationDto n)
    {
        Dictionary<string, string> devices;
        lock (_gate) devices = new(_devices);
        if (devices.Count == 0 || !_fcm.Configured) return false;
        var ok = false;
        foreach (var token in devices.Keys)
        {
            var result = await _fcm.SendAsync(token, n);
            if (result == Fcm.Result.Sent) ok = true;
            else if (result == Fcm.Result.Unregistered)
                lock (_gate) { _devices.Remove(token); JsonFile.Save(_devicesPath, _devices); }
        }
        return ok;
    }

    // ------------------------------------------------------------------ API

    public NotificationList List(int max)
    {
        lock (_gate)
            return new NotificationList { Items = _items.Take(Math.Clamp(max, 1, Keep)).ToList(), Unread = _items.Count(i => !i.Read) };
    }

    public int Unread { get { lock (_gate) return _items.Count(i => !i.Read); } }

    public void MarkRead(List<string>? ids)
    {
        lock (_gate)
        {
            foreach (var i in _items)
                if (ids == null || ids.Count == 0 || ids.Contains(i.Id)) i.Read = true;
            JsonFile.Save(_path, _items);
        }
    }

    public void Clear()
    {
        lock (_gate) { _items.RemoveAll(i => i.Actions.Count == 0 || i.Resolved != null); JsonFile.Save(_path, _items); }
    }

    /// <summary>
    /// Runs one of a notification's own buttons and returns what the notification says afterwards
    /// ("Approved (phone)"). The apps hide the buttons as soon as they get this back. A tap on a
    /// notification that is already settled (answered on the other device) just returns that answer,
    /// and one whose question has gone away (a newer update replaced it) is settled as such, so no
    /// notification keeps buttons that do nothing.
    /// </summary>
    public string Act(NotificationActRequest req)
    {
        NotificationAction action;
        lock (_gate)
        {
            var n = _items.FirstOrDefault(i => i.Id == req.Id) ?? throw new FileNotFoundException("That notification no longer exists");
            if (n.Resolved != null) return n.Resolved;
            action = n.Actions.FirstOrDefault(a => a.Verb == req.Verb) ?? throw new ArgumentException("Unknown action");
            n.Read = true;
            JsonFile.Save(_path, _items);
        }
        var source = req.Source is "phone" or "desktop" ? req.Source : "app";
        // Handlers settle the notification themselves (UpdateService calls Resolve before its first await).
        ReplyReceived?.Invoke(action.Verb, action.Arg, source);
        lock (_gate)
        {
            var n = _items.FirstOrDefault(i => i.Id == req.Id);
            if (n?.Resolved != null) return n.Resolved;
        }
        Resolve(action.Arg, "No longer waiting for an answer");
        lock (_gate) return _items.FirstOrDefault(i => i.Id == req.Id)?.Resolved ?? "No longer waiting for an answer";
    }

    /// <summary>
    /// Marks every notification whose buttons are about this argument (e.g. a plan id) as settled, and
    /// tells the phones, which shrink that notification to one line without buttons.
    /// </summary>
    public void Resolve(string arg, string how)
    {
        List<NotificationDto> settled;
        lock (_gate)
        {
            settled = _items.Where(i => i.Resolved == null && i.Actions.Any(a => a.Arg == arg)).ToList();
            foreach (var n in settled)
            {
                n.Resolved = how;
                n.Read = true;
            }
            if (settled.Count > 0) JsonFile.Save(_path, _items);
        }
        foreach (var n in settled) _ = PushSettledAsync(n);
    }

    private async Task PushSettledAsync(NotificationDto n)
    {
        Dictionary<string, string> devices;
        lock (_gate) devices = new(_devices);
        if (devices.Count == 0 || !_fcm.Configured || !_settings.Current.NotificationsEnabled) return;
        var data = new JsonObject { ["type"] = "settled", ["id"] = n.Id, ["title"] = n.Title, ["resolved"] = n.Resolved };
        foreach (var token in devices.Keys) await _fcm.SendDataAsync(token, data);
    }

    public void Register(PushRegisterRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Token) || req.Token.Length > 4096) throw new ArgumentException("Missing push token");
        lock (_gate)
        {
            _devices[req.Token.Trim()] = string.IsNullOrWhiteSpace(req.Device) ? "Phone" : req.Device.Trim()[..Math.Min(60, req.Device.Trim().Length)];
            JsonFile.Save(_devicesPath, _devices);
        }
        _console.Agent($"Phone registered for notifications: {req.Device}");
    }

    public void Unregister(PushRegisterRequest req)
    {
        lock (_gate) { if (_devices.Remove(req.Token.Trim())) JsonFile.Save(_devicesPath, _devices); }
    }

    public PushStatusDto PushStatus()
    {
        lock (_gate)
            return new PushStatusDto { Configured = _fcm.Configured, ProjectId = _fcm.ProjectId, Devices = _devices.Values.ToList(), LastError = _fcm.LastError, LastSent = _fcm.LastSent };
    }

    // ------------------------------------------------------------------ Firebase Cloud Messaging (HTTP v1)

    private sealed class Fcm(string keyPath, ConsoleLog console)
    {
        public enum Result { Sent, Unregistered, Failed }
        private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private string? _accessToken;
        private DateTimeOffset _accessExpires;
        private (string Email, string Key, string ProjectId, string TokenUri)? _sa;
        private DateTime _saStamp;

        public string? LastError { get; private set; }
        public DateTimeOffset? LastSent { get; private set; }
        public bool Configured => Account() != null;
        public string? ProjectId => Account()?.ProjectId;

        /// <summary>The service-account key, re-read when the file changes (so installing it needs no restart).</summary>
        private (string Email, string Key, string ProjectId, string TokenUri)? Account()
        {
            try
            {
                if (!File.Exists(keyPath)) return _sa = null;
                var stamp = File.GetLastWriteTimeUtc(keyPath);
                if (_sa != null && stamp == _saStamp) return _sa;
                using var doc = JsonDocument.Parse(File.ReadAllText(keyPath));
                var r = doc.RootElement;
                _sa = (r.GetProperty("client_email").GetString()!, r.GetProperty("private_key").GetString()!,
                       r.GetProperty("project_id").GetString()!, r.TryGetProperty("token_uri", out var tu) ? tu.GetString()! : "https://oauth2.googleapis.com/token");
                _saStamp = stamp;
                _accessToken = null;
                return _sa;
            }
            catch (Exception ex) { LastError = $"Firebase key unreadable: {ex.Message}"; return _sa = null; }
        }

        private async Task<string?> AccessTokenAsync()
        {
            if (_accessToken != null && DateTimeOffset.UtcNow < _accessExpires) return _accessToken;
            var sa = Account();
            if (sa == null) return null;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var header = B64(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
            var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["iss"] = sa.Value.Email, ["scope"] = "https://www.googleapis.com/auth/firebase.messaging",
                ["aud"] = sa.Value.TokenUri, ["iat"] = now, ["exp"] = now + 3600,
            }));
            using var rsa = RSA.Create();
            rsa.ImportFromPem(sa.Value.Key);
            var sig = B64(rsa.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using var resp = await _http.PostAsync(sa.Value.TokenUri, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = $"{header}.{claims}.{sig}",
            }));
            var body = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode) { LastError = $"Google sign-in failed ({(int)resp.StatusCode})"; console.Error($"Push: {LastError}: {body}"); return null; }
            using var doc = JsonDocument.Parse(body);
            _accessToken = doc.RootElement.GetProperty("access_token").GetString();
            _accessExpires = DateTimeOffset.UtcNow.AddMinutes(50);
            return _accessToken;
        }

        // Data-only message: the app draws the notification itself, with its Approve/Decline buttons.
        public Task<Result> SendAsync(string deviceToken, NotificationDto n) => SendDataAsync(deviceToken, new JsonObject
        {
            ["id"] = n.Id, ["title"] = n.Title, ["message"] = n.Message, ["severity"] = n.Severity, ["kind"] = n.Kind,
            ["at"] = n.At.ToUnixTimeMilliseconds().ToString(),
            ["actions"] = JsonSerializer.Serialize(n.Actions, Json.Options),
        });

        public async Task<Result> SendDataAsync(string deviceToken, JsonObject data)
        {
            try
            {
                var access = await AccessTokenAsync();
                if (access == null) return Result.Failed;
                var msg = new JsonObject
                {
                    ["message"] = new JsonObject
                    {
                        ["token"] = deviceToken,
                        ["data"] = data.DeepClone(), // one node per message (a JsonNode has a single parent)
                        ["android"] = new JsonObject { ["priority"] = "HIGH", ["ttl"] = "86400s" },
                    },
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{ProjectId}/messages:send")
                {
                    Content = JsonContent.Create(msg),
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using var resp = await _http.SendAsync(req);
                if (resp.IsSuccessStatusCode) { LastError = null; LastSent = DateTimeOffset.Now; return Result.Sent; }
                var body = await resp.Content.ReadAsStringAsync();
                if (body.Contains("UNREGISTERED") || (int)resp.StatusCode == 404) return Result.Unregistered;
                LastError = $"Firebase returned {(int)resp.StatusCode}";
                console.Error($"Push failed: {LastError}: {body[..Math.Min(300, body.Length)]}");
                return Result.Failed;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                console.Error($"Push failed: {ex.Message}");
                return Result.Failed;
            }
        }
    }
}
