using System.Diagnostics;
using System.Text.RegularExpressions;
using ScrcpyClient.Adb;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace ScrcpyClient.Media;

public sealed record BluetoothAudioDevice(string Id, string Name, string? MacHex = null)
{
    public override string ToString() => Name;
}

public enum BluetoothSinkStatus
{
    Disconnected,
    Connecting,
    Connected,
    Error,
}

/// <summary>
/// Uses Windows 10/11 WinRT AudioPlaybackConnection (Bluetooth A2DP Sink) and assisted
/// Bluetooth pairing so an Android device (especially Android &lt; 11) routes 100% of its
/// audio output exclusively to the PC while silencing the phone's internal speaker.
/// </summary>
public sealed partial class BluetoothA2dpSinkService : IDisposable
{
    [GeneratedRegex(@"DEV_([0-9A-Fa-f]{12})", RegexOptions.IgnoreCase)]
    private static partial Regex DevMacRegex();

    [GeneratedRegex(@"&([0-9A-Fa-f]{12})_C[0-9A-Fa-f]+", RegexOptions.IgnoreCase)]
    private static partial Regex SnkMacRegex();

    [GeneratedRegex(@"([0-9A-Fa-f]{2}(?::[0-9A-Fa-f]{2}){5})")]
    private static partial Regex ColonMacRegex();

    private AudioPlaybackConnection? _connection;
    private bool _disposed;

    public BluetoothSinkStatus Status { get; private set; } = BluetoothSinkStatus.Disconnected;
    public string StatusMessage { get; private set; } = "Desconectado";
    public string? ConnectedDeviceName { get; private set; }

    public event Action<BluetoothSinkStatus, string>? StatusChanged;

    public static bool IsSupported
    {
        get
        {
            try
            {
                var selector = AudioPlaybackConnection.GetDeviceSelector();
                return !string.IsNullOrEmpty(selector);
            }
            catch
            {
                return false;
            }
        }
    }

    public static string? ExtractMacHexFromDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return null;

        var devMatch = DevMacRegex().Match(deviceId);
        if (devMatch.Success)
            return devMatch.Groups[1].Value.ToLowerInvariant();

        var snkMatch = SnkMacRegex().Match(deviceId);
        if (snkMatch.Success)
            return snkMatch.Groups[1].Value.ToLowerInvariant();

        // Check from the end because Bluetooth#Bluetooth<pcMac>-<remoteMac> puts remote MAC last.
        var matches = ColonMacRegex().Matches(deviceId);
        if (matches.Count > 0)
            return AdbParser.NormalizeMacHex(matches[^1].Value);

