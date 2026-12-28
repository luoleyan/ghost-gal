using GhostGal.SpikeCommon.Geometry;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class CoordinateMapperTests
{
    [Fact]
    public void FullFrame_AspectFit_MapsCenterAndCornersWithinOnePixel()
    {
        // 1920x1080 target inside 640x480 stage -> vertically letterboxed: active Y in [60, 420), H = 360.
        var center = CoordinateMapper.MapOverlayToTargetClient(320, 240, new PixelSize(640, 480), new PixelSize(1920, 1080), null);
        Assert.Equal(new PixelPoint(960, 540), center);

        var topLeft = CoordinateMapper.MapOverlayToTargetClient(0, 60, new PixelSize(640, 480), new PixelSize(1920, 1080), null);
        Assert.Equal(new PixelPoint(0, 0), topLeft);

        var bottomRight = CoordinateMapper.MapOverlayToTargetClient(639.9, 419.9, new PixelSize(640, 480), new PixelSize(1920, 1080), null);
        Assert.NotNull(bottomRight);
        Assert.InRange(bottomRight.Value.X, 1918, 1919);
        Assert.InRange(bottomRight.Value.Y, 1078, 1079);
    }

    [Fact]
    public void ClickInVerticalLetterboxBar_ReturnsNull_NeverClampsToEdge()
    {
        var topBar = CoordinateMapper.MapOverlayToTargetClient(320, 10, new PixelSize(640, 480), new PixelSize(1920, 1080), null);
        var bottomBar = CoordinateMapper.MapOverlayToTargetClient(320, 470, new PixelSize(640, 480), new PixelSize(1920, 1080), null);

        Assert.Null(topBar);
        Assert.Null(bottomBar);
    }

    [Fact]
    public void ClickInHorizontalPillarboxBar_ReturnsNull_NeverClampsToEdge()
    {
        // 4:3 target (800x600) inside 16:9 stage (640x360) -> active W = 480, X in [80, 560).
        var leftBar = CoordinateMapper.MapOverlayToTargetClient(20, 180, new PixelSize(640, 360), new PixelSize(800, 600), null);
        var rightBar = CoordinateMapper.MapOverlayToTargetClient(600, 180, new PixelSize(640, 360), new PixelSize(800, 600), null);

        Assert.Null(leftBar);
        Assert.Null(rightBar);
    }

    [Fact]
    public void CroppedDialogueStrip_MapsInteriorPointBackToOriginalClientSpace()
    {
        // Crop X:[192..1728], Y:[810..1080] (1536x270) rendered into exact-aspect stage 768x135.
        var crop = new NormalizedRect(0.1, 0.75, 0.8, 0.25);
        var pt = CoordinateMapper.MapOverlayToTargetClient(384, 67.5, new PixelSize(768, 135), new PixelSize(1920, 1080), crop);

        Assert.NotNull(pt);
        Assert.InRange(pt.Value.X, 959, 961);
        Assert.InRange(pt.Value.Y, 944, 946);
    }

    [Fact]
    public void CroppedDialogueStrip_OutsideActiveQuad_ReturnsNull()
    {
        // Wide crop inside taller stage produces top/bottom letterbox bars.
        var crop = new NormalizedRect(0.1, 0.75, 0.8, 0.25);
        var outside = CoordinateMapper.MapOverlayToTargetClient(384, 5, new PixelSize(768, 400), new PixelSize(1920, 1080), crop);

        Assert.Null(outside);
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.50)]
    public void MixedDpiPhysicalStage_MapsQuarterPointWithinOnePixel(double dpiScale)
    {
        // Target 1280x720 physical client; overlay logical 640x360 scaled by dpiScale into physical stage.
        int stageW = (int)Math.Round(640 * dpiScale);
        int stageH = (int)Math.Round(360 * dpiScale);
        double clickX = stageW * 0.25;
        double clickY = stageH * 0.75;

        var pt = CoordinateMapper.MapOverlayToTargetClient(clickX, clickY, new PixelSize(stageW, stageH), new PixelSize(1280, 720), null);

        Assert.NotNull(pt);
        Assert.InRange(pt.Value.X, 319, 321);
        Assert.InRange(pt.Value.Y, 539, 541);
    }
}
