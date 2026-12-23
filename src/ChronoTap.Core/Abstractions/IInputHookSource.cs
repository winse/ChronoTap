using ChronoTap.Core.Models;

namespace ChronoTap.Core.Abstractions;

public readonly record struct RawInputEvent(
    long TimestampTicks,
    MacroActionType Action,
    int X,
    int Y,
    MouseButtonKind? Button,
    int WheelDelta,
    ushort VirtualKey,
    ushort ScanCode,
    bool IsExtendedKey,
    bool IsInjected,
    bool TargetBelongsToCurrentProcess,
    HotkeyModifiers ActiveModifiers);

public interface IInputHookSource : IDisposable
{
    bool IsRunning { get; }
    event Action<RawInputEvent>? InputReceived;
    void Start(bool captureMouse, bool captureKeyboard);
    void Stop();
}
