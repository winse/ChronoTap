namespace ChronoTap.Core.Models;

public sealed class MacroStep
{
    public int DelayMs { get; set; }
    public MacroActionType Action { get; set; }
    public int? X { get; set; }
    public int? Y { get; set; }
    public MouseButtonKind? Button { get; set; }
    public int? WheelDelta { get; set; }
    public ushort? VirtualKey { get; set; }
    public ushort? ScanCode { get; set; }
    public bool IsExtendedKey { get; set; }
    public string? Text { get; set; }
    public string? Note { get; set; }

    public MacroStep Clone() => new()
    {
        DelayMs = DelayMs,
        Action = Action,
        X = X,
        Y = Y,
        Button = Button,
        WheelDelta = WheelDelta,
        VirtualKey = VirtualKey,
        ScanCode = ScanCode,
        IsExtendedKey = IsExtendedKey,
        Text = Text,
        Note = Note
    };
}
