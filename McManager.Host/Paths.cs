using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace McManager.Host;

/// <summary>Where McManager keeps its servers, Java, logs and token. One folder per machine.</summary>
public static class Paths
{
    public static readonly string Data = Init();
    public static string Servers => Dir(Path.Combine(Data, "servers"));
    public static string Java => Dir(Path.Combine(Data, "java"));
    public static string Tools => Dir(Path.Combine(Data, "tools"));
    public static string Logs => Dir(Path.Combine(Data, "logs"));
    public static string TokenFile => Path.Combine(Data, "token.txt");
    public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    static string Init()
    {
        var env = Environment.GetEnvironmentVariable("MCM_DATA");
        string d;
        if (!string.IsNullOrWhiteSpace(env)) d = env;
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "McManager");
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            d = Path.Combine(string.IsNullOrEmpty(xdg) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share") : xdg, "mcmanager");
        }
        return Dir(d);
    }

    public static string Dir(string p) { Directory.CreateDirectory(p); return p; }

    /// <summary>Token the desktop app must send. Created once; the app reads it from this file.</summary>
    public static string Token()
    {
        if (File.Exists(TokenFile)) { var t = File.ReadAllText(TokenFile).Trim(); if (t.Length >= 32) return t; }
        var tok = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        File.WriteAllText(TokenFile, tok);
        return tok;
    }
}
