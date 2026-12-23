namespace ChronoTap.Core.Abstractions;

public interface ISystemEnvironment
{
    bool IsRunningAsAdministrator();
    bool IsInputDesktopLocked();
    IDisposable AcquirePreventSleepScope();
}
