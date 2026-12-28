using System.Runtime.InteropServices;
using GhostGal.Capture;
using GhostGal.Core.Geometry;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class CaptureAndOverlaySmokeTests : IDisposable
{
    private readonly string _tempDir;

    public CaptureAndOverlaySmokeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M1Capture_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hwnd);

    [Theory]
    [InlineData(D3D11RenderBackend.DirectComposition)]
    [InlineData(D3D11RenderBackend.FlipDiscard)]
    public async Task WgcAndD3D11ProjectionRenderer_PresentsResizesPausesResumesAndDetectsTargetClosed(D3D11RenderBackend backend)
    {
        using var target = TestDummyHandle.Start(_tempDir, null, $"Cap_{backend}");
        const uint WS_POPUP = 0x80000000;
        const uint WS_VISIBLE = 0x10000000;
        nint stageHwnd = CreateWindowExW(0, "STATIC", "GhostGalCapTest", WS_POPUP | WS_VISIBLE, 200, 200, 640, 360, 0, 0, 0, 0);
        Assert.NotEqual(nint.Zero, stageHwnd);

        try
        {
            using var renderer = D3D11ProjectionRenderer.Create(stageHwnd, 640, 360, backend);
            using var wgc = new WgcCaptureSession();
            var closedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            wgc.TargetClosed += () => closedTcs.TrySetResult(true);

            var probe = wgc.Start(target.Hwnd, renderer.Device, (tex, _, _) => renderer.RenderTexture(tex));
            Assert.NotNull(probe);

            await Task.Delay(700);
            Assert.True(renderer.PresentCount >= 5, $"Expected >=5 presented frames, got {renderer.PresentCount}");
            Assert.Equal(0, renderer.PresentErrorCount);

            // Resize mid-stream must unbind RTV and succeed with 0 errors.
            renderer.Resize(480, 270);
            renderer.SetCropRect(new NormalizedRect(0.1, 0.72, 0.8, 0.25));
            await Task.Delay(350);
            Assert.Equal(0, renderer.PresentErrorCount);

            // Pause barrier drains cleanly; ResumeAsync receives first frame without timeout.
            Assert.True(wgc.Pause());
            Assert.Equal(0, wgc.CallbacksObservedAfterPause);

            var resume = await wgc.ResumeAsync(TimeSpan.FromSeconds(3));
            Assert.False(resume.TimedOut);
            Assert.NotNull(resume.FirstFrameMs);

            // Killing target triggers TargetClosed cleanly with zero unhandled crash.
            target.Dispose();
            var closed = await Task.WhenAny(closedTcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
            Assert.Same(closedTcs.Task, closed);
        }
        finally
        {
            DestroyWindow(stageHwnd);
        }
    }
}
