using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace McManager.Agent;

/// <summary>
/// Minimal Source-RCON client for Minecraft. The server runs under systemd with stdin bound to
/// /dev/null, so RCON is the only way to send commands to it. One connection, serialized access,
/// reconnects transparently. Password and port are read from server.properties on each connect.
/// </summary>
public class RconClient : IDisposable
{
    private readonly AgentConfig _cfg;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private int _nextId = 1;
    private DateTime _lastFailure = DateTime.MinValue;

    public bool Connected => _tcp?.Connected == true;
    public string? LastError { get; private set; }

    public RconClient(AgentConfig cfg) => _cfg = cfg;

    // Fixed endpoint (Test lab sandboxes) instead of reading the live server.properties.
    private readonly (string Host, int Port, string Password)? _fixed;

    public RconClient(string host, int port, string password)
    {
        _cfg = new AgentConfig();
        _fixed = (host, port, password);
    }

    public async Task<string> SendAsync(string command, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    await EnsureConnectedAsync(ct);
                    var result = await ExecuteAsync(command, ct);
                    LastError = null;
                    return result;
                }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or ObjectDisposedException)
                {
                    LastError = ex.Message;
                    Close();
                    if (attempt == 1) throw new RconException($"RCON failed: {ex.Message}");
                }
            }
            throw new RconException("RCON failed");
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Like SendAsync but never throws; returns null on failure.</summary>
    public async Task<string?> TrySendAsync(string command, CancellationToken ct = default)
    {
        try { return await SendAsync(command, ct); }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (_tcp?.Connected == true && _stream != null) return;

        // Don't hammer a server that's down: back off a few seconds after a failed connect.
        if (DateTime.UtcNow - _lastFailure < TimeSpan.FromSeconds(3))
            throw new IOException(LastError ?? "RCON unavailable (backing off)");

        string password, host;
        int port;
        if (_fixed is { } f)
        {
            (host, port, password) = f;
        }
        else
        {
            var props = PropertiesFile.Load(Path.Combine(_cfg.ServerDir, "server.properties"));
            if (!string.Equals(props.Get("enable-rcon"), "true", StringComparison.OrdinalIgnoreCase))
            {
                _lastFailure = DateTime.UtcNow;
                throw new IOException("RCON is disabled in server.properties (enable-rcon=false)");
            }
            password = props.Get("rcon.password") ?? "";
            port = int.TryParse(props.Get("rcon.port"), out var p) ? p : 25575;
            host = _cfg.RconHost;
        }

        try
        {
            var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            await tcp.ConnectAsync(host, port, cts.Token);
            _tcp = tcp;
            _stream = tcp.GetStream();

            var id = _nextId++;
            await WritePacketAsync(id, 3, password, ct);
            var (respId, _, _) = await ReadPacketAsync(ct, TimeSpan.FromSeconds(5));
            if (respId == -1) throw new IOException("RCON authentication failed (wrong rcon.password)");
        }
        catch (Exception ex) when (ex is not IOException)
        {
            _lastFailure = DateTime.UtcNow;
            Close();
            throw new IOException(ex is OperationCanceledException ? "RCON connect timed out" : ex.Message, ex);
        }
        catch
        {
            _lastFailure = DateTime.UtcNow;
            Close();
            throw;
        }
    }

    private async Task<string> ExecuteAsync(string command, CancellationToken ct)
    {
        var id = _nextId++;
        await WritePacketAsync(id, 2, command, ct);

        // Minecraft splits long responses into several 4096-byte packets with the same id and no
        // terminator, so: read the first packet, then keep reading while more arrive quickly.
        var sb = new StringBuilder();
        var (rid, _, body) = await ReadPacketAsync(ct, TimeSpan.FromSeconds(10));
        if (rid == id) sb.Append(body);
        while (body.Length >= 4000)
        {
            try
            {
                (rid, _, body) = await ReadPacketAsync(ct, TimeSpan.FromMilliseconds(250));
                if (rid == id) sb.Append(body);
            }
            catch (TimeoutException) { break; }
        }
        return sb.ToString();
    }

    private async Task WritePacketAsync(int id, int type, string body, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var buf = new byte[4 + 4 + 4 + payload.Length + 2];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), buf.Length - 4);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), type);
        payload.CopyTo(buf, 12);
        await _stream!.WriteAsync(buf, ct);
    }

    private async Task<(int id, int type, string body)> ReadPacketAsync(CancellationToken ct, TimeSpan timeout)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var header = new byte[4];
            await _stream!.ReadExactlyAsync(header, cts.Token);
            var len = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (len < 10 || len > 1 << 20) throw new IOException($"Bad RCON packet length {len}");
            var data = new byte[len];
            await _stream.ReadExactlyAsync(data, cts.Token);
            var id = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0));
            var type = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            var body = Encoding.UTF8.GetString(data, 8, len - 10);
            return (id, type, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("RCON response timed out");
        }
    }

    public void Close()
    {
        try { _stream?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _stream = null;
        _tcp = null;
    }

    public void Dispose() => Close();
}

public class RconException(string message) : Exception(message);
