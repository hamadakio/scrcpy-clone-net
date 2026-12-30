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
}
