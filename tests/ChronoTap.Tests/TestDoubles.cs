using ChronoTap.Core.Abstractions;
using ChronoTap.Core.Models;

namespace ChronoTap.Tests;

internal sealed class FakeInputHookSource : IInputHookSource
{
    public bool IsRunning { get; private set; }
    public event Action<RawInputEvent>? InputReceived;

    public void Start(bool captureMouse, bool captureKeyboard) => IsRunning = true;
    public void Stop() => IsRunning = false;
    public void Emit(RawInputEvent evt) => InputReceived?.Invoke(evt);
    public void Dispose() => Stop();
}

internal sealed record InjectedAction(
    string Kind,
    int? X = null,
    int? Y = null,
    MouseButtonKind? Button = null,
    bool? IsDown = null,
    int? WheelDelta = null,
    ushort? VirtualKey = null,
    string? Text = null);

internal sealed class FakeInputInjector : IInputInjector
{
    private readonly Lock _gate = new();
    public List<InjectedAction> Actions { get; } = [];
    public bool SimulateUipiBlock { get; set; }
    public int CursorX { get; set; } = 500;
    public int CursorY { get; set; } = 500;

    public InjectionResult SendMouseMove(int x, int y, VirtualScreenRect screen)
    {
        lock (_gate)
        {
            CursorX = x;
            CursorY = y;
            Actions.Add(new InjectedAction("MouseMove", X: x, Y: y));
            return Result();
        }
    }

    public InjectionResult SendMouseButton(MouseButtonKind button, bool isDown, int? x, int? y, VirtualScreenRect screen)
    {
        lock (_gate)
        {
            if (x.HasValue && y.HasValue)
            {
                CursorX = x.Value;
                CursorY = y.Value;
            }

            Actions.Add(new InjectedAction("MouseButton", X: x, Y: y, Button: button, IsDown: isDown));
            return Result();
        }
    }

    public InjectionResult SendMouseWheel(int delta, bool horizontal, int? x, int? y, VirtualScreenRect screen)
    {
        lock (_gate)
        {
            Actions.Add(new InjectedAction(horizontal ? "MouseHWheel" : "MouseWheel", X: x, Y: y, WheelDelta: delta));
            return Result();
        }
    }

    public InjectionResult SendKey(ushort virtualKey, ushort scanCode, bool isExtended, bool isDown)
    {
        lock (_gate)
        {
            Actions.Add(new InjectedAction("Key", VirtualKey: virtualKey, IsDown: isDown));
            return Result();
        }
    }

    public InjectionResult SendUnicodeText(string text)
    {
        lock (_gate)
        {
            Actions.Add(new InjectedAction("Text", Text: text));
            return Result();
        }
    }

    public bool TryGetCursorPosition(out int x, out int y)
    {
        lock (_gate)
        {
            x = CursorX;
            y = CursorY;
            return true;
        }
    }

    private InjectionResult Result() =>
        SimulateUipiBlock ? new InjectionResult(false, true, 5) : InjectionResult.Ok;
}

internal sealed class FakeScreenMetricsProvider(VirtualScreenRect screen) : IScreenMetricsProvider
{
    public VirtualScreenRect Screen { get; set; } = screen;
    public VirtualScreenRect GetVirtualScreen() => Screen;
}

internal sealed class FakeSystemEnvironment : ISystemEnvironment
{
    public bool IsAdmin { get; set; }
    public bool IsLocked { get; set; }
    public int ActivePreventSleepCount { get; private set; }
    public int TotalPreventSleepAcquires { get; private set; }

    public bool IsRunningAsAdministrator() => IsAdmin;
    public bool IsInputDesktopLocked() => IsLocked;

    public IDisposable AcquirePreventSleepScope()
    {
        ActivePreventSleepCount++;
        TotalPreventSleepAcquires++;
        return new Lease(this);
    }

    private sealed class Lease(FakeSystemEnvironment owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                owner.ActivePreventSleepCount--;
            }
        }
    }
}

internal sealed class ControllableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public ControllableTimeProvider(DateTimeOffset initialLocal, TimeZoneInfo? timeZone = null)
    {
        LocalTimeZone = timeZone ?? TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");
        _utcNow = initialLocal.ToUniversalTime();
    }

    public override TimeZoneInfo LocalTimeZone { get; }
    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    public void SetLocal(DateTimeOffset local) => _utcNow = local.ToUniversalTime();
}
