using System.Buffers.Binary;
using System.IO;
using ScrcpyClient.Protocol;
using Xunit;

namespace ScrcpyClient.Tests;

public sealed class StreamDemuxerTests
{
    [Theory]
    [InlineData(ScrcpyCodecIds.H264, CodecIdStatus.Ok, ScrcpyCodecIds.H264)]
    [InlineData(ScrcpyCodecIds.Opus, CodecIdStatus.Ok, ScrcpyCodecIds.Opus)]
    [InlineData(0u, CodecIdStatus.DisabledByDevice, 0u)]
    [InlineData(1u, CodecIdStatus.ConfigError, 1u)]
    public async Task ReadCodecIdAsync_HandlesAllStatuses(uint wireValue, CodecIdStatus expectedStatus, uint expectedCodec)
    {
        var buf = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, wireValue);
        using var ms = new MemoryStream(buf);

        var res = await StreamDemuxer.ReadCodecIdAsync(ms, CancellationToken.None);
        Assert.Equal(expectedStatus, res.Status);
        Assert.Equal(expectedCodec, res.CodecId);
    }

    [Fact]
    public void ParseHeader_SessionPacket_ExtractsDimensionsAndClientResizedFlag()
    {
        var header = new byte[12];
        header[0] = 0x80; // session packet MSB flag
        header[3] = 0x01; // client_resized = true
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), 1080);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 2220);

        var parsed = StreamDemuxer.ParseHeader(header);
        Assert.Equal(PacketHeaderKind.Session, parsed.Kind);
        Assert.Equal(1080u, parsed.Width);
        Assert.Equal(2220u, parsed.Height);
        Assert.True(parsed.ClientResized);
    }

    [Fact]
    public void ParseHeader_MediaPacket_ExtractsFlagsPtsAndSize()
    {
        var header = new byte[12];
        ulong pts = 123456789UL;
        ulong ptsFlags = (1UL << 61) | pts; // keyframe flag
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(0, 8), ptsFlags);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 4096);

        var parsed = StreamDemuxer.ParseHeader(header);
        Assert.Equal(PacketHeaderKind.Media, parsed.Kind);
        Assert.False(parsed.IsConfig);
        Assert.True(parsed.IsKeyFrame);
        Assert.Equal((long)pts, parsed.Pts);
        Assert.Equal(4096u, parsed.PacketSize);
    }

    [Fact]
    public void ParseHeader_ConfigPacket_SetsNegativePtsAndConfigFlag()
    {
        var header = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(0, 8), 1UL << 62);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8, 4), 32);

        var parsed = StreamDemuxer.ParseHeader(header);
        Assert.Equal(PacketHeaderKind.Media, parsed.Kind);
        Assert.True(parsed.IsConfig);
        Assert.False(parsed.IsKeyFrame);
        Assert.Equal(-1, parsed.Pts);
        Assert.Equal(32u, parsed.PacketSize);
    }

    [Fact]
    public void H26xPacketMerger_PrependsLatestConfigOnlyToKeyFrames()
    {
        var merger = new H26xPacketMerger();
        byte[] spsPps = [0, 0, 0, 1, 0x67, 0x42];
        byte[] keyFrame = [0, 0, 0, 1, 0x65, 0x88];
        byte[] pFrame = [0, 0, 0, 1, 0x41, 0x9A];

        Assert.Equal(spsPps, merger.Merge(isConfig: true, isKeyFrame: false, spsPps));
        Assert.Equal([.. spsPps, .. keyFrame], merger.Merge(isConfig: false, isKeyFrame: true, keyFrame));
        Assert.Equal(pFrame, merger.Merge(isConfig: false, isKeyFrame: false, pFrame));
    }
}
