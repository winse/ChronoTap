using System.Runtime.InteropServices;
using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;

namespace ChronoTap.Core.Native;

public sealed class Win32InputInjector : IInputInjector
{
    private static readonly int InputStructSize = Marshal.SizeOf<Win32Interop.INPUT>();
    private const int ErrorAccessDenied = 5;

    public InjectionResult SendMouseMove(int x, int y, VirtualScreenRect screen)
    {
        var moveInput = CreateAbsoluteMoveInput(x, y, screen);
        return Dispatch([moveInput]);
    }

    public InjectionResult SendMouseButton(MouseButtonKind button, bool isDown, int? x, int? y, VirtualScreenRect screen)
    {
        var (flag, mouseData) = button switch
        {
            MouseButtonKind.Left => (isDown ? Win32Interop.MOUSEEVENTF_LEFTDOWN : Win32Interop.MOUSEEVENTF_LEFTUP, 0u),
            MouseButtonKind.Right => (isDown ? Win32Interop.MOUSEEVENTF_RIGHTDOWN : Win32Interop.MOUSEEVENTF_RIGHTUP, 0u),
            MouseButtonKind.Middle => (isDown ? Win32Interop.MOUSEEVENTF_MIDDLEDOWN : Win32Interop.MOUSEEVENTF_MIDDLEUP, 0u),
            MouseButtonKind.XButton1 => (isDown ? Win32Interop.MOUSEEVENTF_XDOWN : Win32Interop.MOUSEEVENTF_XUP, Win32Interop.XBUTTON1),
            MouseButtonKind.XButton2 => (isDown ? Win32Interop.MOUSEEVENTF_XDOWN : Win32Interop.MOUSEEVENTF_XUP, Win32Interop.XBUTTON2),
            _ => (isDown ? Win32Interop.MOUSEEVENTF_LEFTDOWN : Win32Interop.MOUSEEVENTF_LEFTUP, 0u)
        };

        var buttonInput = new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_MOUSE,
            U = new Win32Interop.InputUnion
            {
                mi = new Win32Interop.MOUSEINPUT
                {
                    dwFlags = flag,
                    mouseData = mouseData
                }
            }
        };

        // Send Move + Button as separate sequential INPUT entries so target apps reliably process hover/drag.
        if (x.HasValue && y.HasValue && screen.IsValid)
        {
            var moveInput = CreateAbsoluteMoveInput(x.Value, y.Value, screen);
            return Dispatch([moveInput, buttonInput]);
        }

        return Dispatch([buttonInput]);
    }

    public InjectionResult SendMouseWheel(int delta, bool horizontal, int? x, int? y, VirtualScreenRect screen)
    {
        var wheelInput = new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_MOUSE,
            U = new Win32Interop.InputUnion
            {
                mi = new Win32Interop.MOUSEINPUT
                {
                    dwFlags = horizontal ? Win32Interop.MOUSEEVENTF_HWHEEL : Win32Interop.MOUSEEVENTF_WHEEL,
                    mouseData = unchecked((uint)delta)
                }
            }
        };

        if (x.HasValue && y.HasValue && screen.IsValid)
        {
            var moveInput = CreateAbsoluteMoveInput(x.Value, y.Value, screen);
            return Dispatch([moveInput, wheelInput]);
        }

        return Dispatch([wheelInput]);
    }

    public InjectionResult SendKey(ushort virtualKey, ushort scanCode, bool isExtended, bool isDown)
    {
        var effectiveScan = scanCode != 0
            ? scanCode
            : (ushort)Win32Interop.MapVirtualKeyW(virtualKey, Win32Interop.MAPVK_VK_TO_VSC);

        var flags = 0u;
        if (isExtended)
        {
            flags |= Win32Interop.KEYEVENTF_EXTENDEDKEY;
        }

        if (!isDown)
        {
            flags |= Win32Interop.KEYEVENTF_KEYUP;
        }

        var input = new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_KEYBOARD,
            U = new Win32Interop.InputUnion
            {
                ki = new Win32Interop.KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = effectiveScan,
                    dwFlags = flags
                }
            }
        };

        return Dispatch([input]);
    }

    public InjectionResult SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return InjectionResult.Ok;
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var inputs = new List<Win32Interop.INPUT>(normalized.Length * 2);

        foreach (var ch in normalized)
        {
            if (ch == '\n')
            {
                var enterScan = (ushort)Win32Interop.MapVirtualKeyW(Win32Interop.VK_RETURN, Win32Interop.MAPVK_VK_TO_VSC);
                inputs.Add(new Win32Interop.INPUT
                {
                    type = Win32Interop.INPUT_KEYBOARD,
                    U = new Win32Interop.InputUnion
                    {
                        ki = new Win32Interop.KEYBDINPUT
                        {
                            wVk = Win32Interop.VK_RETURN,
                            wScan = enterScan,
                            dwFlags = 0
                        }
                    }
                });
                inputs.Add(new Win32Interop.INPUT
                {
                    type = Win32Interop.INPUT_KEYBOARD,
                    U = new Win32Interop.InputUnion
                    {
                        ki = new Win32Interop.KEYBDINPUT
                        {
                            wVk = Win32Interop.VK_RETURN,
                            wScan = enterScan,
                            dwFlags = Win32Interop.KEYEVENTF_KEYUP
                        }
                    }
                });
                continue;
            }

            inputs.Add(new Win32Interop.INPUT
            {
                type = Win32Interop.INPUT_KEYBOARD,
                U = new Win32Interop.InputUnion
                {
                    ki = new Win32Interop.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = ch,
                        dwFlags = Win32Interop.KEYEVENTF_UNICODE
                    }
                }
            });
            inputs.Add(new Win32Interop.INPUT
            {
                type = Win32Interop.INPUT_KEYBOARD,
                U = new Win32Interop.InputUnion
                {
                    ki = new Win32Interop.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = ch,
                        dwFlags = Win32Interop.KEYEVENTF_UNICODE | Win32Interop.KEYEVENTF_KEYUP
                    }
                }
            });
        }

        return Dispatch(inputs.ToArray());
    }

    public bool TryGetCursorPosition(out int x, out int y)
    {
        if (Win32Interop.GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    private static Win32Interop.INPUT CreateAbsoluteMoveInput(int x, int y, VirtualScreenRect screen)
    {
        var (normX, normY) = CoordinateMapper.ToAbsoluteVirtualCoordinates(x, y, screen);
        return new Win32Interop.INPUT
        {
            type = Win32Interop.INPUT_MOUSE,
            U = new Win32Interop.InputUnion
            {
                mi = new Win32Interop.MOUSEINPUT
                {
                    dx = normX,
                    dy = normY,
                    dwFlags = Win32Interop.MOUSEEVENTF_MOVE | Win32Interop.MOUSEEVENTF_ABSOLUTE | Win32Interop.MOUSEEVENTF_VIRTUALDESK
                }
            }
        };
    }

    private static InjectionResult Dispatch(Win32Interop.INPUT[] inputs)
    {
        if (inputs.Length == 0)
        {
            return InjectionResult.Ok;
        }

        var sent = Win32Interop.SendInput((uint)inputs.Length, inputs, InputStructSize);
        if (sent == inputs.Length)
        {
            return InjectionResult.Ok;
        }

        var err = Marshal.GetLastWin32Error();
        // UIPI often yields sent == 0 with ERROR_ACCESS_DENIED (5) or error 0.
        var blockedByUipi = err is ErrorAccessDenied or 0;
        return new InjectionResult(false, blockedByUipi, err);
    }
}
