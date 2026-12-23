using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;

namespace ChronoTap.Core.Native;

/// <summary>
/// Hosts WH_MOUSE_LL and WH_KEYBOARD_LL on a dedicated high-priority STA thread with its own Win32 message pump
/// so UI dialogs or WPF rendering pauses never cause Windows LowLevelHooksTimeout detachment.
/// </summary>
public sealed class Win32HookThread : IInputHookSource
{
    private readonly Lock _lifecycleGate = new();
    private readonly uint _currentProcessId = (uint)Environment.ProcessId;

    // Strong references prevent GC collection of native callback delegates.
    private readonly Win32Interop.LowLevelHookProc _mouseProc;
    private readonly Win32Interop.LowLevelHookProc _keyboardProc;

    private Thread? _pumpThread;
    private uint _pumpThreadId;
    private IntPtr _mouseHookHandle;
    private IntPtr _keyboardHookHandle;
    private volatile bool _isRunning;
    private bool _disposed;

    public bool IsRunning => _isRunning;
    public event Action<RawInputEvent>? InputReceived;

    public Win32HookThread()
    {
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public void Start(bool captureMouse, bool captureKeyboard)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleGate)
        {
            if (_isRunning)
            {
                return;
            }

            if (!captureMouse && !captureKeyboard)
            {
                return;
            }

            Exception? startupError = null;
            using var readySignal = new ManualResetEventSlim(false);

            _pumpThread = new Thread(() => RunMessagePump(captureMouse, captureKeyboard, readySignal, ex => startupError = ex))
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "ChronoTap-Win32HookPump"
            };
            _pumpThread.SetApartmentState(ApartmentState.STA);
            _pumpThread.Start();

