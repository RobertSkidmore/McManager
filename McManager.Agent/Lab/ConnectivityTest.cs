using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #7 "Can my friends connect?" Checks every hop a player's connection goes through: is the
/// server listening, does it answer locally and on the home network, does the PC running the app
/// reach it, is a firewall in the way, does the join address point at this house, and - asking an
/// outside service to connect - is it reachable from the internet. Then says what to fix.
/// </summary>
public partial class ConnectivityTest(LabServices s) : ILabTest
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("McManager-agent/2.0 (self-hosted Minecraft server manager)");
        return h;
    }

    public LabTestInfo Info => new()
    {
        Id = "connectivity", Name = "Can my friends connect?", Group = "Live server", Icon = "PlugConnected24", Duration = "under a minute",
        Description = "Checks every step between your friends and the server - listening ports, the home network, this PC, the firewall, your join address " +
                      "and the router (by asking an outside service to connect) - and says exactly what to fix if something's blocked.",
        Options = new()
        {
            new() { Key = "address", Label = "Address your friends use (optional)", Kind = "text", Default = "",
                Help = "e.g. myserver.duckdns.org. Leave empty to check your public IP address." },
            new() { Key = "internet", Label = "Check from the internet", Kind = "bool", Default = "true",
                Help = "Asks the free service mcsrvstat.us to connect to your public address, like a friend would. Your address is sent to that service." },
            new() { Key = "pcJava", Kind = "hidden", Default = "" },
            new() { Key = "pcBedrock", Kind = "hidden", Default = "" },
            new() { Key = "pcBedrockTcp", Kind = "hidden", Default = "" },
            new() { Key = "pcName", Kind = "hidden", Default = "" },
        },
    };

    [GeneratedRegex(@"bedrock:\s*\n(?:[ \t]+.*\n)*?[ \t]+port:\s*(\d+)")]
    private static partial Regex GeyserPortRx();
    [GeneratedRegex(@"\bsrc (\d+\.\d+\.\d+\.\d+)")]
    private static partial Regex SrcRx();
    [GeneratedRegex(@"^\s+transport:\s*(\w+)", RegexOptions.Multiline)]
    private static partial Regex TransportRx();
    [GeneratedRegex(@"^\s+webrtc-port:\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex WebrtcPortRx();

    private record Check(string Name, string Sev, string Result, string? Detail = null);

    public async Task RunAsync(LabRun run)
    {
        var props = s.LiveProps;
        var javaPort = int.TryParse(props.Get("server-port"), out var jp) ? jp : 25565;
        int? bedrockPort = null;
        int? webrtcPort = null;
        // Geyser's transport: "raknet" (classic, answers pings), "nethernet" (new Bedrock connection
        // method: TCP signaling + UDP WebRTC, doesn't answer RakNet pings) or "both".
        var transport = "raknet";
        var geyser = Path.Combine(s.ServerDir, "config", "Geyser-Fabric", "config.yml");
        if (File.Exists(geyser))
        {
            var yml = File.ReadAllText(geyser).Replace("\r\n", "\n");
            var m = GeyserPortRx().Match(yml);
            bedrockPort = m.Success ? int.Parse(m.Groups[1].Value) : 19132;
            if (TransportRx().Match(yml) is { Success: true } tm) transport = tm.Groups[1].Value.ToLowerInvariant();
            if (WebrtcPortRx().Match(yml) is { Success: true } wm && int.TryParse(wm.Groups[1].Value, out var wp) && wp > 0) webrtcPort = wp;
        }
        var netherNet = transport is "nethernet" or "both";
        var rakNet = transport is "raknet" or "both";
        var netherUdp = webrtcPort ?? bedrockPort;
        var checks = new List<Check>();
        var advice = new List<(string Sev, string Text, string? Detail)>();

        // ---- 1. server up + listening
        run.Phase("Checking the server and its ports");
        var up = s.Server.IsUp && s.Console.DoneSinceStart;
        checks.Add(new("Server running", up ? "good" : "bad", up ? "yes" : $"no ({s.Server.ActiveState})"));
        var ss = await Shell.RunAsync("ss", new[] { "-H", "-l", "-n", "-t", "-u" }, timeout: TimeSpan.FromSeconds(10));
        bool Listening(string proto, int port) => ss.StdOut.Split('\n').Any(l =>
            l.StartsWith(proto) && Regex.IsMatch(l, $@"(?:0\.0\.0\.0|\*|\[::\]):{port}\s"));
        bool LocalOnly(string proto, int port) => ss.StdOut.Split('\n').Any(l => l.StartsWith(proto) && Regex.IsMatch(l, $@"127\.0\.0\.1:{port}\s"));
        var tcpOk = Listening("tcp", javaPort);
        checks.Add(new($"Java port {javaPort} (TCP) open", tcpOk ? "good" : "bad",
            tcpOk ? "listening on all network interfaces" : LocalOnly("tcp", javaPort) ? "only listening on this machine (server-ip is set to 127.0.0.1?)" : "nothing is listening"));
        var udpOk = bedrockPort is int bp && Listening("udp", netherNet && netherUdp != null ? netherUdp.Value : bp);
        if (bedrockPort != null)
        {
            var udpPort = netherNet ? netherUdp : bedrockPort;
            checks.Add(new($"Bedrock port {udpPort} (UDP) open", udpOk ? "good" : "bad", udpOk ? "Geyser is listening" : "nothing is listening (is Geyser running?)"));
            if (netherNet)
            {
                var sigOk = Listening("tcp", bedrockPort.Value);
                checks.Add(new($"Bedrock signaling port {bedrockPort} (TCP) open", sigOk ? "good" : "bad",
                    sigOk ? "Geyser's NetherNet signaling is listening" : "not listening - Geyser may have fallen back to external (NXS) signaling"));
            }
            checks.Add(new("Bedrock connection method", "info", transport switch
            {
                "nethernet" => "NetherNet (Bedrock's new WebRTC-based method) - it doesn't answer classic pings, so Bedrock is checked by its ports instead",
                "both" => "NetherNet and RakNet",
                _ => "RakNet (classic)",
            }));
        }

        // ---- 2. local + LAN answers
        var route = await Shell.RunAsync("ip", new[] { "route", "get", "1.1.1.1" }, timeout: TimeSpan.FromSeconds(5));
        var lanIp = SrcRx().Match(route.StdOut) is { Success: true } sm ? sm.Groups[1].Value : null;
        var local = await McPing.JavaAsync("127.0.0.1", javaPort);
        checks.Add(new("Answers on this machine", local.Ok ? "good" : "bad", local.Ok ? $"{local.Version}, {local.Online}/{local.Max} online" : local.Error ?? "no"));
        PingResult? lanJava = null, lanBedrock = null;
        if (lanIp != null)
        {
            lanJava = await McPing.JavaAsync(lanIp, javaPort);
            checks.Add(new($"Answers on the home network ({lanIp}:{javaPort})", lanJava.Ok ? "good" : "bad", lanJava.Ok ? $"{lanJava.LatencyMs:0} ms" : lanJava.Error ?? "no"));
            if (bedrockPort is int b && rakNet)
            {
                lanBedrock = await McPing.BedrockAsync(lanIp, b);
                checks.Add(new($"Bedrock answers on the home network ({lanIp}:{b})", lanBedrock.Ok ? "good" : "bad",
                    lanBedrock.Ok ? $"{lanBedrock.LatencyMs:0} ms, {lanBedrock.Version}" : lanBedrock.Error ?? "no"));
            }
            if (bedrockPort is int b2 && netherNet)
            {
                var sig = await McPing.TcpAsync(lanIp, b2);
                lanBedrock = sig;
                checks.Add(new($"Bedrock signaling answers on the home network ({lanIp}:{b2})", sig.Ok ? "good" : "bad", sig.Ok ? $"{sig.LatencyMs:0} ms" : sig.Error ?? "no"));
            }
        }
        run.Progress(0.3);

        // ---- 3. this PC (measured by the app before starting)
        var pcName = string.IsNullOrWhiteSpace(run.Opt("pcName")) ? "your PC" : run.Opt("pcName");
        var pcJava = PingResult.Parse(run.Opt("pcJava"));
        // The app measures both: a RakNet ping (classic) and a TCP connect (NetherNet signaling).
        var pcBedrock = PingResult.Parse(run.Opt(netherNet ? "pcBedrockTcp" : "pcBedrock"));
        if (pcJava != null) checks.Add(new($"Reachable from {pcName} (Java)", pcJava.Ok ? "good" : "bad", pcJava.Ok ? $"{pcJava.LatencyMs:0} ms" : pcJava.Error ?? "no"));
        if (pcBedrock != null) checks.Add(new($"Reachable from {pcName} (Bedrock{(netherNet ? " signaling" : "")})", pcBedrock.Ok ? "good" : "bad", pcBedrock.Ok ? $"{pcBedrock.LatencyMs:0} ms" : pcBedrock.Error ?? "no"));

        // ---- 4. firewall on the server
        var ufw = (await Shell.RunAsync("systemctl", new[] { "is-active", "ufw" }, timeout: TimeSpan.FromSeconds(5))).StdOut.Trim() == "active";
        bool? ufwJava = null, ufwBedrock = null;
        if (ufw)
        {
            try
            {
                var rules = File.ReadAllText("/etc/ufw/user.rules");
                bool Allowed(int port, string proto) => Regex.IsMatch(rules, $@"### tuple ### allow (?:{proto}|any) {port}\b");
                ufwJava = Allowed(javaPort, "tcp");
                if (bedrockPort is int b2) ufwBedrock = Allowed(b2, "udp");
            }
            catch (UnauthorizedAccessException) { }
            var lanWorks = lanJava?.Ok == true && pcJava?.Ok != false;
            checks.Add(new("Server firewall (ufw)", ufwJava == false && !lanWorks ? "bad" : ufwJava == null ? "info" : "good",
                ufwJava == null ? (pcJava?.Ok == true ? "active; other computers get through, so it allows the server" : "active (its rules can't be read without admin rights)")
                    : $"active; Java port {(ufwJava == true ? "allowed" : "NOT allowed")}" + (ufwBedrock != null ? $", Bedrock port {(ufwBedrock == true ? "allowed" : "NOT allowed")}" : "")));
        }
        run.Progress(0.45);

        // ---- 5. public address
        run.Phase("Finding your public address");
        string? publicIp = null;
        try { publicIp = (await Http.GetStringAsync("https://api.ipify.org", run.Ct)).Trim(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { checks.Add(new("Public IP address", "warn", "couldn't look it up: " + ex.Message)); }
        if (publicIp != null) checks.Add(new("Public IP address", "info", publicIp));
        var (host, hostPort) = SplitAddress(run.Opt("address").Trim());
        string? resolvesTo = null;
        if (host != null && !IPAddress.TryParse(host, out _))
        {
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, run.Ct);
                resolvesTo = addrs.FirstOrDefault()?.ToString();
                var match = resolvesTo != null && publicIp != null && resolvesTo == publicIp;
                checks.Add(new($"{host} points to", resolvesTo == null ? "bad" : publicIp == null ? "info" : match ? "good" : "bad",
                    resolvesTo == null ? "doesn't resolve" : match ? $"{resolvesTo} (your public IP)" : $"{resolvesTo} - but your public IP is {publicIp}"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { checks.Add(new($"{host} points to", "bad", "doesn't resolve: " + ex.Message)); }
        }
        run.Progress(0.55);

        // ---- 6. from the internet
        bool? netJava = null, netBedrock = null;
        var target = host ?? publicIp;
        if (run.OptBool("internet") && target != null)
        {
            run.Phase("Asking mcsrvstat.us to connect from the internet");
            var jPort = hostPort ?? javaPort;
            var jr = await ExternalAsync($"https://api.mcsrvstat.us/3/{target}:{jPort}", run.Ct);
            netJava = jr.Online;
            checks.Add(new($"Java reachable from the internet ({target}:{jPort})", jr.Online == true ? "good" : jr.Online == false ? "bad" : "warn", jr.Text));
            if (bedrockPort is int b3 && rakNet)
            {
                var br = await ExternalAsync($"https://api.mcsrvstat.us/bedrock/3/{target}:{b3}", run.Ct);
                netBedrock = br.Online;
                checks.Add(new($"Bedrock reachable from the internet ({target}:{b3})", br.Online == true ? "good" : br.Online == false ? "bad" : "warn", br.Text));
            }
            else if (bedrockPort != null && netherNet)
                checks.Add(new("Bedrock from the internet", "info",
                    $"can't be tested automatically yet (no public checker speaks NetherNet). Make sure the router forwards TCP {bedrockPort} and UDP {netherUdp} to {lanIp ?? "the server"}."));
        }
        run.Progress(0.9);

        // ---- 7. other settings that stop people joining
        if (props.Get("white-list") == "true") checks.Add(new("Whitelist", "info", "on - only whitelisted players can join"));
        if (props.Get("online-mode") == "false") checks.Add(new("Online mode", "warn", "off - anyone can join with any name (no account check)"));

        // ---- advice
        if (!up) advice.Add(("bad", "The server isn't running - start it first.", null));
        else if (!tcpOk) advice.Add(("bad", $"Nothing is listening on port {javaPort}.", "Check server-port and server-ip in server.properties (server-ip should usually be empty)."));
        else if (lanJava is { Ok: false })
            advice.Add(("bad", "The server doesn't answer on the home network - most likely the server's firewall.", $"On the server run:  sudo ufw allow {javaPort}/tcp" + (bedrockPort != null ? $"  and  sudo ufw allow {bedrockPort}/udp" : "")));
        else if (pcJava is { Ok: false })
            advice.Add(("warn", $"The server works on the home network but {pcName} can't reach it.", "Check that PC's network (VPN, guest Wi-Fi, firewall) - the server itself is fine."));
        var bedrockForward = bedrockPort == null ? "" : netherNet ? $", TCP {bedrockPort} and UDP {netherUdp} (Bedrock)" : $" and UDP {bedrockPort} (Bedrock)";
        if (up && tcpOk && lanJava?.Ok != false && netJava == false)
            advice.Add(("bad", "Friends outside your home can't connect: the router isn't forwarding the port.",
                $"In your router's port forwarding settings, forward TCP {javaPort} (Java){bedrockForward}" +
                $" to {lanIp ?? "the server"}. If that's already set up, your internet provider may use CGNAT (no public IPv4 address) - ask them, or use a tunnel service like playit.gg."));
        if (netJava == true && netBedrock == false && bedrockPort != null && rakNet)
            advice.Add(("warn", "Java works from the internet but Bedrock doesn't.", $"Forward UDP {bedrockPort} (not TCP) to {lanIp ?? "the server"} as well."));
        if (netherNet && bedrockPort != null && lanBedrock is { Ok: false })
            advice.Add(("bad", "Bedrock's signaling port doesn't answer on the home network.", $"Check Geyser started cleanly, and on the server run:  sudo ufw allow {bedrockPort}/tcp  and  sudo ufw allow {netherUdp}/udp"));
        if (resolvesTo != null && publicIp != null && resolvesTo != publicIp)
            advice.Add(("bad", $"{host} points to an old address ({resolvesTo}); your public IP is now {publicIp}.", "Your dynamic DNS updater (e.g. DuckDNS) isn't updating - check it's still running."));
        foreach (var a in advice) run.Finding(a.Sev, a.Text, a.Detail);

        var rep = run.Report;
        var table = new LabTable { Title = "Checks", Columns = new() { "Check", "Result" } };
        foreach (var c in checks) table.Rows.Add(new() { C(c.Name, c.Sev == "info" ? null : c.Sev), C(c.Result, c.Sev == "info" ? null : c.Sev, c.Detail) });
        rep.Tables.Add(table);

        var joinHost = host ?? publicIp ?? lanIp ?? "your server";
        var javaJoin = (hostPort ?? javaPort) == 25565 ? joinHost : $"{joinHost}:{hostPort ?? javaPort}";
        if (advice.Any(a => a.Sev == "bad"))
        {
            rep.Outcome = "bad";
            rep.Headline = advice.First(a => a.Sev == "bad").Text;
        }
        else if (netJava == true)
        {
            rep.Outcome = netBedrock == false ? "warn" : "good";
            rep.Headline = $"Friends can join at {javaJoin} (Java)" +
                           (bedrockPort != null && netBedrock == true ? $" and {joinHost} port {bedrockPort} (Bedrock)." :
                               bedrockPort != null && netherNet && lanBedrock?.Ok == true ? $"; Bedrock uses {joinHost} port {bedrockPort} (NetherNet - working at home, can't be checked from outside)." : ".");
            rep.Actions.Add(new LabAction { Label = "Copy the Java address", Kind = "copy", Args = new() { ["text"] = javaJoin } });
        }
        else
        {
            rep.Outcome = advice.Count > 0 ? "warn" : "good";
            rep.Headline = advice.Count > 0 ? advice[0].Text : $"Everything checked works on the home network ({lanIp}:{javaPort}).";
        }
    }

    private static (string? Host, int? Port) SplitAddress(string a)
    {
        if (string.IsNullOrWhiteSpace(a)) return (null, null);
        a = Regex.Replace(a, @"^[a-z]+://", "", RegexOptions.IgnoreCase).TrimEnd('/');
        var c = a.LastIndexOf(':');
        if (c > 0 && int.TryParse(a[(c + 1)..], out var p)) return (a[..c], p);
        return (a, null);
    }

    private static async Task<(bool? Online, string Text)> ExternalAsync(string url, CancellationToken ct)
    {
        try
        {
            var json = await Http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var online = root.TryGetProperty("online", out var o) && o.GetBoolean();
            if (online)
            {
                var ver = root.TryGetProperty("version", out var v) ? v.GetString() : null;
                return (true, "yes" + (ver != null ? $" ({ver})" : ""));
            }
            var err = root.TryGetProperty("debug", out var d) && d.TryGetProperty("error", out var e) ? string.Join("; ", e.EnumerateObject().Select(p => p.Value.ToString())) : null;
            var cached = root.TryGetProperty("debug", out var d2) && d2.TryGetProperty("cachehit", out var ch) && ch.GetBoolean();
            return (false, "no - the outside check couldn't connect" + (err != null ? $" ({err})" : "") + (cached ? " [cached result, may be up to a few minutes old]" : ""));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, "couldn't run the outside check: " + ex.Message);
        }
    }
}
