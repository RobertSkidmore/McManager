using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace McManager.Host;

/// <summary>
/// "Install over SSH": logs in to a Linux computer, downloads McManager for Linux there from the public
/// GitHub release, installs it as a service and pairs it with this computer. The password is used for this
/// one login and never saved; without one, the SSH keys of the people on this computer are tried.
/// </summary>
public static class SshInstall
{
    public record Request(string? Host, int? Port, string? User, string? Password);

    public sealed class Step(string id, string label)
    {
        public string Id { get; } = id;
        public string Label { get; } = label;
        public string State { get; set; } = "todo";   // todo · now · done · failed
        public string? Detail { get; set; }
    }

    public sealed class Job
    {
        public string Id { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        public string Host { get; init; } = "";
        public List<Step> Steps { get; } =
        [
            new("connect", "Connect"), new("check", "Check the computer"), new("download", "Download McManager"),
            new("install", "Install"), new("link", "Link to this PC"),
        ];
        public bool Finished { get; set; }
        public string? Error { get; set; }
        public string? Help { get; set; }
        public string? Warning { get; set; }
        public string? MachineId { get; set; }
        public string? Name { get; set; }
        public string? Os { get; set; }
        public DateTime Started { get; } = DateTime.UtcNow;
    }

    static readonly ConcurrentDictionary<string, Job> Jobs = new();

    static string ReleaseBase => Environment.GetEnvironmentVariable("MCM_RELEASE_BASE")
        ?? "https://github.com/RobertSkidmore/McManager/releases/latest/download";

    public static Job Start(Request r)
    {
        var host = (r.Host ?? "").Trim();
        var user = (r.User ?? "").Trim();
        // "steve@192.168.1.20" or "192.168.1.20:2222" typed into the computer box
        if (host.Contains('@') && user.Length == 0) { user = host[..host.IndexOf('@')]; host = host[(host.IndexOf('@') + 1)..]; }
        var port = r.Port ?? 22;
        var m = Regex.Match(host, @"^(.+):(\d+)$");
        if (m.Success && !host.Contains("::")) { host = m.Groups[1].Value; port = int.Parse(m.Groups[2].Value); }
        if (!Regex.IsMatch(host, @"^[A-Za-z0-9.\-:\[\]%]+$")) throw new ArgumentException("Type the computer's name or address, like 192.168.1.20");
        if (!Regex.IsMatch(user, @"^[a-z_][a-z0-9_.\-]{0,31}$", RegexOptions.IgnoreCase)) throw new ArgumentException("Type the user name you log in with there");
        foreach (var old in Jobs.Values.Where(j => DateTime.UtcNow - j.Started > TimeSpan.FromHours(1)).ToList()) Jobs.TryRemove(old.Id, out _);
        var job = new Job { Host = host };
        Jobs[job.Id] = job;
        var password = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        _ = Task.Run(() => Run(job, host, port, user, password));
        return job;
    }

    public static Job? Get(string id) => Jobs.TryGetValue(id, out var j) ? j : null;

