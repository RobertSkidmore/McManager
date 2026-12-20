using System.Globalization;
using System.Text.RegularExpressions;
using McManager.Shared;

namespace McManager.Agent.Lab;

/// <summary>
/// Simulated players for a sandbox, using Carpet's fake players (/player NAME spawn). They are real
/// ServerPlayer objects to the game: they load and tick chunks, spawn mobs and count toward the
/// view/simulation distance exactly like a person would (only network traffic is missing).
/// Movement is one command per half second for the whole group: every bot steps forward along its
/// facing ("^ ^ ^N" local coordinates) at a fixed height. Loop bots also turn a little each step,
/// so they circle inside pre-generated terrain; ray bots fly straight into new terrain. The height
/// is fixed on purpose - asking for the terrain height would force the game to load chunks
/// synchronously on the main thread, which real players never cause and which would skew results.
/// </summary>
public sealed partial class BotFleet : IAsyncDisposable
{
    public const double Y = 110;
    private readonly Sandbox _sb;
    private readonly LabRun _run;
    private CancellationTokenSource? _moveCts;
    private Task? _moveTask;
    private static int _serial;

    public sealed class Bot
    {
        public string Name { get; init; } = "";
        /// <summary>loop | ray | still</summary>
        public string Mode { get; init; } = "loop";
        public double Yaw { get; init; }
    }

    public List<Bot> Bots { get; } = new();
    public int Count => Bots.Count;
    /// <summary>Travel speed in blocks per second.</summary>
    public double Speed { get; set; } = 8;
    public double LoopRadius { get; set; } = 96;

