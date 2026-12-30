using ScrcpyClient.Input;
using Xunit;

namespace ScrcpyClient.Tests;

public sealed class CoordinateMapperTests
{
    [Fact]
    public void TryMapToDevice_0Degrees_MapsCenterAndCorners()
    {
        Assert.True(CoordinateMapper.TryMapToDevice(0, 0, 500, 1000, 1000, 2000, 0, out int x0, out int y0));
        Assert.Equal(0, x0);
        Assert.Equal(0, y0);

        Assert.True(CoordinateMapper.TryMapToDevice(250, 500, 500, 1000, 1000, 2000, 0, out int cx, out int cy));
        Assert.InRange(cx, 498, 501);
        Assert.InRange(cy, 998, 1001);

        Assert.True(CoordinateMapper.TryMapToDevice(500, 1000, 500, 1000, 1000, 2000, 0, out int x1, out int y1));
        Assert.Equal(999, x1);
        Assert.Equal(1999, y1);
    }

    [Fact]
    public void TryMapToDevice_ReturnsFalseInLetterboxBars()
    {
        // Video 1000x2000 (1:2) inside wide 1000x1000 container -> rendered width 500 centered (offsetX=250)
        Assert.False(CoordinateMapper.TryMapToDevice(100, 500, 1000, 1000, 1000, 2000, 0, out _, out _));
        Assert.False(CoordinateMapper.TryMapToDevice(900, 500, 1000, 1000, 1000, 2000, 0, out _, out _));
        Assert.True(CoordinateMapper.TryMapToDevice(250, 500, 1000, 1000, 1000, 2000, 0, out int x, out int y));
        Assert.Equal(0, x);
        Assert.InRange(y, 998, 1001);
    }

    [Fact]
    public void TryMapToDevice_90DegreesClockwise_MapsTopLeftCorrectly()
    {
        // Video 100x200 rotated 90° CW -> displayed as 200x100
        // Visual top-left (u=0, v=0) corresponds to raw bottom-left (ru=0, rv=1)
        Assert.True(CoordinateMapper.TryMapToDevice(0, 0, 200, 100, 100, 200, 90, out int x, out int y));
        Assert.Equal(0, x);
        Assert.Equal(199, y);
    }

    [Fact]
    public void TryMapToDevice_180Degrees_InvertsBothAxes()
    {
        Assert.True(CoordinateMapper.TryMapToDevice(0, 0, 100, 200, 100, 200, 180, out int x, out int y));
        Assert.Equal(99, x);
        Assert.Equal(199, y);
    }

    [Fact]
    public void TryMapToDevice_270DegreesClockwise_MapsTopLeftCorrectly()
    {
        // Video 100x200 rotated 270° CW -> displayed as 200x100
        // Visual top-left (u=0, v=0) corresponds to raw top-right (ru=1, rv=0)
        Assert.True(CoordinateMapper.TryMapToDevice(0, 0, 200, 100, 100, 200, 270, out int x, out int y));
        Assert.Equal(99, x);
        Assert.Equal(0, y);
    }
}