    static void Run(Job job, string host, int port, string user, string? password)
    {
        Step? cur = null;
        void Begin(string id) { cur = job.Steps.First(s => s.Id == id); cur.State = "now"; }
        void Done(string? detail = null) { cur!.State = "done"; cur.Detail = detail; }
        string? tmp = null;
        SshClient? ssh = null;
        try
        {
            Begin("connect");
            ssh = new SshClient(Connection(host, port, user, password));
            ssh.HostKeyReceived += (_, e) => e.CanTrust = TrustHostKey(host, port, e.FingerPrintSHA256);
            try { ssh.Connect(); }
            catch (Renci.SshNet.Common.SshAuthenticationException)
            {
                throw new Fail(password == null ? "It wants a password" : "That user name or password isn't right",
                    password == null ? "Type the password you use to log in there" : null);
            }
            catch (Renci.SshNet.Common.SshConnectionException e) when (e.Message.Contains("Host key") || e.DisconnectReason == Renci.SshNet.Messages.Transport.DisconnectReason.HostKeyNotVerifiable)
            {
                // Forget the old key, so trying again (a choice the person makes, having read this) trusts the new one.
                ForgetHostKey(host, port);
                throw new Fail("That computer's identity changed since McManager last connected",
                    "That's expected if it was reinstalled, and then you can try again. If not, someone may be pretending to be it, so don't");
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or Renci.SshNet.Common.SshOperationTimeoutException or TimeoutException)
            {
                throw new Fail($"Couldn't reach {host}", "Check the computer is on, the address is right and SSH is turned on there (sudo apt install openssh-server)");
            }
            Done();

            Begin("check");
            var (os, arch) = (Exec(ssh, "uname -s").Trim(), Exec(ssh, "uname -m").Trim());
            if (os != "Linux") throw new Fail($"That computer runs {(os.Length > 0 ? os : "something other than Linux")}", "Install over SSH works with Linux for now. On Windows, install McManager there and use a pairing code");
            var asset = arch switch { "x86_64" or "amd64" => "x64", "aarch64" or "arm64" => "arm64", _ => null }
                ?? throw new Fail($"McManager doesn't run on {arch} computers yet", null);
            var pretty = Exec(ssh, ". /etc/os-release 2>/dev/null && printf %s \"$PRETTY_NAME\"").Trim();
            var name = Exec(ssh, "hostname").Trim();
            if (Exec(ssh, "command -v curl || command -v wget").Trim().Length == 0)
                throw new Fail("That computer has no download tool", "Install curl there: sudo apt install curl");
            if (Exec(ssh, "command -v systemctl").Trim().Length == 0)
                throw new Fail("That Linux doesn't use systemd", "McManager needs it to keep running in the background");
            job.Name = name.Length > 0 ? name : host;
            job.Os = pretty.Length > 0 ? pretty : "Linux";
            Done($"{job.Os} · {(asset == "x64" ? "64-bit" : "ARM")}");

            Begin("download");
            tmp = Exec(ssh, "mktemp -d").Trim();
            if (!tmp.StartsWith('/')) throw new Fail("Couldn't make a folder there", null);
            var url = $"{ReleaseBase}/McManager-host-linux-{asset}.tar.gz";
            var dl = Run(ssh, $"cd {Q(tmp)} && (if command -v curl >/dev/null; then curl -fsSL {Q(url)} -o m.tgz; else wget -qO m.tgz {Q(url)}; fi) && tar xzf m.tgz && du -m m.tgz | cut -f1", TimeSpan.FromMinutes(15));
            if (dl.code != 0) throw new Fail("The download didn't work", "That computer needs internet access to github.com. " + Last(dl.err));
            Done($"{dl.output.Trim()} MB");

            Begin("install");
            var inst = Run(ssh, $"cd {Q(tmp)}/mcmanager && ./install.sh", TimeSpan.FromMinutes(3));
            if (inst.code != 0) throw new Fail("Installing didn't work", Last(inst.err + "\n" + inst.output));
            // Without "linger" the service only runs while someone is logged in there.
            var linger = Exec(ssh, "loginctl show-user \"$(id -un)\" -p Linger 2>/dev/null").Trim();
            if (!linger.EndsWith("yes"))
                job.Warning = $"It only runs while you're logged in there. To keep it running, log in to {job.Name} and run: sudo loginctl enable-linger {user}";
            Done();

            Begin("link");
            var me = Regex.Replace(Remote.MachineName(), @"[^A-Za-z0-9 _.\-]", "");
            var pr = Run(ssh, $"cd {Q(tmp)}/mcmanager && ./mcmanager-host pair --for {Q(me)}", TimeSpan.FromMinutes(2));
            var line = pr.output.Split('\n').FirstOrDefault(l => l.StartsWith("MCM-PAIR "));
            if (line == null) throw new Fail("McManager didn't start there", Last(pr.err + "\n" + pr.output));
            var j = JsonNode.Parse(line["MCM-PAIR ".Length..])!;
            var rport = j["port"]?.GetValue<int>() ?? Remote.Port;
            var address = host.Contains(':') ? $"[{host.Trim('[', ']')}]:{rport}" : $"{host}:{rport}";
            var machine = Remote.AddPaired(j["machineId"]!.ToString(), j["name"]!.ToString(), address, j["token"]!.ToString(), j["os"]?.ToString() ?? job.Os!);
            job.MachineId = machine.Id; job.Name = machine.Name;
            if (Remote.Check(machine).GetAwaiter().GetResult() == null)
                job.Warning = $"Paired, but this PC can't reach it yet. A firewall there may block it: run sudo ufw allow from 192.168.0.0/16 to any port {rport} proto tcp (or the same for your network)"
                    + (job.Warning != null ? ". " + job.Warning : "");
            Done();
        }
        catch (Fail f) { if (cur != null) cur.State = "failed"; job.Error = f.Message; job.Help = f.Help; }
        catch (Exception e) { if (cur != null) cur.State = "failed"; job.Error = "Something went wrong"; job.Help = e.Message; Log(e); }
        finally
        {
            try { if (tmp != null && ssh?.IsConnected == true) Exec(ssh, $"rm -rf {Q(tmp)}"); } catch { }
            try { ssh?.Dispose(); } catch { }
            job.Finished = true;
        }
    }

