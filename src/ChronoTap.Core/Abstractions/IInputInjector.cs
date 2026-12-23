using ChronoTap.Core.Models;

namespace ChronoTap.Core.Abstractions;

public readonly record struct InjectionResult(bool Succeeded, bool BlockedByUipi, int Win32Error)
{
    public static InjectionResult Ok => new(true, false, 0);
}

public interface IInputInjector
{
    InjectionResult SendMouseMove(int x, int y, VirtualScreenRect screen);
    InjectionResult SendMouseButton(MouseButtonKind button, bool isDown, int? x, int? y, VirtualScreenRect screen);
    InjectionResult SendMouseWheel(int delta, bool horizontal, int? x, int? y, VirtualScreenRect screen);
    InjectionResult SendKey(ushort virtualKey, ushort scanCode, bool isExtended, bool isDown);
    InjectionResult SendUnicodeText(string text);
    bool TryGetCursorPosition(out int x, out int y);
}
