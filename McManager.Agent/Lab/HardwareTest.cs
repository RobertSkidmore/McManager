using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using McManager.Shared;
using static McManager.Agent.Lab.LabFmt;

namespace McManager.Agent.Lab;

/// <summary>
/// #8 Hardware baseline: CPU (one core and all cores, clock speed and temperature under load),
/// memory (free, swap activity, bandwidth) and the disk the world lives on (sequential speed,
/// random reads, and fsync latency - which matters because sync-chunk-writes makes every chunk
/// save wait for it). Every run is compared with the previous one so slowdowns stand out.
/// </summary>
public partial class HardwareTest(LabServices s) : ILabTest
{
    public LabTestInfo Info => new()
    {
        Id = "hardware", Name = "Hardware baseline", Group = "Live server", Icon = "Server24", Heavy = true, Duration = "about 2 minutes",
        Description = "Measures the server machine itself - CPU speed per core and across all cores, clock speed and temperature under load, memory and swap, " +
                      "and how fast the world's disk reads, writes and syncs. Compared with the last run, so you notice if something gets slower.",
        Options = new()
        {
            new() { Key = "diskMb", Label = "Disk test size (MB)", Kind = "int", Default = "1024", Min = 256, Max = 8192 },
        },
    };

    public async Task RunAsync(LabRun run)
    {
        var prev = s.Lab?.LatestReport("hardware");
        var m = run.Report.Metrics;
        var notes = new List<(string Sev, string Text, string? Detail)>();
        var vm0 = VmStat();
        var liveCpu = s.Monitor.Latest?.ProcCpu;

        // ---- CPU
        run.Phase("CPU: one core");
        var single = await Task.Run(() => CpuKernel(TimeSpan.FromSeconds(4), run.Ct));
        m["cpuSingleMops"] = single;
        run.Progress(0.12);
        run.Phase("CPU: compression speed (what chunk saving and networking use)");
        m["deflateMBs"] = await Task.Run(() => DeflateSpeed(TimeSpan.FromSeconds(3)));
        run.Progress(0.2);

        run.Phase($"CPU: all {Environment.ProcessorCount} threads");
        var mhz = new List<double>();
        var temps = new List<double>();
        using var samplerCts = CancellationTokenSource.CreateLinkedTokenSource(run.Ct);
        var sampler = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(700, samplerCts.Token);
                    if (CpuMhz() is double f) lock (mhz) mhz.Add(f);
                    if (CoreTemp() is double t) lock (temps) temps.Add(t);
                }
            }
            catch (OperationCanceledException) { }
        });
        var multi = await Task.Run(() =>
        {
            var totals = new double[Environment.ProcessorCount];
            Parallel.For(0, totals.Length, new ParallelOptions { MaxDegreeOfParallelism = totals.Length }, i => totals[i] = CpuKernel(TimeSpan.FromSeconds(6), run.Ct));
            return totals.Sum();
        });
        samplerCts.Cancel();
        await sampler;
        m["cpuMultiMops"] = multi;
        m["cpuScaling"] = multi / Math.Max(0.001, single);
        double avgMhz, peakTemp;
        lock (mhz) avgMhz = mhz.Count > 0 ? mhz.Average() : 0;
        lock (temps) peakTemp = temps.Count > 0 ? temps.Max() : 0;
        var maxMhz = ReadNum("/sys/devices/system/cpu/cpu0/cpufreq/scaling_max_freq") / 1000;
        if (avgMhz > 0) m["cpuMhzLoaded"] = avgMhz;
        if (peakTemp > 0) m["cpuTempMax"] = peakTemp;
        run.Progress(0.4);

        // ---- memory
        run.Phase("Memory bandwidth");
        m["memGBs"] = await Task.Run(MemBandwidth);
        var mem = MemInfo();
        m["memAvailMb"] = mem.Avail;
        m["swapUsedMb"] = mem.SwapUsed;
        run.Progress(0.5);

        // ---- disk (same filesystem as the world)
        var diskMb = run.OptInt("diskMb", 1024, 256, 8192);
        var dir = Path.Combine(run.WorkDir, "disktest");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "test.bin");
        if (LabRun.DiskFreeGb(dir) < diskMb / 1024.0 + 5) throw new LabAbortException("Not enough free disk space for the disk test.");
        run.Phase("Disk: sequential write");
        var sw = Stopwatch.StartNew();
        var w = await Shell.RunAsync("dd", new[] { "if=/dev/zero", $"of={file}", "bs=4M", $"count={diskMb / 4}", "oflag=direct", "conv=fsync", "status=none" }, timeout: TimeSpan.FromMinutes(5), ct: run.Ct);
        if (!w.Ok) throw new IOException("Disk write test failed: " + w.Combined);
        m["diskWriteMBs"] = diskMb / sw.Elapsed.TotalSeconds;
        run.Progress(0.62);
        run.Phase("Disk: sequential read");
        sw.Restart();
        var r = await Shell.RunAsync("dd", new[] { $"if={file}", "of=/dev/null", "bs=4M", "iflag=direct", "status=none" }, timeout: TimeSpan.FromMinutes(5), ct: run.Ct);
        if (r.Ok) m["diskReadMBs"] = diskMb / sw.Elapsed.TotalSeconds;
        run.Progress(0.72);
        run.Phase("Disk: random 4 KB reads");
        var (iops, lat) = await Task.Run(() => RandomReads(file, TimeSpan.FromSeconds(4)));
        if (iops > 0) { m["diskRandIops"] = iops; m["diskRandLatMs"] = lat; }
        run.Progress(0.84);
        run.Phase("Disk: fsync latency (chunk saves wait on this)");
        var (fsAvg, fsP99) = await Task.Run(() => FsyncLatency(Path.Combine(dir, "sync.bin"), 200));
        m["fsyncAvgMs"] = fsAvg;
        m["fsyncP99Ms"] = fsP99;
        try { File.Delete(file); } catch { }
        var nvmeTemp = HwmonTemp("nvme");
        if (nvmeTemp > 0) m["diskTemp"] = nvmeTemp;
        var freeGb = LabRun.DiskFreeGb(s.ServerDir);
        m["diskFreeGb"] = freeGb;

        var vm1 = VmStat();
        var swappedMb = ((vm1.In - vm0.In) + (vm1.Out - vm0.Out)) * 4 / 1024.0;
        run.Progress(0.97);

        // ---- report
        var pm = prev?.Metrics ?? new Dictionary<string, double>();
        var table = new LabTable
        {
            Title = "Measurements", Columns = new() { "Measure", "Now", "Last run", "Change" },
            Note = prev != null ? $"Last run: {prev.FinishedAt.LocalDateTime:yyyy-MM-dd HH:mm}. Changes within about ±5% are normal variation." : "First run - later runs will be compared with this one.",
        };
        void Row(string label, string key, string fmt, string unit, bool higherIsBetter, string? sevOverride = null)
        {
            if (!m.TryGetValue(key, out var now)) return;
            string? change = null, sev = sevOverride;
            if (pm.TryGetValue(key, out var was) && was > 0)
            {
                var pct = (now - was) / was * 100;
                change = $"{pct:+0;-0}%";
                var worse = higherIsBetter ? pct < -15 : pct > 25;
                var better = higherIsBetter ? pct > 15 : pct < -25;
                sev ??= worse ? "warn" : better ? "good" : null;
            }
            table.Rows.Add(new()
            {
                C(label), C(now.ToString(fmt, CultureInfo.InvariantCulture) + unit, sev),
                C(pm.TryGetValue(key, out var w2) ? w2.ToString(fmt, CultureInfo.InvariantCulture) + unit : "-"), C(change ?? "", sev),
            });
        }
        Row("CPU, one core", "cpuSingleMops", "0", " Mops/s", true);
        Row($"CPU, all {Environment.ProcessorCount} threads", "cpuMultiMops", "0", " Mops/s", true);
        Row("Multi-core scaling", "cpuScaling", "0.0", "×", true);
        Row("Compression (zlib)", "deflateMBs", "0", " MB/s", true);
        Row("Clock speed under load", "cpuMhzLoaded", "0", " MHz", true);
        Row("CPU temperature (peak)", "cpuTempMax", "0", " °C", false, peakTemp >= 90 ? "bad" : peakTemp >= 80 ? "warn" : null);
        Row("Memory copy speed", "memGBs", "0.0", " GB/s", true);
        Row("Memory available", "memAvailMb", "0", " MB", true);
        Row("Swap in use", "swapUsedMb", "0", " MB", false);
        Row("Disk write (sequential)", "diskWriteMBs", "0", " MB/s", true);
        Row("Disk read (sequential)", "diskReadMBs", "0", " MB/s", true);
        Row("Disk random 4 KB reads", "diskRandIops", "0", " IOPS", true);
        Row("Disk random read latency", "diskRandLatMs", "0.000", " ms", false);
        Row("Disk fsync latency (avg)", "fsyncAvgMs", "0.00", " ms", false, fsAvg > 10 ? "bad" : fsAvg > 4 ? "warn" : null);
        Row("Disk fsync latency (p99)", "fsyncP99Ms", "0.00", " ms", false);
        Row("Disk temperature", "diskTemp", "0", " °C", false, nvmeTemp >= 70 ? "warn" : null);
        Row("Disk free", "diskFreeGb", "0", " GB", true, freeGb < 20 ? "bad" : freeGb < 50 ? "warn" : null);
        run.Report.Tables.Add(table);

        if (peakTemp >= 90) notes.Add(("bad", $"The CPU reached {peakTemp:0} °C under load - it's probably slowing itself down to cool off.", "Clean the dust out, check the cooler is seated, and that the case has airflow."));
        else if (peakTemp >= 80) notes.Add(("warn", $"The CPU got warm under load ({peakTemp:0} °C).", null));
        if (maxMhz > 0 && avgMhz > 0 && avgMhz < maxMhz * 0.6)
            notes.Add(("warn", $"Under full load the CPU averaged {avgMhz:0} MHz, well below its {maxMhz:0} MHz maximum.", "That's normal for some CPUs on all cores, but it can also mean power limits or overheating."));
        if (swappedMb > 20) notes.Add(("warn", $"The machine was actively swapping during the test ({swappedMb:0} MB moved to/from disk).", "That means it's short of memory; anything swapped out gets very slow. Lower the server's -Xmx or add RAM."));
        else if (mem.SwapUsed > 1024) notes.Add(("info", $"{mem.SwapUsed / 1024:0.0} GB sits in swap, but nothing was actively swapping.", "That's just idle memory the system parked on disk - harmless unless it starts moving."));
        if (fsAvg > 4) notes.Add((fsAvg > 10 ? "bad" : "warn", $"The disk takes {fsAvg:0.0} ms to confirm each write (fsync).", "With sync-chunk-writes=true the server waits for this on chunk saves. A slower/older disk or a busy one shows up here."));
        if (freeGb < 20) notes.Add(("bad", $"Only {freeGb:0} GB of disk left.", "Backups and world growth will fill it - delete old backups or add space."));
        if (liveCpu is double lc && lc > 15) notes.Add(("info", $"The live server was using {lc:0}% CPU during the test, which lowers these numbers a bit.", null));
        if (prev != null && pm.TryGetValue("cpuSingleMops", out var ps) && single < ps * 0.85)
            notes.Add(("warn", $"Single-core CPU speed is {100 - single / ps * 100:0}% lower than last time.", "Check temperatures, power settings, and whether something else is running."));
        if (prev != null && pm.TryGetValue("diskWriteMBs", out var pw) && m["diskWriteMBs"] < pw * 0.7)
            notes.Add(("warn", "Disk writes are much slower than last time.", "SSDs slow down when almost full or when they're wearing out."));
        foreach (var (sev, text, detail) in notes) run.Finding(sev, text, detail);

        var bad = notes.Any(n => n.Sev == "bad");
        var warn = notes.Any(n => n.Sev == "warn");
        run.Report.Outcome = bad ? "bad" : warn ? "warn" : "good";
        run.Report.Headline = bad || warn
            ? notes.First(n => n.Sev is "bad" or "warn").Text
            : $"Healthy: {single:0} Mops/s per core ({m["cpuScaling"]:0.0}× on all threads), disk {m["diskWriteMBs"]:0} MB/s write with {fsAvg:0.0} ms fsync, {mem.Avail / 1024:0.0} GB memory free.";
    }

    // ------------------------------------------------------------------ CPU

    /// <summary>A mix of hashing, branching and dictionary work similar in spirit to game logic. Returns millions of ops/s.</summary>
    private static double CpuKernel(TimeSpan duration, CancellationToken ct)
    {
        var dict = new Dictionary<int, int>(1 << 16);
        ulong x = 0x9E3779B97F4A7C15;
        long ops = 0;
        double acc = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration && !ct.IsCancellationRequested)
        {
            for (var i = 0; i < 20000; i++)
            {
                x ^= x << 13; x ^= x >> 7; x ^= x << 17;
                var k = (int)(x & 0xFFFF);
                if ((x & 3) == 0) dict[k] = i;
                else if (dict.TryGetValue(k, out var v)) acc += v * 0.5;
                acc += Math.Sqrt(k + 1);
            }
            ops += 20000;
        }
        GC.KeepAlive(acc);
        return ops / sw.Elapsed.TotalSeconds / 1e6;
    }

    private static double DeflateSpeed(TimeSpan duration)
    {
        // Semi-compressible data (like chunk NBT): repeated structure with noise.
        var data = new byte[4 << 20];
        var rng = new Random(42);
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(i % 64 < 48 ? (i / 64) & 0x1F : rng.Next(256));
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
            bytes += data.Length;
        }
        return bytes / sw.Elapsed.TotalSeconds / 1048576;
    }

    private static double MemBandwidth()
    {
        // 64 MB each: far bigger than any CPU cache (so this measures RAM), small enough for the
        // agent's own 512 MB heap limit.
        var a = new byte[64 << 20];
        var b = new byte[64 << 20];
        new Random(1).NextBytes(a.AsSpan(0, 1 << 20));
        long bytes = 0;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(2))
        {
            Buffer.BlockCopy(a, 0, b, 0, a.Length);
            bytes += a.Length;
        }
        GC.KeepAlive(b);
        return bytes / sw.Elapsed.TotalSeconds / 1073741824;
    }

    [GeneratedRegex(@"^cpu MHz\s*:\s*([\d.]+)", RegexOptions.Multiline)]
    private static partial Regex MhzRx();

    private static double? CpuMhz()
    {
        try
        {
            var v = MhzRx().Matches(File.ReadAllText("/proc/cpuinfo")).Select(x => double.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            return v.Count > 0 ? v.Average() : null;
        }
        catch { return null; }
    }

    private static double? CoreTemp()
    {
        var t = HwmonTemp("coretemp");
        if (t <= 0) t = HwmonTemp("k10temp");
        return t > 0 ? t : null;
    }

    private static double HwmonTemp(string name)
    {
        try
        {
            foreach (var h in Directory.GetDirectories("/sys/class/hwmon"))
            {
                if (!File.Exists(Path.Combine(h, "name")) || File.ReadAllText(Path.Combine(h, "name")).Trim() != name) continue;
                return Directory.GetFiles(h, "temp*_input").Select(ReadNum).DefaultIfEmpty(0).Max() / 1000;
            }
        }
        catch { }
        return 0;
    }

    private static double ReadNum(string path)
    {
        try { return double.Parse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    private static (double Avail, double SwapUsed) MemInfo()
    {
        double avail = 0, swapTotal = 0, swapFree = 0;
        try
        {
            foreach (var l in File.ReadLines("/proc/meminfo"))
            {
                var n = long.TryParse(Regex.Match(l, @"\d+").Value, out var v) ? v / 1024.0 : 0;
                if (l.StartsWith("MemAvailable:")) avail = n;
                else if (l.StartsWith("SwapTotal:")) swapTotal = n;
                else if (l.StartsWith("SwapFree:")) swapFree = n;
            }
        }
        catch { }
        return (avail, swapTotal - swapFree);
    }

    private static (long In, long Out) VmStat()
    {
        long i = 0, o = 0;
        try
        {
            foreach (var l in File.ReadLines("/proc/vmstat"))
            {
                if (l.StartsWith("pswpin ")) i = long.Parse(l[7..]);
                else if (l.StartsWith("pswpout ")) o = long.Parse(l[8..]);
            }
        }
        catch { }
        return (i, o);
    }

    // ------------------------------------------------------------------ disk

    [DllImport("libc", SetLastError = true, EntryPoint = "open")] private static extern int SysOpen(string path, int flags);
    [DllImport("libc", SetLastError = true, EntryPoint = "pread")] private static extern nint SysPread(int fd, IntPtr buf, nuint count, long offset);
    [DllImport("libc", EntryPoint = "close")] private static extern int SysClose(int fd);
    private const int O_DIRECT = 0x4000;

    /// <summary>Random 4 KB reads that bypass the page cache (O_DIRECT), one at a time.</summary>
    private static (double Iops, double LatencyMs) RandomReads(string file, TimeSpan duration)
    {
        var size = new FileInfo(file).Length;
        var fd = SysOpen(file, O_DIRECT);
        if (fd < 0) return (0, 0);
        var raw = Marshal.AllocHGlobal(8192);
        try
        {
            var aligned = (IntPtr)(((long)raw + 4095) & ~4095L);
            var rng = new Random(7);
            var blocks = size / 4096;
            long n = 0;
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < duration)
            {
                var off = rng.NextInt64(blocks) * 4096;
                if (SysPread(fd, aligned, 4096, off) <= 0) break;
                n++;
            }
            var secs = sw.Elapsed.TotalSeconds;
            return n > 0 ? (n / secs, secs * 1000 / n) : (0, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(raw);
            SysClose(fd);
        }
    }

    private static (double Avg, double P99) FsyncLatency(string file, int count)
    {
        var times = new List<double>(count);
        var block = new byte[4096];
        new Random(3).NextBytes(block);
        using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
        {
            for (var i = 0; i < count; i++)
            {
                fs.Position = (i % 64) * 4096L;
                fs.Write(block);
                var sw = Stopwatch.StartNew();
                fs.Flush(flushToDisk: true);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
        }
        try { File.Delete(file); } catch { }
        times.Sort();
        return (times.Average(), times[(int)Math.Min(times.Count - 1, Math.Floor(times.Count * 0.99))]);
    }
}
