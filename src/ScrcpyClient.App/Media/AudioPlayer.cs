using NAudio.CoreAudioApi;
using NAudio.Wave;
using ScrcpyClient.Protocol;
using Sdcb.FFmpeg.Codecs;
using Sdcb.FFmpeg.Common;
using Sdcb.FFmpeg.Raw;
using Sdcb.FFmpeg.Utils;

namespace ScrcpyClient.Media;

public sealed unsafe class AudioPlayer : IDisposable
{
    public const int TargetSampleRate = 48000;
    public const int TargetChannels = 2;

    private readonly uint _codecId;
    private readonly bool _isRawPcm;
    private readonly CodecContext? _codecContext;
    private readonly Packet? _packet;
    private readonly Frame? _frame;
    private SwrContext* _swrCtx;
    private readonly BufferedWaveProvider _waveProvider;
    private readonly VolumeWaveProvider16 _volumeProvider;
    private WasapiOut _wasapiOut;
    private readonly object _sync = new();
    private byte[] _pcmBuffer = new byte[TargetSampleRate * 4];
    private int _lastSampleRate;
    private int _lastChannels;
    private AVSampleFormat _lastSampleFormat = AVSampleFormat.None;
    private bool _disposed;
    private float _volume = 1.0f;
    private bool _isMuted;

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0f, 1.0f);
            _volumeProvider.Volume = _isMuted ? 0.0f : _volume;
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            _isMuted = value;
            _volumeProvider.Volume = _isMuted ? 0.0f : _volume;
        }
    }

    public string CodecDisplayName => ScrcpyCodecIds.GetDisplayName(_codecId);

    public AudioPlayer(uint scrcpyCodecId, string? outputDeviceId = null)
    {
        _codecId = scrcpyCodecId;
        _isRawPcm = scrcpyCodecId == ScrcpyCodecIds.Raw;

        var waveFormat = new WaveFormat(TargetSampleRate, 16, TargetChannels);
        _waveProvider = new BufferedWaveProvider(waveFormat)
        {
            BufferDuration = TimeSpan.FromMilliseconds(250),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
        _volumeProvider = new VolumeWaveProvider16(_waveProvider) { Volume = 1.0f };

        _wasapiOut = CreateWasapiOut(outputDeviceId);
        _wasapiOut.Init(_volumeProvider);
        _wasapiOut.Play();

        if (!_isRawPcm)
        {
            var avCodecId = MapCodecId(scrcpyCodecId);
            var codec = Codec.FindDecoderById(avCodecId);

            AVChannelLayout stereoLayout;
            ffmpeg.av_channel_layout_default(&stereoLayout, TargetChannels);

            _codecContext = new CodecContext(codec)
            {
                ChLayout = stereoLayout,
                SampleRate = TargetSampleRate,
            };
            if (scrcpyCodecId == ScrcpyCodecIds.Flac)
                _codecContext.SampleFormat = AVSampleFormat.S16;

            _codecContext.Open(codec);
            _packet = new Packet();
            _frame = new Frame();
        }
    }

    private static WasapiOut CreateWasapiOut(string? outputDeviceId)
    {
        var mmDevice = AudioDeviceHelper.TryGetDevice(outputDeviceId);
        return mmDevice is not null
            ? new WasapiOut(mmDevice, AudioClientShareMode.Shared, useEventSync: true, latency: 25)
            : new WasapiOut(AudioClientShareMode.Shared, 25);
    }

    public void ChangeOutputDevice(string? outputDeviceId)
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            var oldOut = _wasapiOut;
            var newOut = CreateWasapiOut(outputDeviceId);
            newOut.Init(_volumeProvider);
            newOut.Play();
            _wasapiOut = newOut;

            try { oldOut.Stop(); } catch { }
            oldOut.Dispose();
        }
    }

    public static AVCodecID MapCodecId(uint scrcpyCodecId) => scrcpyCodecId switch
    {
        ScrcpyCodecIds.Opus => AVCodecID.Opus,
        ScrcpyCodecIds.Aac => AVCodecID.Aac,
        ScrcpyCodecIds.Flac => AVCodecID.Flac,
        _ => throw new NotSupportedException($"Codec de áudio não suportado: {ScrcpyCodecIds.GetDisplayName(scrcpyCodecId)}"),
    };

    public void FeedPacket(byte[] data, long pts, bool isConfig)
    {
        if (_disposed || data.Length == 0)
            return;

        lock (_sync)
        {
            if (_disposed)
                return;

            // Keep latency tight (~50-120ms): trim backlog if it builds up.
            if (_waveProvider.BufferedDuration > TimeSpan.FromMilliseconds(160))
            {
                _waveProvider.ClearBuffer();
            }

            if (_isRawPcm)
            {
                _waveProvider.AddSamples(data, 0, data.Length);
                return;
            }

            if (isConfig || _codecContext is null || _packet is null || _frame is null)
                return;

            fixed (byte* ptr = data)
            {
                _packet.Data = new DataPointer(ptr, data.Length);
                _packet.Pts = pts;
                _packet.Dts = pts;

                try
                {
                    _codecContext.SendPacket(_packet);
                }
                catch (FFmpegException)
                {
                    return;
                }

                while (true)
                {
                    var recvResult = _codecContext.ReceiveFrame(_frame);
                    if (recvResult != CodecResult.Success)
                        break;

                    EmitDecodedAudio(_frame);
                }
            }
        }
    }

    private void EmitDecodedAudio(Frame frame)
    {
        int sampleRate = frame.SampleRate > 0 ? frame.SampleRate : TargetSampleRate;
        int channels = frame.ChLayout.nb_channels > 0 ? frame.ChLayout.nb_channels : TargetChannels;
        var sampleFmt = (AVSampleFormat)frame.Format;

        if (_swrCtx is null || sampleRate != _lastSampleRate || channels != _lastChannels || sampleFmt != _lastSampleFormat)
        {
            if (_swrCtx is not null)
            {
                fixed (SwrContext** p = &_swrCtx)
                    ffmpeg.swr_free(p);
            }

            AVChannelLayout srcLayout = frame.ChLayout;
            AVChannelLayout dstLayout;
            ffmpeg.av_channel_layout_default(&dstLayout, TargetChannels);

            SwrContext* ctx = null;
            int ret = ffmpeg.swr_alloc_set_opts2(
                &ctx,
                &dstLayout, AVSampleFormat.S16, TargetSampleRate,
                &srcLayout, sampleFmt, sampleRate,
                0, null);
            if (ret < 0 || ctx is null)
                return;

            ret = ffmpeg.swr_init(ctx);
            if (ret < 0)
            {
                ffmpeg.swr_free(&ctx);
                return;
            }

            _swrCtx = ctx;
            _lastSampleRate = sampleRate;
            _lastChannels = channels;
            _lastSampleFormat = sampleFmt;
        }

        long delay = ffmpeg.swr_get_delay(_swrCtx, sampleRate);
        int maxOutSamples = (int)ffmpeg.av_rescale_rnd(delay + frame.NbSamples, TargetSampleRate, sampleRate, AVRounding.Up) + 64;
        int requiredBytes = maxOutSamples * TargetChannels * sizeof(short);
        if (_pcmBuffer.Length < requiredBytes)
            _pcmBuffer = new byte[requiredBytes];

        fixed (byte* outPtr = _pcmBuffer)
        {
            byte* dstPtr = outPtr;
            AVFrame* rawFrame = frame;
            int convertedSamples = ffmpeg.swr_convert(_swrCtx, &dstPtr, maxOutSamples, rawFrame->extended_data, frame.NbSamples);
            if (convertedSamples > 0)
            {
                int byteCount = convertedSamples * TargetChannels * sizeof(short);
                _waveProvider.AddSamples(_pcmBuffer, 0, byteCount);
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            try { _wasapiOut.Stop(); } catch { }
            _wasapiOut.Dispose();
            if (_swrCtx is not null)
            {
                fixed (SwrContext** p = &_swrCtx)
                    ffmpeg.swr_free(p);
            }
            _frame?.Dispose();
            _packet?.Dispose();
            _codecContext?.Dispose();
        }
    }
}
