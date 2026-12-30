namespace ScrcpyClient.Protocol;

public enum AndroidKeyEventAction : byte
{
    Down = 0,
    Up = 1,
    Multiple = 2,
}

public enum AndroidMotionEventAction : byte
{
    Down = 0,
    Up = 1,
    Move = 2,
    Cancel = 3,
    Outside = 4,
    PointerDown = 5,
    PointerUp = 6,
    HoverMove = 7,
    Scroll = 8,
    HoverEnter = 9,
    HoverExit = 10,
    ButtonPress = 11,
    ButtonRelease = 12,
}

[Flags]
public enum AndroidMotionEventButtons : uint
{
    None = 0,
    Primary = 1 << 0,
    Secondary = 1 << 1,
    Tertiary = 1 << 2,
    Back = 1 << 3,
    Forward = 1 << 4,
    StylusPrimary = 1 << 5,
    StylusSecondary = 1 << 6,
}

[Flags]
public enum AndroidMetaState : uint
{
    None = 0,
    ShiftOn = 0x01,
    AltOn = 0x02,
    SymOn = 0x04,
    FunctionOn = 0x08,
    AltLeftOn = 0x10,
    AltRightOn = 0x20,
    ShiftLeftOn = 0x40,
    ShiftRightOn = 0x80,
    CtrlOn = 0x1000,
    CtrlLeftOn = 0x2000,
    CtrlRightOn = 0x4000,
    MetaOn = 0x10000,
    MetaLeftOn = 0x20000,
    MetaRightOn = 0x40000,
    CapsLockOn = 0x100000,
    NumLockOn = 0x200000,
    ScrollLockOn = 0x400000,
}

public enum AndroidKeycode : uint
{
    Unknown = 0,
    Home = 3,
    Back = 4,
    Call = 5,
    EndCall = 6,
    Num0 = 7,
    Num1 = 8,
    Num2 = 9,
    Num3 = 10,
    Num4 = 11,
    Num5 = 12,
    Num6 = 13,
    Num7 = 14,
    Num8 = 15,
    Num9 = 16,
    Star = 17,
    Pound = 18,
    DpadUp = 19,
    DpadDown = 20,
    DpadLeft = 21,
    DpadRight = 22,
    DpadCenter = 23,
    VolumeUp = 24,
    VolumeDown = 25,
    Power = 26,
    Camera = 27,
    Clear = 28,
    A = 29,
    B = 30,
    C = 31,
    D = 32,
    E = 33,
    F = 34,
    G = 35,
    H = 36,
    I = 37,
    J = 38,
    K = 39,
    L = 40,
    M = 41,
    N = 42,
    O = 43,
    P = 44,
    Q = 45,
    R = 46,
    S = 47,
    T = 48,
    U = 49,
    V = 50,
    W = 51,
    X = 52,
    Y = 53,
    Z = 54,
    Comma = 55,
    Period = 56,
    AltLeft = 57,
    AltRight = 58,
    ShiftLeft = 59,
    ShiftRight = 60,
    Tab = 61,
    Space = 62,
    Enter = 66,
    Del = 67,
    Grave = 68,
    Minus = 69,
    Equals = 70,
    LeftBracket = 71,
    RightBracket = 72,
    Backslash = 73,
    Semicolon = 74,
    Apostrophe = 75,
    Slash = 76,
    At = 77,
    Plus = 81,
    Menu = 82,
    Notification = 83,
    Search = 84,
    MediaPlayPause = 85,
    MediaStop = 86,
    MediaNext = 87,
    MediaPrevious = 88,
    PageUp = 92,
    PageDown = 93,
    Escape = 111,
    ForwardDel = 112,
    CtrlLeft = 113,
    CtrlRight = 114,
    CapsLock = 115,
    MoveHome = 122,
    MoveEnd = 123,
    Insert = 124,
    VolumeMute = 164,
    AppSwitch = 187,
    Sleep = 223,
    Wakeup = 224,
}

public enum ControlMessageType : byte
{
    InjectKeycode = 0,
    InjectText = 1,
    InjectTouchEvent = 2,
    InjectScrollEvent = 3,
    BackOrScreenOn = 4,
    ExpandNotificationPanel = 5,
    ExpandSettingsPanel = 6,
    CollapsePanels = 7,
    GetClipboard = 8,
    SetClipboard = 9,
    SetDisplayPower = 10,
    RotateDevice = 11,
    UhidCreate = 12,
    UhidInput = 13,
    UhidDestroy = 14,
    OpenHardKeyboardSettings = 15,
    StartApp = 16,
    ResetVideo = 17,
    CameraSetTorch = 18,
    CameraZoomIn = 19,
    CameraZoomOut = 20,
    ResizeDisplay = 21,
    ScanFile = 22,
}

public enum CopyKey : byte
{
    None = 0,
    Copy = 1,
    Cut = 2,
}

public enum DeviceMessageType : byte
{
    Clipboard = 0,
    AckClipboard = 1,
    UhidOutput = 2,
}

public static class PointerIds
{
    public const ulong Mouse = unchecked((ulong)-1L);
    public const ulong GenericFinger = unchecked((ulong)-2L);
    public const ulong VirtualFinger = unchecked((ulong)-3L);
}
