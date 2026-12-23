namespace ChronoTap.Core.Models;

public enum MacroActionType
{
    MouseMove,
    MouseDown,
    MouseUp,
    MouseWheel,
    MouseHWheel,
    KeyDown,
    KeyUp,
    Wait,
    TextInput
}

public enum MouseButtonKind
{
    Left,
    Right,
    Middle,
    XButton1,
    XButton2
}

public enum RecordingMode
{
    FullTrajectory,
    ClicksAndKeysOnly
}

public enum CoordinateMode
{
    AbsolutePixel,
    ProportionalScale
}

public enum ScheduleTriggerType
{
    OneTime,
    Countdown,
    Daily,
    Weekly,
    Interval
}

public enum ConflictPolicy
{
    Queue,
    Skip,
    Preempt
}

public enum MisfirePolicy
{
    SkipAndAdvance,
    FireIfWithinGraceWindow
}

public enum AutomationState
{
    Idle,
    CountdownToRecord,
    Recording,
    Replaying,
    Paused,
    Stopping
}

public enum ExecutionSource
{
    Manual,
    Hotkey,
    Schedule
}

public enum ExecutionOutcome
{
    Completed,
    CancelledByUser,
    CancelledByFailSafe,
    Preempted,
    SkippedBusy,
    SkippedLockedDesktop,
    Failed
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

public readonly record struct VirtualScreenRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width - 1;
    public int Bottom => Top + Height - 1;
    public bool IsValid => Width > 0 && Height > 0;
}
