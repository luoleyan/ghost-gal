using GhostGal.Core.Geometry;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class CoordinateMapperAndLayoutTests
{
    [Theory]
    [InlineData(double.NaN, 0, 0.5, 0.5)]
    [InlineData(0, double.PositiveInfinity, 0.5, 0.5)]
    [InlineData(0, 0, double.NegativeInfinity, 0.5)]
    [InlineData(0.6, 0, 0.5, 0.5)]
    [InlineData(1.0, 0.0, 1e-7, 0.5)]
    [InlineData(0.0, 1.0, 0.5, 1e-7)]
    public void NormalizedRect_RejectsNonFiniteOrOutOfBounds(double x, double y, double w, double h)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NormalizedRect(x, y, w, h));
    }

    [Fact]
    public void MapOverlayToTargetClient_LetterboxAndPillarboxBars_ReturnNullNeverClamp()
    {
        // Vertical letterbox: 16:9 game in 800x600 stage (450px tall, 75px top/bottom bars).
        var stage = new PixelSize(800, 600);
        var game = new PixelSize(1920, 1080);
        Assert.Null(CoordinateMapper.MapOverlayToTargetClient(400, 20, stage, game, null));
        Assert.Null(CoordinateMapper.MapOverlayToTargetClient(400, 580, stage, game, null));

        // Horizontal pillarbox: 4:3 game in 1280x600 stage (800px wide, 240px left/right bars).
        var wideStage = new PixelSize(1280, 600);
        var classicGame = new PixelSize(800, 600);
        Assert.Null(CoordinateMapper.MapOverlayToTargetClient(100, 300, wideStage, classicGame, null));
        Assert.Null(CoordinateMapper.MapOverlayToTargetClient(1180, 300, wideStage, classicGame, null));
    }

    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void MapOverlayToTargetClient_MixedDpiAndCroppedStrip_MapsWithinOnePixel(double dpiScale)
    {
        var stage = new PixelSize((int)Math.Round(640 * dpiScale), (int)Math.Round(360 * dpiScale));
        var game = new PixelSize(1920, 1080);

        var pt = CoordinateMapper.MapOverlayToTargetClient(stage.Width * 0.25, stage.Height * 0.75, stage, game, null);
        Assert.NotNull(pt);
        Assert.InRange(Math.Abs(pt!.Value.X - 480), 0, 1);
        Assert.InRange(Math.Abs(pt.Value.Y - 810), 0, 1);

        var crop = new NormalizedRect(0.1, 0.72, 0.8, 0.25);
        var stripStage = new PixelSize((int)Math.Round(512 * dpiScale), (int)Math.Round(120 * dpiScale));
        var croppedPt = CoordinateMapper.MapOverlayToTargetClient(stripStage.Width * 0.5, stripStage.Height * 0.5, stripStage, new PixelSize(1280, 720), crop);
        Assert.NotNull(croppedPt);
        Assert.InRange(Math.Abs(croppedPt!.Value.X - 640), 0, 1);
        Assert.InRange(Math.Abs(croppedPt.Value.Y - 608), 0, 1);
    }

    [Fact]
    public void LayoutMath_ClampAndSnap_KeepsOverlayInsideWorkAreaAndSnapsNearEdges()
    {
        var workArea = new PixelRect(0, 0, 1920, 1040);

        // Off right/bottom edge gets clamped inside work area.
        var clamped = LayoutMath.ClampToWorkArea(new PixelRect(1800, 900, 2400, 1260), workArea);
        Assert.Equal(new PixelRect(1320, 680, 1920, 1040), clamped);

        // Within 16px snap threshold snaps cleanly to top-left corner.
        var snapped = LayoutMath.SnapToEdges(new PixelRect(10, 12, 650, 372), workArea, snapDistancePx: 16);
        Assert.Equal(new PixelRect(0, 0, 640, 360), snapped);

        // DIP -> physical pixel scaling at 100%, 125%, 150% DPI.
        Assert.Equal(36, LayoutMath.ScaleDipToPhysicalPx(36, 96));
        Assert.Equal(45, LayoutMath.ScaleDipToPhysicalPx(36, 120));
        Assert.Equal(54, LayoutMath.ScaleDipToPhysicalPx(36, 144));
    }

    [Fact]
    public void MapStageToWindowClient_AccountsForTitlebarAndBorders_ReturnsNullOnTitlebar()
    {
        // WGC captures 640x520 outer frame at screen (100,100)-(740,620);
        // client area starts 8px in from left and 40px below top (titlebar), size 624x472.
        var stage = new PixelSize(640, 520);
        var captured = new PixelSize(640, 520);
        var frameScreen = new PixelRect(100, 100, 740, 620);
        var clientScreen = new PixelRect(108, 140, 732, 612);

        // Clicking on the titlebar (y=15 inside stage) must return null (outside client rect).
        Assert.Null(CoordinateMapper.MapStageToWindowClient(320, 15, stage, captured, frameScreen, clientScreen, null));

        // Clicking at exact center of client area in frame coordinates: (8 + 312, 40 + 236) = (320, 276).
        var mapped = CoordinateMapper.MapStageToWindowClient(320, 276, stage, captured, frameScreen, clientScreen, null);
        Assert.NotNull(mapped);
        Assert.InRange(Math.Abs(mapped!.Value.X - 312), 0, 1);
        Assert.InRange(Math.Abs(mapped.Value.Y - 236), 0, 1);

        // DPI-unaware 150%-scaled game (e.g., Kirikiri 4K physical 3840x2160, logical client 2560x1440):
        // clicking center of stage must map to logical (1280, 720), NOT physical (1920, 1080).
        var physical4k = new PixelRect(0, 0, 3840, 2160);
        var logicalClient = new PixelSize(2560, 1440);
        var mappedUnaware = CoordinateMapper.MapStageToWindowClient(
            320, 180, new PixelSize(640, 360), new PixelSize(3840, 2160),
            physical4k, physical4k, null, logicalClient);
        Assert.NotNull(mappedUnaware);
        Assert.InRange(Math.Abs(mappedUnaware!.Value.X - 1280), 0, 1);
        Assert.InRange(Math.Abs(mappedUnaware.Value.Y - 720), 0, 1);
    }
}
