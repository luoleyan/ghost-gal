using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GhostGal.App.Theming;
using GhostGal.Core.Theming;

namespace GhostGal.App.Controls;

/// <summary>
/// Zero-idle-CPU Fluent aurora backdrop with throttled event-driven pointer parallax and spotlight.
/// Consumes 0% CPU when the window is idle or hidden.
/// </summary>
public partial class FluentAmbientBackdrop : System.Windows.Controls.UserControl
{
    private readonly Stopwatch _throttle = Stopwatch.StartNew();
    private UIElement? _trackedHost;
    private long _lastPointerUpdateMs;
    private bool _spotlightActive;

    public FluentAmbientBackdrop()
    {
        InitializeComponent();
    }

    public void AttachPointerTracking(UIElement host)
    {
        DetachPointerTracking();
        _trackedHost = host;
        _trackedHost.PreviewMouseMove += OnHostPointerMove;
        _trackedHost.MouseLeave += OnHostPointerLeave;
    }

    public void DetachPointerTracking()
    {
        if (_trackedHost is null) return;
        _trackedHost.PreviewMouseMove -= OnHostPointerMove;
        _trackedHost.MouseLeave -= OnHostPointerLeave;
        _trackedHost = null;
    }

    public void Nudge(double offsetX, double offsetY, int durationMs = 300)
    {
        MotionHelper.AnimateDouble(GlowPrimaryShift, TranslateTransform.XProperty, offsetX, durationMs);
        MotionHelper.AnimateDouble(GlowPrimaryShift, TranslateTransform.YProperty, offsetY, durationMs);
        MotionHelper.AnimateDouble(GlowSecondaryShift, TranslateTransform.XProperty, -offsetX * 0.85, durationMs);
        MotionHelper.AnimateDouble(GlowSecondaryShift, TranslateTransform.YProperty, -offsetY * 0.85, durationMs);
        MotionHelper.AnimateDouble(GlowTertiaryShift, TranslateTransform.XProperty, offsetX * 0.52, durationMs + 40);
        MotionHelper.AnimateDouble(GlowTertiaryShift, TranslateTransform.YProperty, -offsetY * 0.36, durationMs + 40);
    }

    public void PlayThemeCrossfade()
    {
        if (!MotionHelper.AnimationsEnabled) return;
        MotionHelper.AnimateDouble(AuroraCanvas, OpacityProperty, 0.96, 260, from: 0.42);
    }

    private void OnHostPointerMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!MotionHelper.AnimationsEnabled || ActualWidth < 64 || ActualHeight < 64) return;

        long now = _throttle.ElapsedMilliseconds;
        if (now - _lastPointerUpdateMs < 33) return; // <= 30Hz strictly while pointer moves
        _lastPointerUpdateMs = now;

        var pt = e.GetPosition(this);
        SpotlightShift.X = pt.X;
        SpotlightShift.Y = pt.Y;

        if (!_spotlightActive)
        {
            _spotlightActive = true;
            MotionHelper.AnimateDouble(PointerSpotlight, OpacityProperty, 0.65, 220);
        }

        var parallax = MotionMath.ComputeParallaxOffset(pt.X, pt.Y, ActualWidth, ActualHeight, maxOffsetPx: 22.0);
        MotionHelper.AnimateDouble(GlowPrimaryShift, TranslateTransform.XProperty, parallax.X, 260);
        MotionHelper.AnimateDouble(GlowPrimaryShift, TranslateTransform.YProperty, parallax.Y, 260);
        MotionHelper.AnimateDouble(GlowSecondaryShift, TranslateTransform.XProperty, -parallax.X * 0.78, 260);
        MotionHelper.AnimateDouble(GlowSecondaryShift, TranslateTransform.YProperty, -parallax.Y * 0.78, 260);
        MotionHelper.AnimateDouble(GlowTertiaryShift, TranslateTransform.XProperty, parallax.X * 0.35, 320);
        MotionHelper.AnimateDouble(GlowTertiaryShift, TranslateTransform.YProperty, parallax.Y * 0.25, 320);
    }

    private void OnHostPointerLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_spotlightActive) return;
        _spotlightActive = false;
        MotionHelper.AnimateDouble(PointerSpotlight, OpacityProperty, 0.0, 280);
    }
}
