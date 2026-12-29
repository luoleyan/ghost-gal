using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class M2ErgonomicsAndCropMathTests
{
    [Fact]
    public void AllThreeHotkeyPresets_HaveZeroInternalConflicts_AndFormatCleanly()
    {
        foreach (var kind in new[] { HotkeyPresetKind.DefaultSafe, HotkeyPresetKind.Numpad, HotkeyPresetKind.FunctionKeys })
        {
            var preset = HotkeyPresets.GetPreset(kind);
            Assert.Equal(Enum.GetValues<HotkeyAction>().Length, preset.Count);
            Assert.Empty(HotkeyConflictDetector.FindDuplicates(preset));
        }

        // DefaultSafe preserves M1 core chords verbatim.
        var defaultSafe = HotkeyPresets.GetPreset(HotkeyPresetKind.DefaultSafe).ToDictionary(b => b.Action);
        Assert.Equal(0x42u, defaultSafe[HotkeyAction.BossKey].VirtualKey);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, defaultSafe[HotkeyAction.BossKey].NormalizedModifiers);
        Assert.Equal(0x4Cu, defaultSafe[HotkeyAction.ToggleClickThrough].VirtualKey);
        Assert.Equal(0x52u, defaultSafe[HotkeyAction.EmergencyRestore].VirtualKey);
        Assert.Equal(
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift,
            defaultSafe[HotkeyAction.EmergencyRestore].NormalizedModifiers);

        Assert.Equal("Ctrl + Alt + B", HotkeyFormatter.Format(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x42));
        Assert.Equal("Alt + Num1", HotkeyFormatter.Format(HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, 0x61));
        Assert.Equal("Alt + F12", HotkeyFormatter.Format(HotkeyModifiers.Alt, 0x7B));
        Assert.Equal("Unbound", HotkeyFormatter.Format(HotkeyModifiers.None, 0));
    }

    [Fact]
    public void ComputeNextCornerRect_CyclesClockwiseAroundAllFourCornersWithMargin()
    {
        var workArea = new PixelRect(0, 0, 1920, 1040);
        var size = new PixelSize(640, 360);

        var tl = LayoutMath.ComputeCornerRect(OverlayCorner.TopLeft, size, workArea, marginPx: 12);
        Assert.Equal(new PixelRect(12, 12, 652, 372), tl);

        var tr = LayoutMath.ComputeNextCornerRect(tl, workArea, marginPx: 12);
        Assert.Equal(new PixelRect(1920 - 12 - 640, 12, 1920 - 12, 372), tr);

        var br = LayoutMath.ComputeNextCornerRect(tr, workArea, marginPx: 12);
        Assert.Equal(new PixelRect(1920 - 12 - 640, 1040 - 12 - 360, 1920 - 12, 1040 - 12), br);

        var bl = LayoutMath.ComputeNextCornerRect(br, workArea, marginPx: 12);
        Assert.Equal(new PixelRect(12, 1040 - 12 - 360, 652, 1040 - 12), bl);

        var backToTl = LayoutMath.ComputeNextCornerRect(bl, workArea, marginPx: 12);
        Assert.Equal(tl, backToTl);
    }

    [Fact]
    public void MoveBetweenWorkAreas_AndStaleMonitorClamp_KeepOverlayVisible()
    {
        var primary4k = new PixelRect(0, 0, 3840, 2100);
        var secondary1080 = new PixelRect(3840, 0, 5760, 1040);

        // Centered window on 4K moves proportionally onto secondary 1080p monitor.
        var centered4k = new PixelRect(1600, 870, 2240, 1230); // 640x360
        var moved = LayoutMath.MoveBetweenWorkAreas(centered4k, primary4k, secondary1080);
        Assert.Equal(640, moved.Width);
        Assert.Equal(360, moved.Height);
        Assert.True(moved.Left >= secondary1080.Left && moved.Right <= secondary1080.Right);
        Assert.True(moved.Top >= secondary1080.Top && moved.Bottom <= secondary1080.Bottom);

        // Oversized window clamps to target work area without overflowing.
        var hugeWindow = new PixelRect(0, 0, 2400, 1400);
        var clampedMoved = LayoutMath.MoveBetweenWorkAreas(hugeWindow, primary4k, secondary1080);
        Assert.Equal(secondary1080, clampedMoved);

        // Restoring stale off-monitor saved bounds onto primary 1080p clamps cleanly into visible area.
        var primary1080 = new PixelRect(0, 0, 1920, 1040);
        var stale = new PixelRect(4200, 100, 4840, 520);
        var restored = LayoutMath.ClampToWorkArea(stale, primary1080);
        Assert.True(restored.Left >= primary1080.Left && restored.Right <= primary1080.Right);
        Assert.True(restored.Top >= primary1080.Top && restored.Bottom <= primary1080.Bottom);
        Assert.Equal(640, restored.Width);
        Assert.Equal(420, restored.Height);
    }

    [Fact]
    public void StepAlpha_ClampsBetween15PercentAnd100Percent()
    {
        byte down1 = LayoutMath.StepAlpha(235, -10);
        Assert.InRange(down1, (byte)208, (byte)211);

        byte alpha = 235;
        for (int i = 0; i < 20; i++)
        {
            alpha = LayoutMath.StepAlpha(alpha, -10);
        }
        Assert.Equal((byte)38, alpha);

        for (int i = 0; i < 20; i++)
        {
            alpha = LayoutMath.StepAlpha(alpha, +10);
        }
        Assert.Equal((byte)255, alpha);
    }

    [Fact]
    public void MapStageSelectionToNormalizedCrop_InvertsLetterboxedStageAndRejectsTinyOrBarOnlyDrags()
    {
        // 16:9 game (1920x1080) inside 800x600 stage -> content occupies Y=[75..525] (450px tall), top/bottom bars 75px each.
        var stage = new PixelSize(800, 600);
        var game = new PixelSize(1920, 1080);

        // Dragging strictly inside the top black letterbox bar returns null.
        Assert.Null(CoordinateMapper.MapStageSelectionToNormalizedCrop(new PixelRect(100, 10, 700, 65), stage, game));

        // Dragging a tiny (<2%) box returns null.
        Assert.Null(CoordinateMapper.MapStageSelectionToNormalizedCrop(new PixelRect(200, 200, 210, 205), stage, game));

        // Dragging the bottom 25% dialogue box area: stage Y from 75 + 450*0.75 = 412.5 to 525, full width [0..800].
        var selection = new PixelRect(0, 413, 800, 525);
        var crop = CoordinateMapper.MapStageSelectionToNormalizedCrop(selection, stage, game);
        Assert.NotNull(crop);
        Assert.InRange(crop!.Value.X, 0.0, 0.005);
        Assert.InRange(crop.Value.Width, 0.995, 1.0);
        Assert.InRange(crop.Value.Y, 0.748, 0.755);
        Assert.InRange(crop.Value.Height, 0.245, 0.252);

        // Round-trip: clicking the center of a cropped strip stage must hit the center of the selected dialogue region within ±1px.
        var frameScreen = new PixelRect(0, 0, 1920, 1080);
        var stripStage = new PixelSize(800, 200);
        var mapped = CoordinateMapper.MapStageToWindowClient(
            stripStage.Width * 0.5,
            stripStage.Height * 0.5,
            stripStage,
            game,
            frameScreen,
            frameScreen,
            crop);
        Assert.NotNull(mapped);
        int expectedCenterY = (int)Math.Round((crop.Value.Y + (crop.Value.Height * 0.5)) * game.Height);
        Assert.InRange(Math.Abs(mapped!.Value.X - 960), 0, 1);
        Assert.InRange(Math.Abs(mapped.Value.Y - expectedCenterY), 0, 1);
    }

    [Fact]
    public void ComputeInitialCroppedStripRect_PreservesNegativeYUpperMonitorCoordinates()
    {
        // Secondary monitor stacked ABOVE primary monitor (Top < 0, Bottom < 0).
        var upperMonitorWorkArea = new PixelRect(0, -1080, 1920, -40);
        var currentOnUpper = new PixelRect(200, -700, 840, -280); // 640x420

        var strip = LayoutMath.ComputeInitialCroppedStripRect(currentOnUpper, chromeHeightPx: 36, upperMonitorWorkArea);
        Assert.Equal(200, strip.Left);
        Assert.Equal(840, strip.Right);
        Assert.Equal(-280, strip.Bottom);
        Assert.True(strip.Top < 0 && strip.Top >= upperMonitorWorkArea.Top,
            $"Expected strip to stay on negative-Y upper monitor, got {strip}");
    }
}
