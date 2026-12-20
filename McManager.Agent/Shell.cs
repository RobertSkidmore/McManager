using System.Diagnostics;

namespace McManager.Agent;

public record ShellResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
    public string Combined => (StdOut + "\n" + StdErr).Trim();
}

/// <summary>Runs external programs with an argument list (never through a shell, so no quoting bugs).</summary>
public static class Shell
{
    public static async Task<ShellResult> RunAsync(string file, IEnumerable<string> args, string? workDir = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (workDir != null) psi.WorkingDirectory = workDir;

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}");
        proc.StandardInput.Close();
        var stdout = proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromMinutes(30));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{file} {string.Join(' ', args)} timed out");
        }
        return new ShellResult(proc.ExitCode, await stdout, await stderr);
    }

    public static Task<ShellResult> RunAsync(string file, params string[] args) => RunAsync(file, (IEnumerable<string>)args);

    /// <summary>cp -a (preserves perms/timestamps, handles big world folders efficiently).</summary>
    public static async Task CopyAsync(string src, string dst, CancellationToken ct = default)
    {
        if (OperatingSystem.IsWindows()) { await Task.Run(() => CopyTree(src, dst, ct), ct); return; }
        var r = await RunAsync("cp", new[] { "-a", "--reflink=auto", src, dst }, ct: ct);
        if (!r.Ok) throw new IOException($"cp {src} -> {dst} failed: {r.Combined}");
    }

    public static async Task RemoveAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        if (OperatingSystem.IsWindows())
        {
            await Task.Run(() =>
            {
                if (File.Exists(path)) { File.SetAttributes(path, FileAttributes.Normal); File.Delete(path); return; }
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(path, true);
            }, ct);
            return;
        }
        var r = await RunAsync("rm", new[] { "-rf", "--", path }, ct: ct);
        if (!r.Ok) throw new IOException($"rm {path} failed: {r.Combined}");
    }

    /// <summary>Windows stand-in for cp -a: copies a file or a folder tree, keeping timestamps.</summary>
    private static void CopyTree(string src, string dst, CancellationToken ct)
    {
        if (File.Exists(src)) { File.Copy(src, dst, true); File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src)); return; }
        if (!Directory.Exists(src)) throw new IOException($"copy {src}: not found");
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var to = Path.Combine(dst, Path.GetRelativePath(src, f));
            File.Copy(f, to, true);
            File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(f));
        }
    }
}
