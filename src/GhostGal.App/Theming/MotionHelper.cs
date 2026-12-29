using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GhostGal.Core.Theming;

namespace GhostGal.App.Theming;

/// <summary>
/// Centralizes zero-idle-CPU, OS reduced-motion-aware WPF transitions.
/// All animations are one-shot and strictly event-driven.
/// </summary>
public static class MotionHelper
{
    private static readonly CubicEase SharedEaseOut = CreateFrozenEase(EasingMode.EaseOut);

    private static CubicEase CreateFrozenEase(EasingMode mode)
    {
        var ease = new CubicEase { EasingMode = mode };
        ease.Freeze();
        return ease;
    }

    public static bool AnimationsEnabled
    {
        get
        {
            try { return SystemParameters.ClientAreaAnimation; }
            catch { return true; }
        }
    }

    public static TimeSpan Duration(int baseMs) =>
        TimeSpan.FromMilliseconds(MotionMath.ScaleDurationMs(baseMs, AnimationsEnabled));

    public static void AnimateDouble(IAnimatable target, DependencyProperty property, double to, int baseMs, double? from = null)
    {
        var dur = Duration(baseMs);
        if (dur == TimeSpan.Zero)
        {
            target.BeginAnimation(property, null);
            if (target is DependencyObject dobj) dobj.SetValue(property, to);
            return;
        }

        var anim = from.HasValue
            ? new DoubleAnimation(from.Value, to, dur) { EasingFunction = SharedEaseOut }
            : new DoubleAnimation(to, dur) { EasingFunction = SharedEaseOut };
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    public static void PlaySlideFadeIn(UIElement element, double offsetY = 8.0, int baseMs = 200)
    {
        var dur = Duration(baseMs);
        if (dur == TimeSpan.Zero)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
            if (element.RenderTransform is TranslateTransform existingTt)
            {
                existingTt.BeginAnimation(TranslateTransform.YProperty, null);
                existingTt.Y = 0;
            }
            return;
        }

        if (element.RenderTransform is not TranslateTransform tt || tt.IsFrozen)
        {
            tt = new TranslateTransform(0, offsetY);
            element.RenderTransform = tt;
        }

        element.Opacity = 0.0;
        var fade = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = SharedEaseOut };
        var slide = new DoubleAnimation(offsetY, 0.0, dur) { EasingFunction = SharedEaseOut };
        element.BeginAnimation(UIElement.OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        tt.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
    }
}
