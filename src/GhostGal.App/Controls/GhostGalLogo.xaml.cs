using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GhostGal.App.Theming;

namespace GhostGal.App.Controls;

/// <summary>
/// Theme-aware vector GhostGal brand emblem with zero-idle-CPU event-driven hover &amp; click micro-motion.
/// </summary>
public partial class GhostGalLogo : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
        nameof(IsCompact),
        typeof(bool),
        typeof(GhostGalLogo),
        new PropertyMetadata(false, OnIsCompactChanged));

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public GhostGalLogo()
    {
        InitializeComponent();
        UpdateCompactLayout();
    }

    private static void OnIsCompactChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is GhostGalLogo logo) logo.UpdateCompactLayout();
    }

    private void UpdateCompactLayout()
    {
        if (BackWindowLayer is null || StarSparkle is null) return;
        BackWindowLayer.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        StarSparkle.Visibility = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        Cursor = IsCompact ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand;
    }

    public void PlayAccentPulse()
    {
        if (IsCompact || !MotionHelper.AnimationsEnabled) return;
        MotionHelper.AnimateDouble(StarRotate, RotateTransform.AngleProperty, 90, 320, from: 0);
        MotionHelper.AnimateDouble(GhostFloatShift, TranslateTransform.YProperty, 0, 260, from: -12);
    }

    private void OnLogoMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsCompact) return;
        MotionHelper.AnimateDouble(GhostFloatShift, TranslateTransform.YProperty, -11, 220);
        MotionHelper.AnimateDouble(BackWindowShift, TranslateTransform.XProperty, -6, 220);
        MotionHelper.AnimateDouble(HudFloatShift, TranslateTransform.YProperty, 6, 220);
        MotionHelper.AnimateDouble(StarRotate, RotateTransform.AngleProperty, 45, 260);
        MotionHelper.AnimateDouble(StarScale, ScaleTransform.ScaleXProperty, 1.18, 220);
        MotionHelper.AnimateDouble(StarScale, ScaleTransform.ScaleYProperty, 1.18, 220);
    }

    private void OnLogoMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsCompact) return;
        MotionHelper.AnimateDouble(GhostFloatShift, TranslateTransform.YProperty, 0, 240);
        MotionHelper.AnimateDouble(BackWindowShift, TranslateTransform.XProperty, 0, 240);
        MotionHelper.AnimateDouble(HudFloatShift, TranslateTransform.YProperty, 0, 240);
        MotionHelper.AnimateDouble(StarRotate, RotateTransform.AngleProperty, 0, 260);
        MotionHelper.AnimateDouble(StarScale, ScaleTransform.ScaleXProperty, 1.0, 220);
        MotionHelper.AnimateDouble(StarScale, ScaleTransform.ScaleYProperty, 1.0, 220);
    }

    private void OnLogoMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsCompact) return;
        PlayAccentPulse();
    }
}
