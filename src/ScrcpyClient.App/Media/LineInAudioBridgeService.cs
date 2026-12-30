using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ScrcpyClient.Media;

/// <summary>
/// Real-time low-latency passthrough from a Windows Line-In / P2 Aux / Microphone capture
/// endpoint to a selected PC playback device. Ideal for zero-latency PC-only audio on any
/// Android version (including Android 9 phones with a 3.5mm jack such as Galaxy S8+).
/// </summary>
public sealed class LineInAudioBridgeService : IDisposable
{
    private readonly object _sync = new();
    private WasapiCapture? _capture;
    private WasapiOut? _output;
    private BufferedWaveProvider? _buffer;
    private VolumeSampleProvider? _volumeProvider;
    private string? _activeCaptureId;
    private string? _activeOutputId;
    private float _volume = 1.0f;
    private bool _isMuted;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public string? ActiveInputName { get; private set; }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0f, 1.0f);
            if (_volumeProvider is not null)
                _volumeProvider.Volume = _isMuted ? 0.0f : _volume;
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            _isMuted = value;
            if (_volumeProvider is not null)
                _volumeProvider.Volume = _isMuted ? 0.0f : _volume;
        }
    }

    public event Action<bool, string>? StatusChanged;

    public void Start(string captureDeviceId, string? outputDeviceId)
    {
        lock (_sync)
        {
            StopInternal(raiseEvent: false);

            var captureDevice = AudioDeviceHelper.TryGetDevice(captureDeviceId)
                ?? throw new InvalidOperationException("Dispositivo de entrada (Line-In / P2) não encontrado.");

            var capture = new WasapiCapture(captureDevice);
            var buffer = new BufferedWaveProvider(capture.WaveFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(160),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };

            var sampleProvider = new VolumeSampleProvider(buffer.ToSampleProvider())
            {
                Volume = _isMuted ? 0.0f : _volume,
            };

            var outputDevice = AudioDeviceHelper.TryGetDevice(outputDeviceId);
            var output = outputDevice is not null
                ? new WasapiOut(outputDevice, AudioClientShareMode.Shared, useEventSync: true, latency: 20)
                : new WasapiOut(AudioClientShareMode.Shared, 20);

            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded > 0)
                {
                    if (buffer.BufferedDuration > TimeSpan.FromMilliseconds(100))
                        buffer.ClearBuffer();
                    buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                }
            };

            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception is not null && IsRunning)
                {
                    Stop();
                    StatusChanged?.Invoke(false, $"Monitoramento P2 interrompido: {e.Exception.Message}");
                }
            };

            output.Init(sampleProvider);
            output.Play();
            capture.StartRecording();

            _capture = capture;
            _output = output;
            _buffer = buffer;
            _volumeProvider = sampleProvider;
            _activeCaptureId = captureDeviceId;
            _activeOutputId = outputDeviceId;
            ActiveInputName = captureDevice.FriendlyName;
            IsRunning = true;

            StatusChanged?.Invoke(true, $"Cabo P2 / Line-In ativo: {ActiveInputName}");
        }
    }

    public void ChangeOutputDevice(string? outputDeviceId)
    {
        string? captureId;
        lock (_sync)
        {
            if (!IsRunning || string.IsNullOrWhiteSpace(_activeCaptureId))
                return;
            if (string.Equals(_activeOutputId, outputDeviceId, StringComparison.Ordinal))
                return;
            captureId = _activeCaptureId;
        }

        Start(captureId, outputDeviceId);
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopInternal(raiseEvent: true);
        }
    }

    private void StopInternal(bool raiseEvent)
    {
        bool wasRunning = IsRunning;
        IsRunning = false;
        ActiveInputName = null;
        _activeCaptureId = null;

        try { _capture?.StopRecording(); } catch { }
        try { _capture?.Dispose(); } catch { }
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }

        _capture = null;
        _output = null;
        _buffer = null;
        _volumeProvider = null;

        if (raiseEvent && wasRunning)
            StatusChanged?.Invoke(false, "Monitoramento P2 / Line-In parado.");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            StopInternal(raiseEvent: false);
        }
    }
}
