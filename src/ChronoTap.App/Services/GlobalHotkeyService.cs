using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.App.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int RecordHotkeyId = 9001;
    private const int ReplayPauseHotkeyId = 9002;
    private const int EmergencyStopHotkeyId = 9003;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _disposed;

    public event Action? RecordHotkeyPressed;
    public event Action? ReplayPauseHotkeyPressed;
    public event Action? EmergencyStopHotkeyPressed;

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    public List<string> ApplySettings(AppSettings settings)
    {
        var warnings = new List<string>();
        if (_hwnd == IntPtr.Zero)
        {
            return warnings;
        }

        UnregisterAll();

        TryRegister(RecordHotkeyId, settings.RecordHotkey, "录制/停止", warnings);
        TryRegister(ReplayPauseHotkeyId, settings.ReplayPauseHotkey, "重放/暂停", warnings);
        TryRegister(EmergencyStopHotkeyId, settings.EmergencyStopHotkey, "紧急停止", warnings);

        return warnings;
    }

    private void TryRegister(int id, HotkeyBinding? binding, string label, List<string> warnings)
    {
        if (binding is null || binding.VirtualKey == 0)
        {
            return;
        }

        if (binding.VirtualKey == Win32Interop.VK_F12 && binding.Modifiers == HotkeyModifiers.None)
        {
            warnings.Add($"热键 [{label}] 使用裸 F12 可能被 Windows 调试器保留；运行期间急停仍由底层钩子接管。");
        }

        var mods = Win32Interop.MOD_NOREPEAT;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Alt)) mods |= Win32Interop.MOD_ALT;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Control)) mods |= Win32Interop.MOD_CONTROL;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Shift)) mods |= Win32Interop.MOD_SHIFT;
        if (binding.Modifiers.HasFlag(HotkeyModifiers.Win)) mods |= Win32Interop.MOD_WIN;

        if (!Win32Interop.RegisterHotKey(_hwnd, id, mods, binding.VirtualKey))
        {
            var err = Marshal.GetLastWin32Error();
            warnings.Add($"全局热键 [{label}: {KeyNameResolver.FormatHotkey(binding)}] 注册失败 (Win32={err})，可能与其他软件冲突。");
        }
    }

    private void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        Win32Interop.UnregisterHotKey(_hwnd, RecordHotkeyId);
        Win32Interop.UnregisterHotKey(_hwnd, ReplayPauseHotkeyId);
        Win32Interop.UnregisterHotKey(_hwnd, EmergencyStopHotkeyId);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            switch (id)
            {
                case RecordHotkeyId:
                    RecordHotkeyPressed?.Invoke();
                    handled = true;
                    break;
                case ReplayPauseHotkeyId:
                    ReplayPauseHotkeyPressed?.Invoke();
                    handled = true;
                    break;
                case EmergencyStopHotkeyId:
                    EmergencyStopHotkeyPressed?.Invoke();
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
