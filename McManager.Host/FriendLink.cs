using System.Collections.Concurrent;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace McManager.Host;

/// <summary>
/// Friends reach this machine from anywhere, with nothing to set up on their side:
///  • An encrypted port (HTTPS, a certificate made here once) listens on 127.0.0.1 only.
///  • A playit.gg tunnel (the same free service the game servers use) gives it a public address.
///  • The host link carries that address and the certificate's fingerprint, so the friend's McManager
///    knows it is really this machine (nobody in between can read or fake the traffic).
/// Only friends' requests and friends' own servers work through it (see Program.cs); pairing a computer
/// with full control still needs the home network or Tailscale.
/// </summary>
public static class FriendLink
{
    public static int Port => int.TryParse(Environment.GetEnvironmentVariable("MCM_PUBLIC_PORT"), out var p) ? p : 47804;
    static string CertFile => Path.Combine(Paths.Data, "friend-link.pfx");
    static X509Certificate2? cert;

    public static X509Certificate2 Cert()
    {
        if (cert != null) return cert;
        if (File.Exists(CertFile)) try { return cert = new X509Certificate2(File.ReadAllBytes(CertFile), (string?)null, X509KeyStorageFlags.Exportable); } catch { }
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=McManager", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30));
        File.WriteAllBytes(CertFile, made.Export(X509ContentType.Pfx));
        if (!Paths.IsWindows) try { File.SetUnixFileMode(CertFile, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        return cert = new X509Certificate2(File.ReadAllBytes(CertFile), (string?)null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>First 128 bits of the certificate's SHA-256, in hex: enough to pin, short enough for a link.</summary>
    public static string Fingerprint() => Pin(Cert().RawData);
    static string Pin(byte[] der) => Convert.ToHexString(SHA256.HashData(der))[..32].ToLowerInvariant();

    // ---- the public address (playit.gg tunnel to Port)

    public static string? Address { get; private set; } = Load();
    public static string State { get; private set; } = "off";   // off | needs-setup | approve | working | ready | error
    public static string? ApproveUrl { get; private set; }
    public static string? Error { get; private set; }
    static string AddressFile => Path.Combine(Paths.Data, "friend-link-address.txt");
    static string? Load() => File.Exists(AddressFile) ? File.ReadAllText(AddressFile).Trim() is { Length: > 0 } a ? a : null : null;
    static readonly SemaphoreSlim One = new(1, 1);

    public static object Status() => new { state = State, address = Address, approveUrl = ApproveUrl, error = Error };

    /// <summary>Makes sure the tunnel exists and the playit daemon runs. Needs playit.gg set up on this machine.</summary>
    public static async Task Ensure()
    {
        if (Playit.Secret == null) { State = "needs-setup"; return; }
        if (!await One.WaitAsync(0)) return;
        try
        {
            if (State != "ready") State = "working";
            Error = null;
            var addr = await Playit.EnsureTunnel("McManager friends", Port, null, "tcp", CancellationToken.None);
            Address = addr; File.WriteAllText(AddressFile, addr);
            await Playit.EnsureDaemon(CancellationToken.None);
            State = "ready";
        }
        catch (Exception e) { State = "error"; Error = e is Playit.PlayitError pe ? $"playit.gg said: {pe.Detail}" : e.Message; }
        finally { One.Release(); }
    }

    /// <summary>playit.gg isn't set up here yet: the owner approves once in the browser, then the tunnel is made.</summary>
    public static object Setup()
    {
        if (Playit.Secret != null) { _ = Ensure(); return Status(); }
        if (State == "approve" && ApproveUrl != null) return Status();
        var claim = Playit.NewClaim();
        ApproveUrl = claim.Url; State = "approve"; Error = null;
        _ = Task.Run(async () =>
        {
            try { await Playit.WaitForClaim(claim, _ => { }, CancellationToken.None); ApproveUrl = null; await Ensure(); }
            catch (Exception e) { State = "error"; ApproveUrl = null; Error = e.Message; }
        });
        return Status();
    }

    /// <summary>Nobody needs it any more (hosting off and no friends' servers here): remove the tunnel.</summary>
    public static async Task Remove()
    {
        State = "off";
        if (Address == null) return;
        try { await Playit.RemoveTunnel(Port, null, CancellationToken.None); } catch { }
        Address = null; try { File.Delete(AddressFile); } catch { }
    }

    // ---- the friend's side: talk to a host through its public address, trusting only its pinned certificate

    static readonly ConcurrentDictionary<string, HttpClient> Clients = new();
    public static HttpClient Client(string pin, TimeSpan? timeout = null) => Clients.GetOrAdd($"{pin}|{timeout}", _ => new HttpClient(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(8),
        SslOptions = new SslClientAuthenticationOptions
        {
            // The certificate is self-made, so ordinary checks would fail; the pin from the host link is the check.
            RemoteCertificateValidationCallback = (_, c, _, _) => c != null && CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(Pin(c.GetRawCertData())), System.Text.Encoding.ASCII.GetBytes(pin.ToLowerInvariant())),
        },
    }) { Timeout = timeout ?? TimeSpan.FromMinutes(10) });
}