    public BotFleet(LabRun run, Sandbox sb)
    {
        _run = run;
        _sb = sb;
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static bool IsError(string? r) => r == null ||
        r.Contains("Unknown or incomplete command", StringComparison.OrdinalIgnoreCase) ||
        r.Contains("Incorrect argument", StringComparison.OrdinalIgnoreCase) ||
        r.Contains("<--[HERE]", StringComparison.Ordinal);

    /// <summary>Direction (dx, dz) to Minecraft yaw (0 = +Z/south, -90 = +X/east).</summary>
    public static double YawFor(double dx, double dz) => Math.Atan2(-dx, dz) * 180 / Math.PI;

    public async Task<Bot> SpawnAsync(string mode, double x, double z, double yaw)
    {
        var name = $"mcmlab{Interlocked.Increment(ref _serial) % 10000:0000}";
        x = Math.Floor(x) + 0.5;
        z = Math.Floor(z) + 0.5;
        var spawn = Inv($"player {name} spawn at {x:0.0#} {Y:0} {z:0.0#} facing {yaw:0.#} 0 in minecraft:overworld in creative");
        var resp = await _sb.TryCmdAsync(spawn);
        if (IsError(resp))
        {
            // Older/newer Carpet grammar: spawn plainly, then place it.
            resp = await _sb.TryCmdAsync($"player {name} spawn");
            if (IsError(resp))
                throw new LabAbortException($"Couldn't create a fake player with Carpet: {resp?.Trim() ?? "no reply"}");
        }

        // Spawning resolves the game profile asynchronously; wait until the player is in the world.
        var present = false;
        for (var i = 0; i < 40 && !present; i++)
        {
            var r = await _sb.TryCmdAsync($"execute if entity {name}");
            present = r?.Contains("Test passed", StringComparison.OrdinalIgnoreCase) == true;
            if (!present) await _run.Delay(TimeSpan.FromMilliseconds(500));
        }
        if (!present) throw new LabAbortException($"Carpet accepted the fake player '{name}' but it never appeared ({resp?.Trim()})");

        await _sb.TryCmdAsync($"gamemode creative {name}");
        await _sb.TryCmdAsync(Inv($"execute in minecraft:overworld run tp {name} {x:0.0#} {Y:0} {z:0.0#} {yaw:0.#} 0"));
        await _sb.TryCmdAsync($"tag {name} add mcmlab");
        if (mode != "still") await _sb.TryCmdAsync($"tag {name} add mcm{mode}");
        var bot = new Bot { Name = name, Mode = mode, Yaw = yaw };
        Bots.Add(bot);
        return bot;
    }

    public void StartMoving()
    {
        if (_moveTask != null) return;
        _moveCts = CancellationTokenSource.CreateLinkedTokenSource(_run.Ct);
        var ct = _moveCts.Token;
        _moveTask = Task.Run(async () =>
        {
            const double interval = 0.5;
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                var step = Speed * interval;
                var turn = step / LoopRadius * 180 / Math.PI;
                try
                {
                    if (Bots.Any(b => b.Mode == "loop"))
                        await _sb.Rcon.TrySendAsync(Inv($"execute as @a[tag=mcmloop] at @s positioned ~ {Y:0} ~ run tp @s ^ ^ ^{step:0.###} ~{turn:0.###} 0"), ct);
                    if (Bots.Any(b => b.Mode == "ray"))
                        await _sb.Rcon.TrySendAsync(Inv($"execute as @a[tag=mcmray] at @s positioned ~ {Y:0} ~ run tp @s ^ ^ ^{step:0.###}"), ct);
                }
                catch (OperationCanceledException) { break; }
                var wait = TimeSpan.FromSeconds(interval) - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero)
                {
                    try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
                }
            }
        }, ct);
    }

    public async Task StopMovingAsync()
    {
        if (_moveTask == null) return;
        _moveCts?.Cancel();
        try { await _moveTask; } catch { }
        _moveTask = null;
        _moveCts?.Dispose();
        _moveCts = null;
    }

    /// <summary>Share of bots whose terrain just ahead of them is loaded and ticking (0..1).</summary>
    public async Task<double?> ReadyFractionAsync()
    {
        if (Bots.Count == 0) return null;
        // One check per bot: a single-source "if loaded" answers a plain "Test passed"/"Test failed",
        // which is unambiguous (a multi-source reply may or may not include a count).
        int ok = 0, answered = 0;
        foreach (var b in Bots.ToList())
        {
            var r = await _sb.TryCmdAsync($"execute as {b.Name} at @s if loaded ^ ^ ^24");
            if (r == null) continue;
            answered++;
            if (r.Contains("Test passed", StringComparison.OrdinalIgnoreCase)) ok++;
        }
        return answered == 0 ? null : (double)ok / answered;
    }

    [GeneratedRegex(@"\[(-?[\d.E+-]+)d, (-?[\d.E+-]+)d, (-?[\d.E+-]+)d\]")]
    private static partial Regex PosRx();

    public async Task<(double X, double Z)?> PositionAsync(Bot bot)
    {
        var p = ParsePos(await _sb.TryCmdAsync($"data get entity {bot.Name} Pos"));
        return p == null ? null : (p.Value.X, p.Value.Z);
    }

    /// <summary>"X has the following entity data: [1.5d, 64.0d, -3.2d]" -> (1.5, 64, -3.2).</summary>
    public static (double X, double Y, double Z)? ParsePos(string? r)
    {
        var m = r != null ? PosRx().Match(r) : Match.Empty;
        if (!m.Success) return null;
        return (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
            double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
    }

    public async Task KillAllAsync()
    {
        await StopMovingAsync();
        foreach (var b in Bots) await _sb.TryCmdAsync($"player {b.Name} kill");
        Bots.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await StopMovingAsync();
            if (_sb.Running) foreach (var b in Bots) await _sb.Rcon.TrySendAsync($"player {b.Name} kill");
        }
        catch { }
        Bots.Clear();
    }
}

/// <summary>Where bots live: homes on a ring (spread out or grouped) and straight rays into new land.</summary>
public static class Layout
{
    public record Home(double X, double Z, double Yaw);

