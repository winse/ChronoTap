using ChronoTap.Core.Models;
using ChronoTap.Core.Native;

namespace ChronoTap.Tests;

public sealed class CoordinateMapperTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(0, 0, 2560, 1440)]
    [InlineData(0, 0, 3840, 2160)]
    [InlineData(-1920, 0, 3840, 1080)]
    [InlineData(-1080, -720, 3000, 1800)]
    public void ToAbsoluteVirtualCoordinates_AllEdgeAndInteriorPixels_RoundTripZeroPixelError(
        int left, int top, int width, int height)
    {
        var screen = new VirtualScreenRect(left, top, width, height);

        // Verify every single X pixel across the full virtual width
        for (var x = screen.Left; x <= screen.Right; x++)
        {
            var (nx, ny) = CoordinateMapper.ToAbsoluteVirtualCoordinates(x, screen.Top, screen);
            var floor = CoordinateMapper.FromAbsoluteVirtualCoordinatesFloor(nx, ny, screen);
            var round = CoordinateMapper.FromAbsoluteVirtualCoordinatesRound(nx, ny, screen);

            Assert.Equal(x, floor.X);
            Assert.Equal(x, round.X);
        }

        // Verify every single Y pixel across the full virtual height
        for (var y = screen.Top; y <= screen.Bottom; y++)
        {
            var (nx, ny) = CoordinateMapper.ToAbsoluteVirtualCoordinates(screen.Left, y, screen);
            var floor = CoordinateMapper.FromAbsoluteVirtualCoordinatesFloor(nx, ny, screen);
            var round = CoordinateMapper.FromAbsoluteVirtualCoordinatesRound(nx, ny, screen);

            Assert.Equal(y, floor.Y);
            Assert.Equal(y, round.Y);
        }
    }

    [Fact]
    public void MapCoordinate_ProportionalScale_MapsCornersAndCenterAccurately()
    {
        var recorded = new VirtualScreenRect(0, 0, 1920, 1080);
        var current = new VirtualScreenRect(0, 0, 3840, 2160);

        Assert.Equal((0, 0), CoordinateMapper.MapCoordinate(0, 0, recorded, current, CoordinateMode.ProportionalScale));
        Assert.Equal((3839, 2159), CoordinateMapper.MapCoordinate(1919, 1079, recorded, current, CoordinateMode.ProportionalScale));

        var center = CoordinateMapper.MapCoordinate(960, 540, recorded, current, CoordinateMode.ProportionalScale);
        Assert.InRange(center.X, 1919, 1921);
        Assert.InRange(center.Y, 1079, 1081);
    }

    [Fact]
    public void ApplyJitter_ClampsWithinVirtualScreenBounds()
    {
        var screen = new VirtualScreenRect(-1920, 0, 3840, 1080);
        var rng = new Random(42);

        for (var i = 0; i < 200; i++)
        {
            var (x, y) = CoordinateMapper.ApplyJitter(screen.Left, screen.Bottom, 15, screen, rng);
            Assert.InRange(x, screen.Left, screen.Right);
            Assert.InRange(y, screen.Top, screen.Bottom);
        }
    }
}