            readySignal.Wait(TimeSpan.FromSeconds(5));
            if (startupError is not null)
            {
                throw startupError;
            }
        }
    }

    public void Stop()
    {
        Thread? threadToJoin;
        uint threadId;

        lock (_lifecycleGate)
        {
            if (!_isRunning && _pumpThread is null)
            {
                return;
            }

            threadToJoin = _pumpThread;
            threadId = _pumpThreadId;
            _pumpThread = null;
            _pumpThreadId = 0;
        }

        if (threadId != 0)
        {
            Win32Interop.PostThreadMessageW(threadId, Win32Interop.WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
        }

        if (threadToJoin is not null && threadToJoin != Thread.CurrentThread)
        {
            threadToJoin.Join(TimeSpan.FromSeconds(2));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void RunMessagePump(
        bool captureMouse,
        bool captureKeyboard,
        ManualResetEventSlim readySignal,
        Action<Exception> onError)
    {
        _pumpThreadId = Win32Interop.GetCurrentThreadId();
        var moduleHandle = Win32Interop.GetModuleHandleW(null);

        try
        {
            if (captureMouse)
            {
                _mouseHookHandle = Win32Interop.SetWindowsHookExW(
                    Win32Interop.WH_MOUSE_LL,
                    _mouseProc,
                    moduleHandle,
                    0);
                if (_mouseHookHandle == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装全局鼠标钩子 (WH_MOUSE_LL)。");
                }
            }

            if (captureKeyboard)
            {
                _keyboardHookHandle = Win32Interop.SetWindowsHookExW(
                    Win32Interop.WH_KEYBOARD_LL,
                    _keyboardProc,
                    moduleHandle,
                    0);
                if (_keyboardHookHandle == IntPtr.Zero)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法安装全局键盘钩子 (WH_KEYBOARD_LL)。");
                }
            }

            _isRunning = true;
            readySignal.Set();

            while (Win32Interop.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                Win32Interop.TranslateMessage(ref msg);
                Win32Interop.DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            onError(ex);
            readySignal.Set();
        }
        finally
        {
            _isRunning = false;

            if (_mouseHookHandle != IntPtr.Zero)
            {
                Win32Interop.UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }

            if (_keyboardHookHandle != IntPtr.Zero)
            {
                Win32Interop.UnhookWindowsHookEx(_keyboardHookHandle);
                _keyboardHookHandle = IntPtr.Zero;
            }
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var msg = unchecked((int)wParam);
                var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
                var isInjected = (info.flags & Win32Interop.LLMHF_INJECTED) != 0;

                if (TryTranslateMouse(msg, info, out var action, out var button, out var wheelDelta))
                {
                    var belongsToSelf = action != MacroActionType.MouseMove && IsPointInCurrentProcess(info.pt);
                    var evt = new RawInputEvent(
                        Stopwatch.GetTimestamp(),
                        action,
                        info.pt.X,
                        info.pt.Y,
                        button,
                        wheelDelta,
                        0,
                        0,
                        false,
                        isInjected,
                        belongsToSelf,
                        HotkeyModifiers.None);

                    InputReceived?.Invoke(evt);
                }
            }
            catch
            {
                // Never let managed exceptions escape across Win32 hook boundary
            }
        }

        return Win32Interop.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var msg = unchecked((int)wParam);
                var isDown = msg is Win32Interop.WM_KEYDOWN or Win32Interop.WM_SYSKEYDOWN;
                var isUp = msg is Win32Interop.WM_KEYUP or Win32Interop.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
                    var vk = unchecked((ushort)info.vkCode);
                    var scan = unchecked((ushort)info.scanCode);
                    var isExtended = (info.flags & Win32Interop.LLKHF_EXTENDED) != 0;
                    var isInjected = (info.flags & Win32Interop.LLKHF_INJECTED) != 0;
                    var modifiers = QueryActiveModifiers(vk);

                    var evt = new RawInputEvent(
                        Stopwatch.GetTimestamp(),
                        isDown ? MacroActionType.KeyDown : MacroActionType.KeyUp,
                        0,
                        0,
                        null,
                        0,
                        vk,
                        scan,
                        isExtended,
                        isInjected,
                        false,
                        modifiers);

                    InputReceived?.Invoke(evt);
                }
            }
            catch
            {
                // Never let managed exceptions escape across Win32 hook boundary
            }
        }

        return Win32Interop.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private static bool TryTranslateMouse(
        int msg,
        in Win32Interop.MSLLHOOKSTRUCT info,
        out MacroActionType action,
        out MouseButtonKind? button,
        out int wheelDelta)
    {
        button = null;
        wheelDelta = 0;

        switch (msg)
        {
            case Win32Interop.WM_MOUSEMOVE:
                action = MacroActionType.MouseMove;
                return true;
            case Win32Interop.WM_LBUTTONDOWN:
                action = MacroActionType.MouseDown;
                button = MouseButtonKind.Left;
                return true;
            case Win32Interop.WM_LBUTTONUP:
                action = MacroActionType.MouseUp;
                button = MouseButtonKind.Left;
                return true;
            case Win32Interop.WM_RBUTTONDOWN:
                action = MacroActionType.MouseDown;
                button = MouseButtonKind.Right;
                return true;
            case Win32Interop.WM_RBUTTONUP:
                action = MacroActionType.MouseUp;
                button = MouseButtonKind.Right;
                return true;
            case Win32Interop.WM_MBUTTONDOWN:
                action = MacroActionType.MouseDown;
                button = MouseButtonKind.Middle;
                return true;
            case Win32Interop.WM_MBUTTONUP:
                action = MacroActionType.MouseUp;
                button = MouseButtonKind.Middle;
                return true;
            case Win32Interop.WM_XBUTTONDOWN:
                action = MacroActionType.MouseDown;
                button = Win32Interop.GetUnsignedHighWord(info.mouseData) == Win32Interop.XBUTTON2
                    ? MouseButtonKind.XButton2
                    : MouseButtonKind.XButton1;
                return true;
            case Win32Interop.WM_XBUTTONUP:
                action = MacroActionType.MouseUp;
                button = Win32Interop.GetUnsignedHighWord(info.mouseData) == Win32Interop.XBUTTON2
                    ? MouseButtonKind.XButton2
                    : MouseButtonKind.XButton1;
                return true;
            case Win32Interop.WM_MOUSEWHEEL:
                action = MacroActionType.MouseWheel;
                wheelDelta = Win32Interop.GetSignedHighWord(info.mouseData);
                return wheelDelta != 0;
            case Win32Interop.WM_MOUSEHWHEEL:
                action = MacroActionType.MouseHWheel;
                wheelDelta = Win32Interop.GetSignedHighWord(info.mouseData);
                return wheelDelta != 0;
            default:
                action = default;
                return false;
        }
    }

    private bool IsPointInCurrentProcess(Win32Interop.POINT pt)
    {
        var hwnd = Win32Interop.WindowFromPoint(pt);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        _ = Win32Interop.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == _currentProcessId;
    }

    private static HotkeyModifiers QueryActiveModifiers(ushort currentVk)
    {
        var mods = HotkeyModifiers.None;
        if (currentVk is not (0x11 or 0xA2 or 0xA3) && (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0)
        {
            mods |= HotkeyModifiers.Control;
        }

        if (currentVk is not (0x12 or 0xA4 or 0xA5) && (Win32Interop.GetAsyncKeyState(Win32Interop.VK_MENU) & 0x8000) != 0)
        {
            mods |= HotkeyModifiers.Alt;
        }

        if (currentVk is not (0x10 or 0xA0 or 0xA1) && (Win32Interop.GetAsyncKeyState(Win32Interop.VK_SHIFT) & 0x8000) != 0)
        {
            mods |= HotkeyModifiers.Shift;
        }

        if (currentVk is not (0x5B or 0x5C) &&
            (((Win32Interop.GetAsyncKeyState(Win32Interop.VK_LWIN) & 0x8000) != 0) ||
             ((Win32Interop.GetAsyncKeyState(Win32Interop.VK_RWIN) & 0x8000) != 0)))
        {
            mods |= HotkeyModifiers.Win;
        }

        return mods;
    }
}