    /// <summary>n points on a ring around (cx, cz), at least <paramref name="spacing"/> apart.</summary>
    public static List<Home> Ring(double cx, double cz, int n, double spacing, double minRadius = 0)
    {
        var list = new List<Home>();
        // Neighbours on a ring of radius r are 2r·sin(π/n) apart in a straight line.
        var r = n <= 1 ? minRadius : Math.Max(minRadius, spacing / (2 * Math.Sin(Math.PI / n)));
        for (var i = 0; i < n; i++)
        {
            var a = 2 * Math.PI * i / Math.Max(1, n);
            var dx = Math.Cos(a);
            var dz = Math.Sin(a);
            list.Add(new Home(cx + r * dx, cz + r * dz, BotFleet.YawFor(dx, dz)));
        }
        return list;
    }
}

/// <summary>Measured result of one load step (a "cell" of a sweep).</summary>
public sealed class CellResult
{
    public double AvgMspt { get; set; }
    public double P95 { get; set; }
    public double P99Max { get; set; }
    public double ReadyPct { get; set; } = 100;
    public double HeapFloorMb { get; set; }
    public double HeapPeakMb { get; set; }
    public double HeapMaxMb { get; set; }
    public double CpuPct { get; set; }
    public double RssMb { get; set; }
    public int Samples { get; set; }
    public bool Crashed { get; set; }
    public string? Problem { get; set; }

    public double HeapFloorPct => HeapMaxMb > 0 ? HeapFloorMb / HeapMaxMb * 100 : 0;

    public string Tooltip()
    {
        if (Crashed) return "The test server crashed: " + (Problem ?? "unknown");
        var parts = new List<string>
        {
            $"Average tick {AvgMspt:0.0} ms, P95 {P95:0.0} ms, worst P99 {P99Max:0.0} ms",
            $"Terrain ready ahead of players: {ReadyPct:0}%",
        };
        if (HeapMaxMb > 0) parts.Add($"Memory: {HeapFloorMb / 1024:0.0} GB in use after GC of {HeapMaxMb / 1024:0.0} GB ({HeapFloorPct:0}%)");
        parts.Add($"CPU: {CpuPct:0}% of the machine");
        if (Problem != null) parts.Add(Problem);
        return string.Join("\n", parts);
    }
}

