using ChronoTap.Core.Models;

namespace ChronoTap.Core.Native;

public static class CoordinateMapper
{
    /// <summary>
    /// Converts physical virtual-screen coordinates into SendInput [0, 65535] normalized coordinates.
    /// Uses +32768 half-step center alignment so both floor(norm * W / 65536) and round(norm * (W - 1) / 65535)
    /// reconstruct the exact original pixel with 0 px error across the entire virtual screen.
    /// </summary>
    public static (int NormX, int NormY) ToAbsoluteVirtualCoordinates(int x, int y, VirtualScreenRect screen)
    {
        if (!screen.IsValid)
        {
            throw new ArgumentException("Virtual screen dimensions must be positive.", nameof(screen));
        }

        var clampedX = Math.Clamp(x, screen.Left, screen.Right);
        var clampedY = Math.Clamp(y, screen.Top, screen.Bottom);

        var normX = (int)Math.Clamp(((long)(clampedX - screen.Left) * 65536L + 32768L) / screen.Width, 0L, 65535L);
        var normY = (int)Math.Clamp(((long)(clampedY - screen.Top) * 65536L + 32768L) / screen.Height, 0L, 65535L);

        return (normX, normY);
    }

    public static (int X, int Y) FromAbsoluteVirtualCoordinatesFloor(int normX, int normY, VirtualScreenRect screen)
    {
        var x = screen.Left + (int)((long)Math.Clamp(normX, 0, 65535) * screen.Width / 65536L);
        var y = screen.Top + (int)((long)Math.Clamp(normY, 0, 65535) * screen.Height / 65536L);
        return (Math.Clamp(x, screen.Left, screen.Right), Math.Clamp(y, screen.Top, screen.Bottom));
    }

    public static (int X, int Y) FromAbsoluteVirtualCoordinatesRound(int normX, int normY, VirtualScreenRect screen)
    {
        var x = screen.Left + (int)Math.Round(Math.Clamp(normX, 0, 65535) * (screen.Width - 1) / 65535.0);
        var y = screen.Top + (int)Math.Round(Math.Clamp(normY, 0, 65535) * (screen.Height - 1) / 65535.0);
        return (Math.Clamp(x, screen.Left, screen.Right), Math.Clamp(y, screen.Top, screen.Bottom));
    }

    public static (int X, int Y) MapCoordinate(
        int recordedX,
        int recordedY,
        VirtualScreenRect recordedScreen,
        VirtualScreenRect currentScreen,
        CoordinateMode mode)
    {
        if (!currentScreen.IsValid)
        {
            return (recordedX, recordedY);
        }

        if (mode == CoordinateMode.AbsolutePixel || !recordedScreen.IsValid || recordedScreen == currentScreen)
        {
            return (
                Math.Clamp(recordedX, currentScreen.Left, currentScreen.Right),
                Math.Clamp(recordedY, currentScreen.Top, currentScreen.Bottom));
        }

        var ratioX = recordedScreen.Width <= 1
            ? 0.0
            : (double)(recordedX - recordedScreen.Left) / (recordedScreen.Width - 1);
        var ratioY = recordedScreen.Height <= 1
            ? 0.0
            : (double)(recordedY - recordedScreen.Top) / (recordedScreen.Height - 1);

        var mappedX = currentScreen.Left + (int)Math.Round(Math.Clamp(ratioX, 0.0, 1.0) * (currentScreen.Width - 1));
        var mappedY = currentScreen.Top + (int)Math.Round(Math.Clamp(ratioY, 0.0, 1.0) * (currentScreen.Height - 1));

        return (
            Math.Clamp(mappedX, currentScreen.Left, currentScreen.Right),
            Math.Clamp(mappedY, currentScreen.Top, currentScreen.Bottom));
    }

    public static (int X, int Y) ApplyJitter(int x, int y, int maxOffsetPx, VirtualScreenRect screen, Random random)
    {
        if (maxOffsetPx <= 0 || !screen.IsValid)
        {
            return (x, y);
        }

        var dx = random.Next(-maxOffsetPx, maxOffsetPx + 1);
        var dy = random.Next(-maxOffsetPx, maxOffsetPx + 1);

        return (
            Math.Clamp(x + dx, screen.Left, screen.Right),
            Math.Clamp(y + dy, screen.Top, screen.Bottom));
    }
}
