using System.Windows.Input;
using ScrcpyClient.Protocol;

namespace ScrcpyClient.Input;

public static class KeyboardMapper
{
    public static AndroidMetaState ToMetaState(ModifierKeys modifiers)
    {
        var meta = AndroidMetaState.None;
        if ((modifiers & ModifierKeys.Shift) != 0)
            meta |= AndroidMetaState.ShiftOn | AndroidMetaState.ShiftLeftOn;
        if ((modifiers & ModifierKeys.Control) != 0)
            meta |= AndroidMetaState.CtrlOn | AndroidMetaState.CtrlLeftOn;
        if ((modifiers & ModifierKeys.Alt) != 0)
            meta |= AndroidMetaState.AltOn | AndroidMetaState.AltLeftOn;
        if ((modifiers & ModifierKeys.Windows) != 0)
            meta |= AndroidMetaState.MetaOn | AndroidMetaState.MetaLeftOn;
        return meta;
    }

    /// <summary>
    /// Maps non-character / navigation / shortcut WPF keys to Android keycodes.
    /// Printable characters (including Portuguese accents) are forwarded via TextInput.
    /// </summary>
    public static bool TryMapControlKey(Key key, ModifierKeys modifiers, out AndroidKeycode androidKey)
    {
        if ((modifiers & ModifierKeys.Control) != 0 && key >= Key.A && key <= Key.Z)
        {
            androidKey = AndroidKeycode.A + (uint)(key - Key.A);
            return true;
        }

        androidKey = key switch
        {
            Key.Back => AndroidKeycode.Del,
            Key.Delete => AndroidKeycode.ForwardDel,
            Key.Enter or Key.Return => AndroidKeycode.Enter,
            Key.Tab => AndroidKeycode.Tab,
            Key.Escape => AndroidKeycode.Escape,
            Key.Left => AndroidKeycode.DpadLeft,
            Key.Right => AndroidKeycode.DpadRight,
            Key.Up => AndroidKeycode.DpadUp,
            Key.Down => AndroidKeycode.DpadDown,
            Key.Home => AndroidKeycode.MoveHome,
            Key.End => AndroidKeycode.MoveEnd,
            Key.PageUp => AndroidKeycode.PageUp,
            Key.PageDown => AndroidKeycode.PageDown,
            Key.Insert => AndroidKeycode.Insert,
            Key.VolumeUp => AndroidKeycode.VolumeUp,
            Key.VolumeDown => AndroidKeycode.VolumeDown,
            Key.VolumeMute => AndroidKeycode.VolumeMute,
            Key.MediaPlayPause => AndroidKeycode.MediaPlayPause,
            Key.MediaNextTrack => AndroidKeycode.MediaNext,
            Key.MediaPreviousTrack => AndroidKeycode.MediaPrevious,
            Key.MediaStop => AndroidKeycode.MediaStop,
            _ => AndroidKeycode.Unknown,
        };

        return androidKey != AndroidKeycode.Unknown;
    }
}
