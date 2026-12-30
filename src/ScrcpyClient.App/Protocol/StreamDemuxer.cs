using System.Buffers.Binary;
using System.IO;

namespace ScrcpyClient.Protocol;

public static class ScrcpyCodecIds
{
    public const uint H264 = 0x68323634; // "h264"
    public const uint H265 = 0x68323635; // "h265"
    public const uint Av1 = 0x00617631;  // "av1"
    public const uint Vp8 = 0x00767038;  // "vp8"
    public const uint Vp9 = 0x00767039;  // "vp9"

    public const uint Opus = 0x6F707573; // "opus"
    public const uint Aac = 0x00616163;  // "aac"
    public const uint Flac = 0x666C6163; // "flac"
    public const uint Raw = 0x00726177;  // "raw"

    public static string GetDisplayName(uint codecId) => codecId switch
    {
        H264 => "H.264",
        H265 => "H.265 (HEVC)",
        Av1 => "AV1",
        Vp8 => "VP8",
        Vp9 => "VP9",
        Opus => "Opus",
        Aac => "AAC",
        Flac => "FLAC",
        Raw => "RAW PCM",
        _ => $"0x{codecId:x8}",
    };

    public static bool RequiresConfigPacketMerge(uint codecId) => codecId is H264 or H265;
}

public enum CodecIdStatus
{
    Ok,
    DisabledByDevice,
    ConfigError,
    Eof,
}

public readonly record struct CodecIdResult(CodecIdStatus Status, uint CodecId);

public enum PacketHeaderKind
{
    Session,
    Media,
}

public readonly record struct StreamHeader(
    PacketHeaderKind Kind,
    uint Width,
    uint Height,
    bool ClientResized,
    bool IsConfig,
    bool IsKeyFrame,
    long Pts,
    uint PacketSize);

public static class StreamDemuxer
{
    public const int HeaderSize = 12;
    public const uint MaxPacketSize = 64 * 1024 * 1024;
    private const ulong FlagConfig = 1UL << 62;
    private const ulong FlagKeyFrame = 1UL << 61;
    private const ulong PtsMask = FlagKeyFrame - 1;

    public static async Task<CodecIdResult> ReadCodecIdAsync(Stream stream, CancellationToken ct)
    {
        var buf = new byte[4];
        bool ok = await DeviceMessageReader.ReadExactAsync(stream, buf, ct).ConfigureAwait(false);
        if (!ok)
            return new CodecIdResult(CodecIdStatus.Eof, 0);

        uint codecId = BinaryPrimitives.ReadUInt32BigEndian(buf);
        return codecId switch
        {
            0 => new CodecIdResult(CodecIdStatus.DisabledByDevice, 0),
            1 => new CodecIdResult(CodecIdStatus.ConfigError, 1),
            _ => new CodecIdResult(CodecIdStatus.Ok, codecId),
        };
    }

    public static StreamHeader ParseHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize)
            throw new ArgumentException($"Header must be at least {HeaderSize} bytes.", nameof(header));

        if ((header[0] & 0x80) != 0)
        {
            bool clientResized = (header[3] & 1) != 0;
            uint width = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(4, 4));
            uint height = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(8, 4));
            return new StreamHeader(
                PacketHeaderKind.Session,
                Width: width,
                Height: height,
                ClientResized: clientResized,
                IsConfig: false,
                IsKeyFrame: false,
                Pts: 0,
                PacketSize: 0);
        }
        else
        {
            ulong ptsFlags = BinaryPrimitives.ReadUInt64BigEndian(header[..8]);
            bool isConfig = (ptsFlags & FlagConfig) != 0;
            bool isKeyFrame = (ptsFlags & FlagKeyFrame) != 0;
            long pts = isConfig ? -1 : (long)(ptsFlags & PtsMask);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(8, 4));
            return new StreamHeader(
                PacketHeaderKind.Media,
                Width: 0,
                Height: 0,
                ClientResized: false,
                IsConfig: isConfig,
                IsKeyFrame: isKeyFrame,
                Pts: pts,
                PacketSize: size);
        }
    }

    public static async Task<StreamHeader?> ReadHeaderAsync(Stream stream, byte[] headerBuffer, CancellationToken ct)
    {
        bool ok = await DeviceMessageReader.ReadExactAsync(stream, headerBuffer.AsMemory(0, HeaderSize), ct).ConfigureAwait(false);
        if (!ok)
            return null;
        return ParseHeader(headerBuffer.AsSpan(0, HeaderSize));
    }

    public static async Task<byte[]?> ReadPayloadAsync(Stream stream, uint size, CancellationToken ct)
    {
        if (size == 0 || size > MaxPacketSize)
            throw new InvalidDataException($"Tamanho de pacote inválido: {size} bytes.");

        var payload = new byte[size];
        bool ok = await DeviceMessageReader.ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
        return ok ? payload : null;
    }
}

/// <summary>
/// Mirrors app/src/packet_merger.c: caches the latest SPS/PPS config packet
/// and prepends it to every subsequent keyframe for H.264 / H.265 streams.
/// </summary>
public sealed class H26xPacketMerger
{
    private byte[]? _config;

    public byte[] Merge(bool isConfig, bool isKeyFrame, byte[] data)
    {
        if (isConfig)
        {
            _config = new byte[data.Length];
            Buffer.BlockCopy(data, 0, _config, 0, data.Length);
            return data;
        }

        if (_config is not null && isKeyFrame)
        {
            var merged = new byte[_config.Length + data.Length];
            Buffer.BlockCopy(_config, 0, merged, 0, _config.Length);
            Buffer.BlockCopy(data, 0, merged, _config.Length, data.Length);
            return merged;
        }

        return data;
    }

    public void Reset() => _config = null;
}
