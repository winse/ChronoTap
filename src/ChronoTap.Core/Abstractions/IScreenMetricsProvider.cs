using ChronoTap.Core.Models;

namespace ChronoTap.Core.Abstractions;

public interface IScreenMetricsProvider
{
    VirtualScreenRect GetVirtualScreen();
}
