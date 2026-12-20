using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace McManager.Host;

public record CheckResult(string Os, int Cores, long MemoryTotalMb, long MemoryFreeMb, long DiskFreeMb, string DataDir, bool PortFree, int SuggestedMaxMemoryMb, string? Warning, string? Blocker, long DiskTotalMb = -1, long UptimeSec = 0);

/// <summary>"Checking this PC": memory, disk, cores, port.</summary>
public static class SystemCheck
{
    public static CheckResult Run(int port = 25565)
    {
        var total = TotalMemoryMb();
        var free = FreeMemoryMb();
        var disk = DiskFreeMb(Paths.Data);
        // Leave room for the OS (and for playing on the same PC): a quarter of memory, at least 3 GB.
        var leave = Math.Max(3072, total / 4);
        var max = (int)Math.Clamp(total - leave, 1024, 16384);
        string? warn = null, block = null;
        if (total < 6 * 1024) warn = "Small servers only (about 5 players)";
        if (disk < 4 * 1024) block = "Not enough free disk space (needs 4 GB)";
        return new CheckResult(RuntimeInformation.OSDescription, Environment.ProcessorCount, total, free, disk, Paths.Data, PortFree(port), max, warn, block, DiskTotalMb(Paths.Data), Environment.TickCount64 / 1000);
    }

    public static bool PortFree(int port)
    {
        try { var l = new TcpListener(IPAddress.Any, port); l.Start(); l.Stop(); return true; }
        catch (SocketException) { return false; }
    }

    public static int FindFreePort(int start = 25565)
    {
        for (var p = start; p < start + 50; p++) if (PortFree(p) && !ServerManager.PortTaken(p)) return p;
        return start;
    }

    static long DiskTotalMb(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).TotalSize / 1048576; }
        catch { return -1; }
    }

    static long DiskFreeMb(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace / 1048576; }
        catch { return -1; }
    }

    // Physical memory of the machine (not the limit of this process).
    public static long TotalMemoryMb()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                foreach (var line in File.ReadLines("/proc/meminfo"))
                    if (line.StartsWith("MemTotal:")) return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var m = new MemStatus { dwLength = (uint)Marshal.SizeOf<MemStatus>() };
                if (GlobalMemoryStatusEx(ref m)) return (long)(m.ullTotalPhys / 1048576);
            }
        }
        catch { }
        return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576;
    }

    static long FreeMemoryMb()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                foreach (var line in File.ReadLines("/proc/meminfo"))
                    if (line.StartsWith("MemAvailable:")) return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1024;
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var m = new MemStatus { dwLength = (uint)Marshal.SizeOf<MemStatus>() };
                if (GlobalMemoryStatusEx(ref m)) return (long)(m.ullAvailPhys / 1048576);
            }
        }
        catch { }
        return -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemStatus
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MemStatus m);
}
