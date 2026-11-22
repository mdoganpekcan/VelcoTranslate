using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class ClientOriginCropTests
{
    [Fact]
    public void MapScreenRoiToClient_UsesClientOrigin_AccountingForTitleBarAndNegativeMonitor()
    {
        // Window rect (-1280, 100), client origin (-1272, 131) => 8px border + 31px title bar offset.
        // Screen ROI (-1200, 500, 400, 100), client size (1264, 720).
        // relX = -1200 - (-1272) = 72 ; relY = 500 - 131 = 369.
        // Expected client ROI: (72, 369, 400, 100) — NOT (80, 400).
        SubtitleRegion result = ScreenCaptureService.MapScreenRoiToClient(
            new SubtitleRegion(-1200, 500, 400, 100),
            clientOriginX: -1272,
            clientOriginY: 131,
            clientWidth: 1264,
            clientHeight: 720);

        Assert.Equal(72, result.X);
        Assert.Equal(369, result.Y);
        Assert.Equal(400, result.Width);
        Assert.Equal(100, result.Height);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void MapScreenRoiToClient_ClampsPartiallyOutOfBoundsRoi()
    {
        // ROI starts inside client area but extends beyond right/bottom edges.
        SubtitleRegion result = ScreenCaptureService.MapScreenRoiToClient(
            new SubtitleRegion(1200, 700, 200, 200),
            clientOriginX: 0,
            clientOriginY: 0,
            clientWidth: 1264,
            clientHeight: 720);

        Assert.Equal(1200, result.X);
        Assert.Equal(700, result.Y);
        Assert.Equal(64, result.Width);   // clamped to 1264 - 1200
        Assert.Equal(20, result.Height);  // clamped to 720 - 700
        Assert.True(result.IsValid);
    }

    [Fact]
    public void MapScreenRoiToClient_ReturnsInvalidWhenOutsideClient()
    {
        // ROI fully above the client area.
        SubtitleRegion result = ScreenCaptureService.MapScreenRoiToClient(
            new SubtitleRegion(100, -200, 300, 100),
            clientOriginX: 0,
            clientOriginY: 0,
            clientWidth: 1264,
            clientHeight: 720);

        Assert.False(result.IsValid);
        Assert.True(result.Width <= 0 || result.Height <= 0);
    }
}