    sealed class Fail(string message, string? help) : Exception(message) { public string? Help { get; } = help; }

    static Renci.SshNet.ConnectionInfo Connection(string host, int port, string user, string? password)
    {
        var methods = new List<AuthenticationMethod>();
        if (password != null)
        {
            methods.Add(new PasswordAuthenticationMethod(user, password));
            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (_, e) => { foreach (var p in e.Prompts) p.Response = password; };
            methods.Add(kbd);
        }
        var keys = KeyFiles().Select(f => { try { return new PrivateKeyFile(f); } catch { return null; } }).Where(k => k != null).ToArray();
        if (keys.Length > 0) methods.Add(new PrivateKeyAuthenticationMethod(user, keys!));
        if (methods.Count == 0) methods.Add(new NoneAuthenticationMethod(user));
        return new Renci.SshNet.ConnectionInfo(host, port, user, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(15) };
    }

    /// The service may run as another account (on Windows, the system account), so look in every user's .ssh folder.
    static IEnumerable<string> KeyFiles()
    {
        var dirs = new List<string> { Environment.GetEnvironmentVariable("MCM_SSH_KEY_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh") };
        if (OperatingSystem.IsWindows())
        {
            var users = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
            try { dirs.AddRange(Directory.GetDirectories(users).Select(d => Path.Combine(d, ".ssh"))); } catch { }
        }
        foreach (var d in dirs.Distinct().Where(Directory.Exists))
            foreach (var n in new[] { "id_ed25519", "id_ecdsa", "id_rsa" })
                if (File.Exists(Path.Combine(d, n))) yield return Path.Combine(d, n);
    }

    static string KnownFile => Path.Combine(Paths.Data, "ssh-known-hosts.json");

    /// Trust a computer the first time; after that only if it still has the same key.
    static bool TrustHostKey(string host, int port, string fingerprint)
    {
        lock (KnownGate)
        {
            Dictionary<string, string> known;
            try { known = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(KnownFile)) ?? []; } catch { known = []; }
            var k = $"{host}:{port}";
            if (known.TryGetValue(k, out var had)) return had == fingerprint;
            known[k] = fingerprint;
            File.WriteAllText(KnownFile, JsonSerializer.Serialize(known));
            return true;
        }
    }
    static readonly object KnownGate = new();

    static void ForgetHostKey(string host, int port)
    {
        lock (KnownGate)
        {
            try
            {
                var known = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(KnownFile)) ?? [];
                if (known.Remove($"{host}:{port}")) File.WriteAllText(KnownFile, JsonSerializer.Serialize(known));
            }
            catch { }
        }
    }

    static string Exec(SshClient ssh, string cmd) => Run(ssh, cmd, TimeSpan.FromSeconds(30)).output;

    static (int code, string output, string err) Run(SshClient ssh, string cmd, TimeSpan timeout)
    {
        using var c = ssh.CreateCommand(cmd);
        c.CommandTimeout = timeout;
        var output = c.Execute();
        return (c.ExitStatus ?? -1, output, c.Error);
    }

    static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";
    static string Last(string s) => string.Join(" ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3));
    static void Log(Exception e) { try { File.AppendAllText(Path.Combine(Paths.Logs, "ssh-install.log"), $"{DateTime.Now:s} {e}\n"); } catch { } }
}
