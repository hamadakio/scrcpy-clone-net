using System.Text;
using ScrcpyClient.Protocol;
using Xunit;

namespace ScrcpyClient.Tests;

public sealed class ControlMessageSerializerTests
{
    [Fact]
    public void SerializeInjectKeycode_MatchesReferenceVector()
    {
        var bytes = ControlMessageSerializer.SerializeInjectKeycode(
            AndroidKeyEventAction.Up,
            AndroidKeycode.Enter,
            repeat: 5,
            metaState: AndroidMetaState.ShiftOn | AndroidMetaState.ShiftLeftOn);

        byte[] expected =
        [
            0x00, // INJECT_KEYCODE
            0x01, // ACTION_UP
            0x00, 0x00, 0x00, 0x42, // AKEYCODE_ENTER
            0x00, 0x00, 0x00, 0x05, // repeat
            0x00, 0x00, 0x00, 0x41, // AMETA_SHIFT_ON | AMETA_SHIFT_LEFT_ON
        ];

        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void SerializeInjectText_MatchesReferenceVector()
    {
        var bytes = ControlMessageSerializer.SerializeInjectText("hello, world!");
        byte[] expected =
        [
            0x01, // INJECT_TEXT
            0x00, 0x00, 0x00, 0x0D, // length 13
            (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o', (byte)',', (byte)' ',
            (byte)'w', (byte)'o', (byte)'r', (byte)'l', (byte)'d', (byte)'!',
        ];

        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void SerializeInjectText_TruncatesAtMaxLengthWithoutSplittingUtf8()
    {
        // 149 ASCII chars + 2-byte 'é' (bytes 149..150) + more 'é' so boundary falls inside a multi-byte char
        var text = new string('a', 299) + "éé";
        var bytes = ControlMessageSerializer.SerializeInjectText(text);

        // Must stop cleanly at 299 instead of splitting 'é' (which starts at byte 299 and ends at 300)
        Assert.Equal(5 + 299, bytes.Length);
        var decoded = Encoding.UTF8.GetString(bytes, 5, 299);
        Assert.Equal(new string('a', 299), decoded);
    }

    [Fact]
    public void SerializeInjectTouchEvent_MatchesReferenceVector()
    {
        var bytes = ControlMessageSerializer.SerializeInjectTouchEvent(
            AndroidMotionEventAction.Down,
            0x1234567887654321UL,
            x: 100,
            y: 200,
            screenWidth: 1080,
            screenHeight: 1920,
            pressure: 1.0f,
            actionButton: AndroidMotionEventButtons.Primary,
            buttons: AndroidMotionEventButtons.Primary);

        byte[] expected =
        [
            0x02, // INJECT_TOUCH_EVENT
            0x00, // ACTION_DOWN
            0x12, 0x34, 0x56, 0x78, 0x87, 0x65, 0x43, 0x21, // pointer id
            0x00, 0x00, 0x00, 0x64, 0x00, 0x00, 0x00, 0xC8, // 100, 200
            0x04, 0x38, 0x07, 0x80, // 1080, 1920
            0xFF, 0xFF, // pressure 1.0f
            0x00, 0x00, 0x00, 0x01, // action button PRIMARY
            0x00, 0x00, 0x00, 0x01, // buttons PRIMARY
        ];

        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void SerializeInjectScrollEvent_MatchesReferenceVector()
    {
        var bytes = ControlMessageSerializer.SerializeInjectScrollEvent(
            x: 260,
            y: 1026,
            screenWidth: 1080,
            screenHeight: 1920,
            hScroll: 16.0f,
            vScroll: -16.0f,
            buttons: AndroidMotionEventButtons.Primary);

        byte[] expected =
        [
            0x03, // INJECT_SCROLL_EVENT
            0x00, 0x00, 0x01, 0x04, 0x00, 0x00, 0x04, 0x02, // 260, 1026
            0x04, 0x38, 0x07, 0x80, // 1080, 1920
            0x7F, 0xFF, // +16 -> +1.0 -> 0x7FFF
            0x80, 0x00, // -16 -> -1.0 -> -0x8000
            0x00, 0x00, 0x00, 0x01, // buttons PRIMARY
        ];

        Assert.Equal(expected, bytes);
    }

    [Fact]
    public void SerializeBackOrScreenOn_MatchesExpectedBytes()
    {
        Assert.Equal([0x04, 0x00], ControlMessageSerializer.SerializeBackOrScreenOn(AndroidKeyEventAction.Down));
        Assert.Equal([0x04, 0x01], ControlMessageSerializer.SerializeBackOrScreenOn(AndroidKeyEventAction.Up));
    }

    [Fact]
    public void SerializeSetClipboard_MatchesExpectedBytes()
    {
        var bytes = ControlMessageSerializer.SerializeSetClipboard(sequence: 42, paste: true, text: "olá");
        var textBytes = Encoding.UTF8.GetBytes("olá");

        Assert.Equal(14 + textBytes.Length, bytes.Length);
        Assert.Equal(0x09, bytes[0]);
        Assert.Equal(42, bytes[8]);
        Assert.Equal(1, bytes[9]);
        Assert.Equal(textBytes.Length, bytes[13]);
        Assert.Equal(textBytes, bytes[14..]);
    }

    [Fact]
    public void SerializeSetDisplayPower_AndSimpleMessages()
    {
        Assert.Equal([0x0A, 0x00], ControlMessageSerializer.SerializeSetDisplayPower(false));
        Assert.Equal([0x0A, 0x01], ControlMessageSerializer.SerializeSetDisplayPower(true));
        Assert.Equal([0x0B], ControlMessageSerializer.SerializeSimple(ControlMessageType.RotateDevice));
        Assert.Equal([0x05], ControlMessageSerializer.SerializeSimple(ControlMessageType.ExpandNotificationPanel));
        Assert.Equal([0x06], ControlMessageSerializer.SerializeSimple(ControlMessageType.ExpandSettingsPanel));
        Assert.Equal([0x07], ControlMessageSerializer.SerializeSimple(ControlMessageType.CollapsePanels));
    }
}
