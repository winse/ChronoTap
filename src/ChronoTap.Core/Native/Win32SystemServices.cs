using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;

namespace ChronoTap.Core.Native;

public sealed class Win32ScreenMetricsProvider : IScreenMetricsProvider
{
    public VirtualScreenRect GetVirtualScreen()
    {
        var left = Win32Interop.GetSystemMetrics(Win32Interop.SM_XVIRTUALSCREEN);
        var top = Win32Interop.GetSystemMetrics(Win32Interop.SM_YVIRTUALSCREEN);
        var width = Win32Interop.GetSystemMetrics(Win32Interop.SM_CXVIRTUALSCREEN);
        var height = Win32Interop.GetSystemMetrics(Win32Interop.SM_CYVIRTUALSCREEN);

        if (width <= 0 || height <= 0)
        {
            return new VirtualScreenRect(0, 0, 1920, 1080);
        }

        return new VirtualScreenRect(left, top, width, height);
    }
}

public sealed class Win32SystemEnvironment : ISystemEnvironment
{
    private readonly Lock _sleepGate = new();
    private int _preventSleepRefCount;

    public bool IsRunningAsAdministrator()
    {
        try
        {
            return Win32Interop.IsUserAnAdmin();
        }
        catch
        {
            return false;
        }
    }

    public bool IsInputDesktopLocked()
    {
        var desktop = Win32Interop.OpenInputDesktop(0, false, Win32Interop.DESKTOP_SWITCHDESKTOP);
        if (desktop == IntPtr.Zero)
        {
            return true;
        }

        Win32Interop.CloseDesktop(desktop);
        return false;
    }

    public IDisposable AcquirePreventSleepScope()
    {
        lock (_sleepGate)
        {
            _preventSleepRefCount++;
            if (_preventSleepRefCount == 1)
            {
                Win32Interop.SetThreadExecutionState(
                    Win32Interop.ES_CONTINUOUS | Win32Interop.ES_SYSTEM_REQUIRED | Win32Interop.ES_DISPLAY_REQUIRED);
            }
        }

        return new PreventSleepLease(this);
    }

    private void ReleasePreventSleep()
    {
        lock (_sleepGate)
        {
            if (_preventSleepRefCount <= 0)
            {
                return;
            }

            _preventSleepRefCount--;
            if (_preventSleepRefCount == 0)
            {
                Win32Interop.SetThreadExecutionState(Win32Interop.ES_CONTINUOUS);
            }
        }
    }

    private sealed class PreventSleepLease(Win32SystemEnvironment owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleasePreventSleep();
            }
        }
    }
}
