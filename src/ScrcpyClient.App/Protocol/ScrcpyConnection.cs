using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ScrcpyClient.Adb;

namespace ScrcpyClient.Protocol;

public sealed class ScrcpyConnection : IAsyncDisposable
{
    public const int DeviceNameFieldLength = 64;
    private const int DefaultForwardPort = 27183;

    private readonly AdbManager _adb;
    private readonly string _serial;
    private readonly string _socketName;
    private readonly bool _isForward;
    private readonly int _localPort;
    private Process? _serverProcess;
    private bool _tunnelRemoved;
    private bool _disposed;

    public string DeviceName { get; private set; } = string.Empty;
    public TcpClient? VideoClient { get; private set; }
    public TcpClient? AudioClient { get; private set; }
    public TcpClient? ControlClient { get; private set; }

    public NetworkStream? VideoStream => VideoClient?.GetStream();
    public NetworkStream? AudioStream => AudioClient?.GetStream();
    public NetworkStream? ControlStream => ControlClient?.GetStream();

    public bool IsForwardTunnel => _isForward;

    private ScrcpyConnection(AdbManager adb, string serial, string socketName, bool isForward, int localPort)
    {
        _adb = adb;
        _serial = serial;
        _socketName = socketName;
        _isForward = isForward;
        _localPort = localPort;
    }

    public static async Task<ScrcpyConnection> ConnectAsync(
        AdbManager adb,
        string serial,
        ScrcpyOptions options,
        Action<string>? onStatus = null,
        Action<string>? onServerLog = null,
        CancellationToken ct = default)
    {
        if (!options.Video && !options.Audio && !options.Control)
            throw new ArgumentException("Pelo menos um canal (vídeo, áudio ou controle) deve estar habilitado.");

        var serverPath = await adb.EnsureServerBinaryAsync(onStatus, ct).ConfigureAwait(false);
        onStatus?.Invoke("Enviando scrcpy-server para o celular...");
        await adb.PushServerAsync(serial, serverPath, ct).ConfigureAwait(false);

        uint scid = (uint)(RandomNumberGenerator.GetInt32(0, int.MaxValue) & 0x7FFFFFFF);
        string socketName = $"scrcpy_{scid:x8}";

        TcpListener? listener = null;
        bool useForward = false;
        int localPort;

        // Prefer adb reverse (zero-polling, instant connection). Fall back to adb forward if reverse fails.
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(4);
        localPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var revRes = await adb.SetupReverseTunnelAsync(serial, socketName, localPort, ct).ConfigureAwait(false);
        if (!revRes.Success)
        {
            listener.Stop();
            listener = null;
            useForward = true;
            localPort = await FindAvailablePortAsync().ConfigureAwait(false);
            var fwdRes = await adb.SetupForwardTunnelAsync(serial, localPort, socketName, ct).ConfigureAwait(false);
            if (!fwdRes.Success)
                throw new InvalidOperationException($"Falha ao configurar túnel ADB (reverse e forward): {fwdRes.StdErr} {fwdRes.StdOut}".Trim());
            onStatus?.Invoke("Túnel forward ADB configurado...");
        }
        else
        {
            onStatus?.Invoke("Túnel reverse ADB configurado...");
        }

        var conn = new ScrcpyConnection(adb, serial, socketName, useForward, localPort);
        try
        {
            onStatus?.Invoke("Iniciando servidor no Android...");
            using var serverDiedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            conn._serverProcess = adb.StartServerProcess(serial, scid, options, useForward, line =>
            {
                onServerLog?.Invoke(line);
            });
            conn._serverProcess.Exited += (_, _) =>
            {
                try { serverDiedCts.Cancel(); } catch { }
            };

            onStatus?.Invoke("Aguardando conexão do dispositivo...");

            if (!useForward)
            {
                Debug.Assert(listener is not null);
                using var reg = serverDiedCts.Token.Register(() =>
                {
                    try { listener.Stop(); } catch { }
                });

                try
                {
                    if (options.Video)
                        conn.VideoClient = await listener.AcceptTcpClientAsync(serverDiedCts.Token).ConfigureAwait(false);
                    if (options.Audio)
                        conn.AudioClient = await listener.AcceptTcpClientAsync(serverDiedCts.Token).ConfigureAwait(false);
                    if (options.Control)
                        conn.ControlClient = await listener.AcceptTcpClientAsync(serverDiedCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("O scrcpy-server encerrou antes de estabelecer a conexão.", ex);
                }
                finally
                {
                    listener.Stop();
                }
            }
            else
            {
                var first = await ConnectForwardFirstSocketAsync(localPort, serverDiedCts.Token).ConfigureAwait(false);
                if (first is null)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Não foi possível conectar ao scrcpy-server via adb forward.");
                }

                if (options.Video)
                    conn.VideoClient = first;

                if (options.Audio)
                    conn.AudioClient = !options.Video ? first : await ConnectTcpAsync(localPort, serverDiedCts.Token).ConfigureAwait(false);

                if (options.Control)
                    conn.ControlClient = (!options.Video && !options.Audio) ? first : await ConnectTcpAsync(localPort, serverDiedCts.Token).ConfigureAwait(false);
            }

            if (conn.ControlClient is not null)
                conn.ControlClient.NoDelay = true;

            await conn.RemoveTunnelSafeAsync().ConfigureAwait(false);

            var firstStream = conn.VideoStream ?? conn.AudioStream ?? conn.ControlStream
                ?? throw new InvalidOperationException("Nenhum socket aberto.");

            var nameBuf = new byte[DeviceNameFieldLength];
            if (!await DeviceMessageReader.ReadExactAsync(firstStream, nameBuf, ct).ConfigureAwait(false))
                throw new InvalidOperationException("Não foi possível ler o nome do dispositivo do servidor.");

            int nul = Array.IndexOf(nameBuf, (byte)0);
            int len = nul >= 0 ? nul : nameBuf.Length;
            conn.DeviceName = Encoding.UTF8.GetString(nameBuf, 0, len).Trim();

            return conn;
        }
        catch
        {
            listener?.Stop();
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<int> FindAvailablePortAsync()
    {
        try
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
        catch
        {
            return DefaultForwardPort;
        }
    }

    private static async Task<TcpClient> ConnectTcpAsync(int port, CancellationToken ct)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
        return client;
    }

    private static async Task<TcpClient?> ConnectForwardFirstSocketAsync(int port, CancellationToken ct)
    {
        var dummy = new byte[1];
        for (int attempt = 0; attempt < 100; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TcpClient? client = null;
            try
            {
                client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
                var stream = client.GetStream();
                int read = await stream.ReadAsync(dummy, ct).ConfigureAwait(false);
                if (read == 1)
                    return client;
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                throw;
            }
            catch
            {
                client?.Dispose();
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return null;
    }

    private async Task RemoveTunnelSafeAsync()
    {
        if (_tunnelRemoved)
            return;
        _tunnelRemoved = true;
        try
        {
            if (_isForward)
                await _adb.RemoveForwardTunnelAsync(_serial, _localPort).ConfigureAwait(false);
            else
                await _adb.RemoveReverseTunnelAsync(_serial, _socketName).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { VideoClient?.Dispose(); } catch { }
        try { AudioClient?.Dispose(); } catch { }
        try { ControlClient?.Dispose(); } catch { }

        await RemoveTunnelSafeAsync().ConfigureAwait(false);

        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                    _serverProcess.Kill(entireProcessTree: true);
            }
            catch { }
            try { _serverProcess.Dispose(); } catch { }
            _serverProcess = null;
        }
    }
}
