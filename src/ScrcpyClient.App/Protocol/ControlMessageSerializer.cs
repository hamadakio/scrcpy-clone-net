using System.Buffers.Binary;
using System.Text;

namespace ScrcpyClient.Protocol;

public static class ControlMessageSerializer
{
    public const int MaxMessageSize = 1 << 18; // 256 KiB
    public const int InjectTextMaxLength = 300;
    public const int ClipboardTextMaxLength = MaxMessageSize - 14;

    public static ushort FloatToU16Fp(float f)
    {
        f = Math.Clamp(f, 0.0f, 1.0f);
        uint u = (uint)(f * 65536.0f);
        if (u > 0xFFFF)
            u = 0xFFFF;
        return (ushort)u;
    }

    public static short FloatToI16Fp(float f)
    {
        f = Math.Clamp(f, -1.0f, 1.0f);
        int i = (int)(f * 32768.0f);
        if (i > 0x7FFF)
            i = 0x7FFF;
        else if (i < -0x8000)
            i = -0x8000;
        return (short)i;
    }

    /// <summary>
    /// Returns the number of leading UTF-8 bytes that fit within <paramref name="maxBytes"/>
    /// without splitting a multi-byte UTF-8 code point.
    /// </summary>
    public static int GetUtf8TruncationLength(ReadOnlySpan<byte> utf8, int maxBytes)
    {
        if (utf8.Length <= maxBytes)
            return utf8.Length;

        int len = maxBytes;
        // Back up past any UTF-8 continuation bytes (10xxxxxx)
        while (len > 0 && (utf8[len] & 0xC0) == 0x80)
        {
            len--;
        }
        return len;
    }

    public static byte[] SerializeInjectKeycode(
        AndroidKeyEventAction action,
        AndroidKeycode keycode,
        uint repeat = 0,
        AndroidMetaState metaState = AndroidMetaState.None)
    {
        var buf = new byte[14];
        buf[0] = (byte)ControlMessageType.InjectKeycode;
        buf[1] = (byte)action;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(2, 4), (uint)keycode);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(6, 4), repeat);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(10, 4), (uint)metaState);
        return buf;
    }

    public static byte[] SerializeInjectText(string text)
    {
        var raw = string.IsNullOrEmpty(text) ? [] : Encoding.UTF8.GetBytes(text);
        int len = GetUtf8TruncationLength(raw, InjectTextMaxLength);

        var buf = new byte[5 + len];
        buf[0] = (byte)ControlMessageType.InjectText;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(1, 4), (uint)len);
        raw.AsSpan(0, len).CopyTo(buf.AsSpan(5));
        return buf;
    }

    public static byte[] SerializeInjectTouchEvent(
        AndroidMotionEventAction action,
        ulong pointerId,
        int x,
        int y,
        ushort screenWidth,
        ushort screenHeight,
        float pressure,
        AndroidMotionEventButtons actionButton,
        AndroidMotionEventButtons buttons)
    {
        var buf = new byte[32];
        buf[0] = (byte)ControlMessageType.InjectTouchEvent;
        buf[1] = (byte)action;
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(2, 8), pointerId);
        WritePosition(buf.AsSpan(10, 12), x, y, screenWidth, screenHeight);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(22, 2), FloatToU16Fp(pressure));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(24, 4), (uint)actionButton);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(28, 4), (uint)buttons);
        return buf;
    }

    public static byte[] SerializeInjectScrollEvent(
        int x,
        int y,
        ushort screenWidth,
        ushort screenHeight,
        float hScroll,
        float vScroll,
        AndroidMotionEventButtons buttons = AndroidMotionEventButtons.None)
    {
        var buf = new byte[21];
        buf[0] = (byte)ControlMessageType.InjectScrollEvent;
        WritePosition(buf.AsSpan(1, 12), x, y, screenWidth, screenHeight);
        short hFp = FloatToI16Fp(Math.Clamp(hScroll / 16.0f, -1.0f, 1.0f));
        short vFp = FloatToI16Fp(Math.Clamp(vScroll / 16.0f, -1.0f, 1.0f));
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), hFp);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(15, 2), vFp);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(17, 4), (uint)buttons);
        return buf;
    }

    public static byte[] SerializeBackOrScreenOn(AndroidKeyEventAction action)
    {
        return [(byte)ControlMessageType.BackOrScreenOn, (byte)action];
    }

    public static byte[] SerializeGetClipboard(CopyKey copyKey = CopyKey.None)
    {
        return [(byte)ControlMessageType.GetClipboard, (byte)copyKey];
    }

    public static byte[] SerializeSetClipboard(ulong sequence, bool paste, string text)
    {
        var raw = string.IsNullOrEmpty(text) ? [] : Encoding.UTF8.GetBytes(text);
        int len = GetUtf8TruncationLength(raw, ClipboardTextMaxLength);

        var buf = new byte[14 + len];
        buf[0] = (byte)ControlMessageType.SetClipboard;
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(1, 8), sequence);
        buf[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(10, 4), (uint)len);
        raw.AsSpan(0, len).CopyTo(buf.AsSpan(14));
        return buf;
    }

    public static byte[] SerializeSetDisplayPower(bool on)
    {
        return [(byte)ControlMessageType.SetDisplayPower, on ? (byte)1 : (byte)0];
    }

    public static byte[] SerializeSimple(ControlMessageType type)
    {
        return type switch
        {
            ControlMessageType.ExpandNotificationPanel or
            ControlMessageType.ExpandSettingsPanel or
            ControlMessageType.CollapsePanels or
            ControlMessageType.RotateDevice or
            ControlMessageType.OpenHardKeyboardSettings or
            ControlMessageType.ResetVideo or
            ControlMessageType.CameraZoomIn or
            ControlMessageType.CameraZoomOut => [(byte)type],
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Control message type requires payload."),
        };
    }

    private static void WritePosition(Span<byte> dest, int x, int y, ushort screenWidth, ushort screenHeight)
    {
        BinaryPrimitives.WriteInt32BigEndian(dest[..4], x);
        BinaryPrimitives.WriteInt32BigEndian(dest.Slice(4, 4), y);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(8, 2), screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(10, 2), screenHeight);
    }
}