        return null;
    }

    public async Task<List<BluetoothAudioDevice>> GetPairedDevicesAsync()
    {
        var results = new List<BluetoothAudioDevice>();
        try
        {
            var selector = AudioPlaybackConnection.GetDeviceSelector();
            var devices = await DeviceInformation.FindAllAsync(selector);
            foreach (var info in devices)
            {
                var name = string.IsNullOrWhiteSpace(info.Name) ? info.Id : info.Name;
                var macHex = ExtractMacHexFromDeviceId(info.Id);
                results.Add(new BluetoothAudioDevice(info.Id, name, macHex));
            }
        }
        catch (Exception ex)
        {
            UpdateStatus(BluetoothSinkStatus.Error, $"Erro ao listar Bluetooth: {ex.Message}");
        }
        return results;
    }

    public async Task<BluetoothAudioDevice?> FindMatchingDeviceAsync(string? macAddress, string? btName, string? modelName)
    {
        var devices = await GetPairedDevicesAsync();
        if (devices.Count == 0)
            return null;

        var targetMac = AdbParser.NormalizeMacHex(macAddress);
        if (targetMac is not null)
        {
            var byMac = devices.FirstOrDefault(d => string.Equals(d.MacHex, targetMac, StringComparison.OrdinalIgnoreCase));
            if (byMac is not null)
                return byMac;
        }

        if (!string.IsNullOrWhiteSpace(btName))
        {
            var exact = devices.FirstOrDefault(d => string.Equals(d.Name, btName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;

            var partial = devices.FirstOrDefault(d =>
                d.Name.Contains(btName, StringComparison.OrdinalIgnoreCase) ||
                btName.Contains(d.Name, StringComparison.OrdinalIgnoreCase));
            if (partial is not null)
                return partial;
        }

        if (!string.IsNullOrWhiteSpace(modelName))
        {
            var byModel = devices.FirstOrDefault(d => d.Name.Contains(modelName, StringComparison.OrdinalIgnoreCase));
            if (byModel is not null)
                return byModel;
        }

        return null;
    }

    public async Task<(bool Connected, BluetoothAudioDevice? MatchedDevice)> TryAutoConnectForPhoneAsync(
        AdbBluetoothInfo? btInfo,
        string? modelName)
    {
        var matched = await FindMatchingDeviceAsync(btInfo?.MacAddress, btInfo?.Name, modelName);
        if (matched is null)
            return (false, null);

        bool connected = await ConnectAsync(matched);
        return (connected, matched);
    }

    public async Task<bool> PairAndConnectByMacAsync(
        string macAddress,
        string fallbackName,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!AdbParser.TryParseMacToUInt64(macAddress, out ulong btAddress))
        {
            UpdateStatus(BluetoothSinkStatus.Error, "Endereço MAC Bluetooth inválido.");
            return false;
        }

        onProgress?.Invoke($"Procurando {fallbackName} ({macAddress})...");
        UpdateStatus(BluetoothSinkStatus.Connecting, $"Pareando com {fallbackName}...");

        // Check if already available as paired A2DP sink first.
        var existing = await FindMatchingDeviceAsync(macAddress, fallbackName, null);
        if (existing is not null)
            return await ConnectAsync(existing);

        try
        {
            using var btDevice = await BluetoothDevice.FromBluetoothAddressAsync(btAddress);
            if (btDevice is null)
            {
                UpdateStatus(BluetoothSinkStatus.Error, "Celular não encontrado via Bluetooth. Deixe a tela desbloqueada e visível.");
                return false;
            }

            if (!btDevice.DeviceInformation.Pairing.IsPaired)
            {
                onProgress?.Invoke("Aceite o pedido de pareamento no celular...");
                var custom = btDevice.DeviceInformation.Pairing.Custom;

                void OnPairingRequested(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
                {
                    if (args.PairingKind == DevicePairingKinds.ConfirmPinMatch)
                        onProgress?.Invoke($"Confirmando PIN ({args.Pin}) no celular...");
                    args.Accept();
                }

                custom.PairingRequested += OnPairingRequested;
                DevicePairingResult pairResult;
                try
                {
                    pairResult = await custom.PairAsync(
                        DevicePairingKinds.ConfirmOnly | DevicePairingKinds.ConfirmPinMatch);
                }
                finally
                {
                    custom.PairingRequested -= OnPairingRequested;
                }

                if (pairResult.Status is not DevicePairingResultStatus.Paired and not DevicePairingResultStatus.AlreadyPaired)
                {
                    UpdateStatus(BluetoothSinkStatus.Error, $"Pareamento não concluído: {pairResult.Status}");
                    return false;
                }
            }

            onProgress?.Invoke("Aguardando perfil de áudio A2DP do Windows...");
            for (int attempt = 0; attempt < 16; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var matched = await FindMatchingDeviceAsync(macAddress, btDevice.Name, fallbackName);
                if (matched is not null)
                    return await ConnectAsync(matched);

                await Task.Delay(500, ct);
            }

            UpdateStatus(BluetoothSinkStatus.Error, "Pareado, mas perfil A2DP ainda não apareceu. Clique em ↻ e depois em Conectar BT.");
            return false;
        }
        catch (OperationCanceledException)
        {
            UpdateStatus(BluetoothSinkStatus.Disconnected, "Pareamento cancelado.");
            return false;
        }
        catch (Exception ex)
        {
            UpdateStatus(BluetoothSinkStatus.Error, $"Erro no pareamento Bluetooth: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> ConnectAsync(BluetoothAudioDevice device)
    {
        Disconnect();
        UpdateStatus(BluetoothSinkStatus.Connecting, $"Conectando áudio Bluetooth de {device.Name}...");

        try
        {
            var connection = AudioPlaybackConnection.TryCreateFromId(device.Id);
            if (connection is null)
            {
                UpdateStatus(BluetoothSinkStatus.Error, $"Não foi possível criar conexão A2DP para {device.Name}.");
                return false;
            }

            connection.StateChanged += OnConnectionStateChanged;
            _connection = connection;

            await connection.StartAsync();
            var openResult = await connection.OpenAsync();

            if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success)
            {
                ConnectedDeviceName = device.Name;
                UpdateStatus(BluetoothSinkStatus.Connected, $"Áudio Bluetooth ativo: {device.Name} (som só no PC)");
                return true;
            }

            var reason = openResult.Status switch
            {
                AudioPlaybackConnectionOpenResultStatus.DeniedBySystem => "Negado pelo sistema Windows.",
                AudioPlaybackConnectionOpenResultStatus.RequestTimedOut => "Tempo esgotado — confirme se o Bluetooth do celular está ligado.",
                AudioPlaybackConnectionOpenResultStatus.UnknownFailure => openResult.ExtendedError?.Message ?? "Falha desconhecida.",
                _ => openResult.Status.ToString(),
            };
            Disconnect();
            UpdateStatus(BluetoothSinkStatus.Error, $"Falha A2DP: {reason}");
            return false;
        }
        catch (Exception ex)
        {
            Disconnect();
            UpdateStatus(BluetoothSinkStatus.Error, $"Erro Bluetooth A2DP: {ex.Message}");
            return false;
        }
    }

    private void OnConnectionStateChanged(AudioPlaybackConnection sender, object args)
    {
        if (sender.State == AudioPlaybackConnectionState.Opened)
        {
            UpdateStatus(BluetoothSinkStatus.Connected, $"Áudio Bluetooth ativo: {ConnectedDeviceName ?? "Celular"} (som só no PC)");
        }
        else if (sender.State == AudioPlaybackConnectionState.Closed && Status == BluetoothSinkStatus.Connected)
        {
            ConnectedDeviceName = null;
            UpdateStatus(BluetoothSinkStatus.Disconnected, "Conexão Bluetooth A2DP encerrada.");
        }
    }

    public void Disconnect()
    {
        var conn = _connection;
        _connection = null;
        ConnectedDeviceName = null;

        if (conn is not null)
        {
            try
            {
                conn.StateChanged -= OnConnectionStateChanged;
                conn.Dispose();
            }
            catch { }
        }

        if (Status != BluetoothSinkStatus.Disconnected)
            UpdateStatus(BluetoothSinkStatus.Disconnected, "Áudio Bluetooth desconectado.");
    }

    public static void OpenWindowsBluetoothSettings()
    {
        Process.Start(new ProcessStartInfo("ms-settings:bluetooth")
        {
            UseShellExecute = true,
        });
    }

    private void UpdateStatus(BluetoothSinkStatus status, string message)
    {
        Status = status;
        StatusMessage = message;
        StatusChanged?.Invoke(status, message);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Disconnect();
    }
}
