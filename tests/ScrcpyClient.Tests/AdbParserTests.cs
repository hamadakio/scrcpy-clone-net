using ScrcpyClient.Adb;
using ScrcpyClient.Media;
using Xunit;

namespace ScrcpyClient.Tests;

public sealed class AdbParserTests
{
    [Fact]
    public void ParseDevicesOutput_HandlesUsbTcpIpUnauthorizedAndOffline()
    {
        const string sample = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            ce0417148456d73502     device product:dream2ltexx model:SM_G955F device:dream2lte transport_id:1
            192.168.0.55:5555      device model:Pixel_8 transport_id:2
            ABCD1234               unauthorized
            EFGH5678               offline
            """;

        var devices = AdbParser.ParseDevicesOutput(sample);

        Assert.Equal(4, devices.Count);

        Assert.Equal("ce0417148456d73502", devices[0].Serial);
        Assert.True(devices[0].IsOnline);
        Assert.False(devices[0].IsTcpIp);
        Assert.Equal("SM G955F", devices[0].Model);
        Assert.Equal("dream2ltexx", devices[0].Product);

        Assert.Equal("192.168.0.55:5555", devices[1].Serial);
        Assert.True(devices[1].IsTcpIp);
        Assert.Equal("Pixel 8", devices[1].Model);

        Assert.Equal("unauthorized", devices[2].State);
        Assert.False(devices[2].IsOnline);

        Assert.Equal("offline", devices[3].State);
        Assert.False(devices[3].IsOnline);
    }

    [Fact]
    public void ParseBluetoothInfo_ExtractsMacAndNameFromDumpsys()
    {
        const string dumpsys = """
            Bluetooth Status
              enabled: true
              address: 98:39:8E:EE:AC:76
              name: Galaxy S8+
              time since enabled: 01:02:42.484
            AdapterProperties
              Name: Galaxy S8+
              Address: 98:39:8E:EE:AC:76
              sRemoteDeviceName: null
            """;

        var info = AdbParser.ParseBluetoothInfo(dumpsys, isEnabled: true);
        Assert.True(info.IsEnabled);
        Assert.Equal("98:39:8E:EE:AC:76", info.MacAddress);
        Assert.Equal("Galaxy S8+", info.Name);
    }

    [Theory]
    [InlineData("98:39:8E:EE:AC:76", true, 0x98398EEEAC76UL)]
    [InlineData("c0-16-93-9c-50-d7", true, 0xC016939C50D7UL)]
    [InlineData("invalid-mac", false, 0UL)]
    [InlineData("", false, 0UL)]
    public void TryParseMacToUInt64_ParsesValidAndRejectsInvalid(string input, bool expectedOk, ulong expectedValue)
    {
        bool ok = AdbParser.TryParseMacToUInt64(input, out ulong value);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(expectedValue, value);
    }

    [Theory]
    [InlineData(@"BTHENUM\DEV_C016939C50D7\8&137DB899&0&BLUETOOTHDEVICE_C016939C50D7", "c016939c50d7")]
    [InlineData(@"\\?\BTHENUM#{0000110a-0000-1000-8000-00805f9b34fb}_VID&0001038f_PID&1200#8&137db899&0&C016939C50D7_C00000000#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\SNK", "c016939c50d7")]
    [InlineData(@"Bluetooth#Bluetooth00:1a:7d:da:71:13-98:39:8e:ee:ac:76", "98398eeeac76")]
    [InlineData(@"unrelated_device_id", null)]
    public void ExtractMacHexFromDeviceId_HandlesWindowsFormats(string deviceId, string? expected)
    {
        Assert.Equal(expected, BluetoothA2dpSinkService.ExtractMacHexFromDeviceId(deviceId));
    }

    [Fact]
    public void ParseLsOutput_ParsesDirectoriesFilesSymlinksAndSpaces()
    {
        const string ls = """
            total 120
            drwxrwx--x 28 root sdcard_rw 4096 2026-12-23 08:21 .
            drwx--x--x  4 root sdcard_rw 4096 2021-01-22 16:05 ..
            drwxrwx--x  2 root sdcard_rw 4096 2026-12-30 14:56 .UMobile
            -rw-rw----  1 root sdcard_rw   39 2021-03-29 22:37 .a.dat
            drwxrwx--x  5 root sdcard_rw 4096 2025-08-28 14:11 Download
            -rw-rw----  1 root sdcard_rw 2048 2026-01-10 11:22 meu arquivo de teste.pdf
            lrwxrwxrwx  1 root root        21 1969-12-31 21:00 sdcard -> /storage/self/primary
            """;

        var entries = AdbParser.ParseLsOutput(ls, "/sdcard/");

        Assert.Equal(5, entries.Count);
        // Directories first, case-insensitive
        Assert.True(entries[0].IsDirectory);
        Assert.Equal(".UMobile", entries[0].Name);
        Assert.True(entries[0].IsHidden);
        Assert.Equal("/sdcard/.UMobile", entries[0].FullPath);

        Assert.Equal("Download", entries[1].Name);
        Assert.True(entries[1].IsDirectory);
        Assert.Equal("/sdcard/Download", entries[1].FullPath);

        Assert.Equal("sdcard", entries[2].Name);
        Assert.True(entries[2].IsDirectory);
        Assert.Equal("/sdcard/sdcard", entries[2].FullPath);

        Assert.Equal(".a.dat", entries[3].Name);
        Assert.False(entries[3].IsDirectory);
        Assert.True(entries[3].IsHidden);
        Assert.Equal(39, entries[3].SizeBytes);

        Assert.Equal("meu arquivo de teste.pdf", entries[4].Name);
        Assert.False(entries[4].IsDirectory);
        Assert.Equal(2048, entries[4].SizeBytes);
        Assert.Equal("/sdcard/meu arquivo de teste.pdf", entries[4].FullPath);
    }

    [Theory]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(5242880, "5 MB")]
    public void AdbRemoteEntry_FormatsSizesCleanly(long bytes, string expected)
    {
        var entry = new AdbRemoteEntry("file.bin", "/sdcard/file.bin", false, bytes, "2026-01-01 12:00");
        Assert.Equal(expected, entry.FormattedSize);
        Assert.Equal("Pasta", new AdbRemoteEntry("dir", "/sdcard/dir", true, 0, "2026-01-01 12:00").FormattedSize);
    }

    [Theory]
    [InlineData("immersive.navigation=*", true)]
    [InlineData("immersive.navigation=*,-com.sec.android.app.launcher", true)]
    [InlineData("immersive.full=*", true)]
    [InlineData("immersive.status=*", false)]
    [InlineData("null", false)]
    [InlineData("", false)]
    public void IsImmersiveNavHidden_DetectsImmersiveStates(string policy, bool expected)
    {
        Assert.Equal(expected, AdbParser.IsImmersiveNavHidden(policy));
    }
}