public static partial class Sampler
{
    [GeneratedRegex(@"Average time per tick:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)] private static partial Regex AvgRx();
    [GeneratedRegex(@"P95:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)] private static partial Regex P95Rx();
    [GeneratedRegex(@"P99:?\s*([\d.,]+)\s*ms", RegexOptions.IgnoreCase)] private static partial Regex P99Rx();
    [GeneratedRegex(@"used (\d+)([KMG])", RegexOptions.IgnoreCase)] private static partial Regex UsedRx();

    private static double? Num(Regex rx, string s)
    {
        var m = rx.Match(s);
        return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Parses "/tick query": (average, P95, P99) in ms.</summary>
    public static (double? Avg, double? P95, double? P99) ParseTickQuery(string? s) =>
        s == null ? (null, null, null) : (Num(AvgRx(), s), Num(P95Rx(), s), Num(P99Rx(), s));

    /// <summary>JVM heap in use (MB) via jcmd GC.heap_info.</summary>
    public static async Task<double?> HeapUsedMbAsync(int pid, CancellationToken ct)
    {
        try
        {
            var r = await Shell.RunAsync("jcmd", new[] { pid.ToString(), "GC.heap_info" }, timeout: TimeSpan.FromSeconds(15), ct: ct);
            var m = UsedRx().Match(r.StdOut);
            if (!m.Success) return null;
            var n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return m.Groups[2].Value.ToUpperInvariant() switch { "K" => n / 1024, "M" => n, "G" => n * 1024, _ => n };
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return null; }
    }

    /// <summary>
    /// Samples the sandbox every 5 s for <paramref name="duration"/>: tick timings, how much of the
    /// terrain ahead of the bots is ready, heap (the lowest reading approximates live data after GC),
    /// CPU. Points also feed the app's live chart.
    /// </summary>
    public static async Task<CellResult> MeasureAsync(LabRun run, Sandbox sb, BotFleet? fleet, TimeSpan duration, bool chart = true)
    {
        var avgs = new List<double>();
        var p95s = new List<double>();
        var p99s = new List<double>();
        var ready = new List<double>();
        var heap = new List<double>();
        var cpu = new List<double>();
        double rss = 0;
        sb.CpuPercent();
        var until = DateTime.UtcNow + duration;
        var i = 0;
        var result = new CellResult { HeapMaxMb = sb.XmxMb };
        while (DateTime.UtcNow < until)
        {
            await run.Delay(TimeSpan.FromSeconds(5));
            if (!sb.Running || sb.OutOfMemory)
            {
                result.Crashed = true;
                result.Problem = sb.OutOfMemory ? "Ran out of memory (OutOfMemoryError)" : "The test server stopped unexpectedly";
                break;
            }
            var (avg, p95, p99) = ParseTickQuery(await sb.TryCmdAsync("tick query"));
            if (avg is double a) avgs.Add(a);
            if (p95 is double b) p95s.Add(b);
            if (p99 is double c) p99s.Add(c);
            if (fleet != null && await fleet.ReadyFractionAsync() is double rf) ready.Add(rf * 100);
            if (i++ % 2 == 0 && sb.Pid is int pid && await HeapUsedMbAsync(pid, run.Ct) is double h) heap.Add(h);
            if (sb.CpuPercent() is double cp) cpu.Add(cp);
            rss = Math.Max(rss, sb.RssMb() ?? 0);
            if (chart) run.Point(new LabPoint { T = DateTimeOffset.Now, Mspt = avg, P95 = p95, Bots = fleet?.Count ?? 0 });
        }
        result.Samples = avgs.Count;
        result.AvgMspt = avgs.Count > 0 ? avgs.Average() : 0;
        result.P95 = Percentile(p95s, 0.9);
        result.P99Max = p99s.Count > 0 ? p99s.Max() : 0;
        result.ReadyPct = ready.Count > 0 ? ready.Average() : 100;
        result.HeapFloorMb = heap.Count > 0 ? heap.Min() : 0;
        result.HeapPeakMb = heap.Count > 0 ? heap.Max() : 0;
        result.CpuPct = cpu.Count > 0 ? cpu.Average() : 0;
        result.RssMb = rss;
        if (!result.Crashed && result.Samples == 0) { result.Crashed = true; result.Problem = "The test server stopped answering"; }
        return result;
    }

    public static double Percentile(List<double> xs, double q)
    {
        if (xs.Count == 0) return 0;
        var s = xs.OrderBy(x => x).ToList();
        return s[(int)Math.Min(s.Count - 1, Math.Floor(q * s.Count))];
    }

    /// <summary>good = comfortable, warn = playable but near the limit, bad = lagging / not keeping up.</summary>
    public static string Verdict(CellResult r, double idealMspt)
    {
        if (r.Crashed) return "bad";
        if (r.AvgMspt <= idealMspt && r.P95 <= 50 && r.ReadyPct >= 95 && r.HeapFloorPct <= 80) return "good";
        if (r.AvgMspt <= 45 && r.P95 <= 70 && r.ReadyPct >= 85 && r.HeapFloorPct <= 92) return "warn";
        return "bad";
    }

    public static string WhyBad(CellResult r)
    {
        if (r.Crashed) return r.Problem ?? "crashed";
        var why = new List<string>();
        if (r.AvgMspt > 45 || r.P95 > 70) why.Add($"lagging ({r.AvgMspt:0} ms/tick)");
        if (r.ReadyPct < 85) why.Add($"terrain not loading fast enough ({r.ReadyPct:0}% ready)");
        if (r.HeapFloorPct > 92) why.Add("out of memory");
        return why.Count > 0 ? string.Join(", ", why) : "over the limit";
    }
}

/// <summary>Chunky inside a sandbox: pre-generate areas and measure raw generation speed.</summary>
public static partial class SandboxChunky
{
    [GeneratedRegex(@"Rate:\s*([\d.,]+)\s*cps", RegexOptions.IgnoreCase)] private static partial Regex RateRx();
    [GeneratedRegex(@"\(([\d.,]+)%\)")] private static partial Regex PctRx();

    private static async Task RunAsync(Sandbox sb, string cmd)
    {
        var o = await sb.TryCmdAsync(cmd) ?? "";
        if (o.Contains("confirm", StringComparison.OrdinalIgnoreCase) && !cmd.EndsWith("confirm")) await sb.TryCmdAsync("chunky confirm");
    }

    private static async Task StartTaskAsync(Sandbox sb, double x, double z, double radius, string shape)
    {
        await RunAsync(sb, "chunky world minecraft:overworld");
        await RunAsync(sb, $"chunky shape {shape}");
        await RunAsync(sb, string.Create(CultureInfo.InvariantCulture, $"chunky center {x:0} {z:0}"));
        await RunAsync(sb, string.Create(CultureInfo.InvariantCulture, $"chunky radius {radius:0}"));
        await RunAsync(sb, "chunky start");
    }

    /// <summary>Generates every circle (existing chunks are skipped quickly). Returns the average generation rate.</summary>
    public static async Task<double?> PregenAsync(LabRun run, Sandbox sb, List<(double X, double Z, double R)> circles, Action<double>? progress)
    {
        var rates = new List<double>();
        void OnLine(string l)
        {
            if (!l.Contains("[Chunky]")) return;
            var m = RateRx().Match(l);
            if (m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0)
                lock (rates) rates.Add(r);
        }
        sb.Line += OnLine;
        try
        {
            for (var i = 0; i < circles.Count; i++)
            {
                var (x, z, r) = circles[i];
                var chunks = Math.PI * r * r / 256;
                var finished = sb.WaitForLineAsync(l => l.Contains("[Chunky]") && (l.Contains("Task finished") || l.Contains("Task stopped") || l.Contains("Task cancel")),
                    TimeSpan.FromSeconds(Math.Max(600, chunks / 40)));
                await StartTaskAsync(sb, x, z, r, "circle");
                var line = await finished;
                if (line == null) throw new LabAbortException("Chunky didn't finish pre-generating the test area in time");
                progress?.Invoke((i + 1.0) / circles.Count);
            }
        }
        finally { sb.Line -= OnLine; }
        lock (rates) return rates.Count > 0 ? rates.Skip(rates.Count / 5).DefaultIfEmpty(rates.Average()).Average() : null;
    }

    /// <summary>Runs Chunky on untouched land for a while and returns the sustained chunks/second.</summary>
    public static async Task<double?> MeasureRateAsync(LabRun run, Sandbox sb, double x, double z, TimeSpan duration)
    {
        var rates = new List<double>();
        void OnLine(string l)
        {
            if (!l.Contains("[Chunky]")) return;
            var m = RateRx().Match(l);
            if (m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0)
                lock (rates) rates.Add(r);
        }
        sb.Line += OnLine;
        try
        {
            await StartTaskAsync(sb, x, z, 20000, "square");
            await run.Delay(duration);
            await RunAsync(sb, "chunky cancel minecraft:overworld");
        }
        finally { sb.Line -= OnLine; }
        await run.Delay(TimeSpan.FromSeconds(3));
        lock (rates)
        {
            // Skip the warm-up readings.
            var steady = rates.Skip(rates.Count / 3).ToList();
            return steady.Count > 0 ? steady.Average() : rates.Count > 0 ? rates.Average() : null;
        }
    }
}
