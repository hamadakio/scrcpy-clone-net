using System.Runtime.InteropServices;
using ScrcpyClient.Protocol;
using Sdcb.FFmpeg.Codecs;
using Sdcb.FFmpeg.Common;
using Sdcb.FFmpeg.Raw;
using Sdcb.FFmpeg.Swscales;
using Sdcb.FFmpeg.Utils;

namespace ScrcpyClient.Media;

public sealed class VideoDecoder : IDisposable
{
    private readonly CodecContext _codecContext;
    private readonly Packet _packet;
    private readonly Frame _frame;
    private VideoFrameConverter? _converter;
    private Frame? _bgraFrame;
    private byte[] _bgraBuffer = [];
    private int _lastWidth;
    private int _lastHeight;
    private AVPixelFormat _lastFormat = AVPixelFormat.None;
    private readonly object _sync = new();
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>
    /// Raised on decoder thread when a frame has been converted to BGRA32.
    /// Parameters: (bgraBuffer, width, height, stride). Buffer is reused between calls.
    /// </summary>
    public event Action<byte[], int, int, int>? FrameReady;

    public VideoDecoder(uint scrcpyCodecId)
    {
        var avCodecId = MapCodecId(scrcpyCodecId);
        var codec = Codec.FindDecoderById(avCodecId);

        _codecContext = new CodecContext(codec)
        {
            Flags = AV_CODEC_FLAG.LowDelay,
            Flags2 = (int)AV_CODEC_FLAG2.Fast,
        };
        _codecContext.Open(codec);

        _packet = new Packet();
        _frame = new Frame();
    }

    public static AVCodecID MapCodecId(uint scrcpyCodecId) => scrcpyCodecId switch
    {
        ScrcpyCodecIds.H264 => AVCodecID.H264,
        ScrcpyCodecIds.H265 => AVCodecID.Hevc,
        ScrcpyCodecIds.Av1 => AVCodecID.Av1,
        ScrcpyCodecIds.Vp8 => AVCodecID.Vp8,
        ScrcpyCodecIds.Vp9 => AVCodecID.Vp9,
        _ => throw new NotSupportedException($"Codec de vídeo não suportado: {ScrcpyCodecIds.GetDisplayName(scrcpyCodecId)}"),
    };

    public void UpdateSessionSize(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public void DecodePacket(byte[] data, long pts, bool isConfig)
    {
        if (_disposed || data.Length == 0)
            return;

        lock (_sync)
        {
            if (_disposed)
                return;

            unsafe
            {
                fixed (byte* ptr = data)
                {
                    _packet.Data = new DataPointer(ptr, data.Length);
                    _packet.Pts = isConfig ? ffmpeg.AV_NOPTS_VALUE : pts;
                    _packet.Dts = _packet.Pts;

                    try
                    {
                        _codecContext.SendPacket(_packet);
                    }
                    catch (FFmpegException)
                    {
                        // Ignore incomplete/corrupt P-frame while waiting for next keyframe
                        return;
                    }

                    while (true)
                    {
                        var recvResult = _codecContext.ReceiveFrame(_frame);
                        if (recvResult != CodecResult.Success)
                            break;

                        ConvertAndEmit(_frame);
                    }
                }
            }
        }
    }

    private void ConvertAndEmit(Frame frame)
    {
        int w = frame.Width;
        int h = frame.Height;
        var fmt = (AVPixelFormat)frame.Format;
        if (w <= 0 || h <= 0)
            return;

        if (_converter is null || _bgraFrame is null || w != _lastWidth || h != _lastHeight || fmt != _lastFormat)
        {
            _converter?.Dispose();
            _bgraFrame?.Dispose();

            _converter = new VideoFrameConverter();
            _bgraFrame = new Frame
            {
                Width = w,
                Height = h,
                Format = (int)AVPixelFormat.Bgra,
            };
            _bgraFrame.EnsureBuffer();
            _lastWidth = w;
            _lastHeight = h;
            _lastFormat = fmt;
            Width = w;
            Height = h;
        }

        _converter.ConvertFrame(frame, _bgraFrame);

        int stride = w * 4;
        int requiredBytes = stride * h;
        if (_bgraBuffer.Length < requiredBytes)
            _bgraBuffer = new byte[requiredBytes];

        int srcLinesize = _bgraFrame.Linesize[0];
        IntPtr srcBase = _bgraFrame.Data[0];

        if (srcLinesize == stride)
        {
            Marshal.Copy(srcBase, _bgraBuffer, 0, requiredBytes);
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(srcBase + y * srcLinesize, _bgraBuffer, y * stride, stride);
            }
        }

        FrameReady?.Invoke(_bgraBuffer, w, h, stride);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            _converter?.Dispose();
            _bgraFrame?.Dispose();
            _frame.Dispose();
            _packet.Dispose();
            _codecContext.Dispose();
        }
    }
}
