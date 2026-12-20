using System.Diagnostics;

namespace McManager.Host;

/// <summary>
/// Installs this exe as a background service that starts with the machine.
/// Windows: a Windows service (needs admin; the app asks once). Linux: a systemd user service with lingering on.
/// </summary>
public static class Installer
{
    public static int Run(string cmd)
    {
        try
        {
            if (cmd == "token") { Console.WriteLine(Paths.Token()); return 0; }
            if (cmd is "help" or "--help" or "-h")
            {
                Console.WriteLine("""
                    mcmanager-host: runs Minecraft servers for McManager on this computer.
                      install     start it now and every time this computer starts
                      uninstall   stop it and remove it from startup (servers and worlds are kept)
                      pair        show a 6-digit code; type it in McManager on your own PC to manage this computer
                      token       print the key the McManager app uses on this computer
                    """);
                return 0;
            }
            if (Paths.IsWindows) return cmd == "install" ? WinInstall() : WinUninstall();
            return cmd == "install" ? LinuxInstall() : LinuxUninstall();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            File.AppendAllText(Path.Combine(Paths.Logs, "install.log"), $"{DateTime.Now:s} {cmd} failed: {e}\n");
            return 1;
        }
    }

    /// <summary>Headless computers (no app): open pairing on the running service and show the code here.</summary>
    public static async Task<int> Pair(string[] args)
    {
        var port = int.TryParse(Environment.GetEnvironmentVariable("MCM_PORT"), out var pp) ? pp : 47800;
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.Add("X-McManager-Token", Paths.Token());
        // Over SSH (McManager's "Install over SSH"): the login already proved who it is, so pair straight away and
        // print the result for McManager to read. Waits up to a minute for a service that was just installed.
        var at = Array.IndexOf(args, "--for");
        if (at > 0)
        {
            var name = at + 1 < args.Length ? args[at + 1] : null;
            for (var i = 0; ; i++)
            {
                try
                {
                    using var res = await http.PostAsync("/api/pair/grant", new StringContent(System.Text.Json.JsonSerializer.Serialize(new { name }), System.Text.Encoding.UTF8, "application/json"));
                    if (res.IsSuccessStatusCode) { Console.WriteLine("MCM-PAIR " + await res.Content.ReadAsStringAsync()); return 0; }
                }
                catch (HttpRequestException) { }
                if (i >= 30) { Console.Error.WriteLine("McManager didn't start on this computer. See ~/.local/share/mcmanager/logs"); return 1; }
                await Task.Delay(2000);
            }
        }
        System.Text.Json.Nodes.JsonNode? st;
        try { st = System.Text.Json.Nodes.JsonNode.Parse(await (await http.PostAsync("/api/pair/open", null)).Content.ReadAsStringAsync()); }
        catch (HttpRequestException) { Console.Error.WriteLine("McManager isn't running on this computer. Run: mcmanager-host install"); return 1; }
        var code = st?["code"]?.ToString() ?? "";
        Console.WriteLine();
        Console.WriteLine($"  Pairing code:  {(code.Length == 6 ? $"{code[..3]} {code[3..]}" : code)}");
        Console.WriteLine();
        Console.WriteLine("  In McManager on your PC: New server → Where should it run? → Another computer, then type this code.");
        var addrs = st?["addresses"]?.AsArray().Select(a => a?.ToString()).Where(a => !string.IsNullOrEmpty(a)).ToList() ?? [];
        if (addrs.Count > 0) Console.WriteLine($"  Not on the same network? Use this computer's address: {string.Join(" or ", addrs)}");
        Console.WriteLine("  The code works for 10 minutes. Press Ctrl+C to stop.");
        Console.CancelKeyPress += (_, e) => { try { http.PostAsync("/api/pair/close", null).Wait(2000); } catch { } };
        for (var i = 0; i < 300; i++)
        {
            await Task.Delay(2000);
            try
            {
                st = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync("/api/pair/status"));
                var by = st?["claimedBy"]?.ToString();
                if (!string.IsNullOrEmpty(by)) { Console.WriteLine($"\n  Paired with {by}. You can manage this computer from there now."); return 0; }
                if (st?["open"]?.GetValue<bool>() == false) { Console.WriteLine("\n  The code expired. Run mcmanager-host pair again for a new one."); return 2; }
            }
            catch { }
        }
        return 2;
    }

    static string Self => Environment.ProcessPath ?? throw new InvalidOperationException("Can't find my own path");

    static string CopySelf()
    {
        var bin = Paths.Dir(Path.Combine(Paths.Data, "bin"));
        var dest = Path.Combine(bin, Path.GetFileName(Self));
        if (!string.Equals(Path.GetFullPath(Self), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            Copy(Self, dest);
            // The per-server manager (one runs for each server) ships next to the host.
            var agent = OperatingSystem.IsWindows() ? "mcmanager-agent.exe" : "mcmanager-agent";
            var src = Path.Combine(Path.GetDirectoryName(Self)!, agent);
            if (File.Exists(src)) { Copy(src, Path.Combine(bin, agent)); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(bin, agent), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        }
        return dest;
    }

    /// Copies and keeps the modified time, so the app can tell later whether the installed copy is current.
    /// Retries for a while: an old copy that is still shutting down keeps the file locked on Windows.
    static void Copy(string src, string dest)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                if (OperatingSystem.IsWindows()) File.Copy(src, dest, true);
                else
                {
                    // Linux refuses to overwrite a program that is running ("Text file busy"), e.g. when
                    // reinstalling where McManager already runs. Copy beside it and swap it in: running
                    // copies keep the old file until the service restarts at the end of install.
                    var tmp = dest + ".new";
                    File.Copy(src, tmp, true);
                    File.Move(tmp, dest, true);
                }
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(src));
                return;
            }
            catch (IOException) when (i < 60) { Thread.Sleep(1000); }
            catch (UnauthorizedAccessException) when (i < 60) { Thread.Sleep(1000); }
        }
    }

    static (int code, string output) Sh(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        File.AppendAllText(Path.Combine(Paths.Logs, "install.log"), $"{DateTime.Now:s} {file} {string.Join(' ', args)} -> {p.ExitCode} {o.Trim()}\n");
        return (p.ExitCode, o);
    }

    static int WinInstall()
    {
        Sh("sc.exe", "stop", "McManagerHost");
        Thread.Sleep(1500);
        var exe = CopySelf();
        Paths.Token();
        var (code, _) = Sh("sc.exe", "query", "McManagerHost");
        if (code != 0) Sh("sc.exe", "create", "McManagerHost", "binPath=", $"\"{exe}\"", "start=", "auto", "DisplayName=", "McManager");
        else Sh("sc.exe", "config", "McManagerHost", "binPath=", $"\"{exe}\"", "start=", "auto");
        Sh("sc.exe", "description", "McManagerHost", "Runs your Minecraft servers for McManager");
        Sh("sc.exe", "failure", "McManagerHost", "reset=", "86400", "actions=", "restart/5000/restart/5000/restart/30000");
        // Let friends reach the game port through Windows Firewall (Java on any port it uses).
        // (Deleted first so reinstalling, which every app update does, doesn't stack copies of the rules.)
        Sh("netsh", "advfirewall", "firewall", "delete", "rule", "name=McManager Minecraft");
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager Minecraft", "dir=in", "action=allow", "protocol=TCP", "localport=25565-25614");
        // Bedrock players (Geyser): UDP per server plus TCP for its NetherNet signaling. Resource packs: read-only web port.
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager Minecraft", "dir=in", "action=allow", "protocol=UDP", "localport=19132-19531");
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager Minecraft", "dir=in", "action=allow", "protocol=TCP", "localport=19132-19531");
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager Minecraft", "dir=in", "action=allow", "protocol=TCP", $"localport={Packs.Port}");
        // Pairing with another of your computers: only on private (home) networks.
        Sh("netsh", "advfirewall", "firewall", "delete", "rule", "name=McManager pairing");
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager pairing", "dir=in", "action=allow", "protocol=TCP", "localport=47801", "profile=private");
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager pairing", "dir=in", "action=allow", "protocol=UDP", "localport=47802", "profile=private");
        // Tailscale (100.64.0.0/10) on any network profile, so pairing also works from outside the home.
        Sh("netsh", "advfirewall", "firewall", "add", "rule", "name=McManager pairing", "dir=in", "action=allow", "protocol=TCP", "localport=47801", "remoteip=100.64.0.0/10");
        var (sc, _) = Sh("sc.exe", "start", "McManagerHost");
        return sc == 0 || sc == 1056 ? 0 : sc; // 1056 = already running
    }

    static int WinUninstall()
    {
        Sh("sc.exe", "stop", "McManagerHost");
        Sh("sc.exe", "delete", "McManagerHost");
        Sh("netsh", "advfirewall", "firewall", "delete", "rule", "name=McManager Minecraft");
        Sh("netsh", "advfirewall", "firewall", "delete", "rule", "name=McManager pairing");
        return 0;
    }

    static string UnitPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "systemd", "user", "mcmanager-host.service");

    static int LinuxInstall()
    {
        var exe = CopySelf();
        File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Paths.Token();
        Directory.CreateDirectory(Path.GetDirectoryName(UnitPath)!);
        File.WriteAllText(UnitPath, $"""
            [Unit]
            Description=McManager (runs your Minecraft servers)
            After=network-online.target

            [Service]
            ExecStart="{exe}"
            Environment=MCM_DATA={Paths.Data}
            Restart=on-failure
            RestartSec=5
            # Only the host gets the stop signal; it saves and stops each server through its agent first.
            KillMode=mixed
            TimeoutStopSec=150
            StandardOutput=append:{Path.Combine(Paths.Logs, "host.log")}
            StandardError=append:{Path.Combine(Paths.Logs, "host.log")}

            [Install]
            WantedBy=default.target
            """);
        Sh("systemctl", "--user", "daemon-reload");
        var (code, _) = Sh("systemctl", "--user", "enable", "--now", "mcmanager-host.service");
        Sh("systemctl", "--user", "restart", "mcmanager-host.service");
        // Keep running after logout and start at boot (allowed for your own user on most distros).
        Sh("loginctl", "enable-linger", Environment.UserName);
        return code;
    }

    static int LinuxUninstall()
    {
        Sh("systemctl", "--user", "disable", "--now", "mcmanager-host.service");
        if (File.Exists(UnitPath)) File.Delete(UnitPath);
        Sh("systemctl", "--user", "daemon-reload");
        return 0;
    }
}
