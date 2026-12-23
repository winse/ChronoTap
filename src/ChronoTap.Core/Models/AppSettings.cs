namespace ChronoTap.Core.Models;

public sealed class HotkeyBinding
{
    public HotkeyModifiers Modifiers { get; set; }
    public ushort VirtualKey { get; set; }

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(HotkeyModifiers modifiers, ushort virtualKey)
    {
        Modifiers = modifiers;
        VirtualKey = virtualKey;
    }

    public HotkeyBinding Clone() => new(Modifiers, VirtualKey);

    public bool Matches(HotkeyModifiers modifiers, ushort virtualKey) =>
        Modifiers == modifiers && VirtualKey == virtualKey;
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    // Default hotkeys: F9 (0x78) Record, F10 (0x79) Replay/Pause, F8 (0x77) Emergency Stop
    // (Avoids bare F12 in RegisterHotKey per MSDN debugger reservation; LL Hook also supports F12/Esc)
    public HotkeyBinding RecordHotkey { get; set; } = new(HotkeyModifiers.None, 0x78);
    public HotkeyBinding ReplayPauseHotkey { get; set; } = new(HotkeyModifiers.None, 0x79);
    public HotkeyBinding EmergencyStopHotkey { get; set; } = new(HotkeyModifiers.None, 0x77);
    public bool AllowEscEmergencyStopDuringRun { get; set; } = false;
    public bool AllowF12EmergencyStopDuringRun { get; set; } = true;

    public RecordingMode DefaultRecordingMode { get; set; } = RecordingMode.FullTrajectory;
    public int MouseSampleIntervalMs { get; set; } = 16;
    public int MouseMinDistancePx { get; set; } = 2;
    public int RecordCountdownSeconds { get; set; } = 0;
    public bool MinimizeMainWindowOnRecord { get; set; } = false;
    public bool ShowFloatingOverlayHud { get; set; } = true;

    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowTrayNotifications { get; set; } = true;

    public ConflictPolicy ScheduleConflictPolicy { get; set; } = ConflictPolicy.Queue;
    public int MaxPendingScheduleQueue { get; set; } = 10;

    public ReplayOptions DefaultReplayOptions { get; set; } = new();

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        RecordHotkey = RecordHotkey.Clone(),
        ReplayPauseHotkey = ReplayPauseHotkey.Clone(),
        EmergencyStopHotkey = EmergencyStopHotkey.Clone(),
        AllowEscEmergencyStopDuringRun = AllowEscEmergencyStopDuringRun,
        AllowF12EmergencyStopDuringRun = AllowF12EmergencyStopDuringRun,
        DefaultRecordingMode = DefaultRecordingMode,
        MouseSampleIntervalMs = MouseSampleIntervalMs,
        MouseMinDistancePx = MouseMinDistancePx,
        RecordCountdownSeconds = RecordCountdownSeconds,
        MinimizeMainWindowOnRecord = MinimizeMainWindowOnRecord,
        ShowFloatingOverlayHud = ShowFloatingOverlayHud,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        ShowTrayNotifications = ShowTrayNotifications,
        ScheduleConflictPolicy = ScheduleConflictPolicy,
        MaxPendingScheduleQueue = MaxPendingScheduleQueue,
        DefaultReplayOptions = DefaultReplayOptions.Clone()
    };
}
