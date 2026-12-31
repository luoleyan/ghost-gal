using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GhostGal.App.Theming;
using GhostGal.Core.Profiles;
using MediaBrush = System.Windows.Media.Brush;

namespace GhostGal.App.Views;

public partial class OverlayChromeControl : System.Windows.Controls.UserControl
{
    private string? _fullWarningText;

    public event Action? DragRequested;
    public event Action? CropToggled;
    public event Action? DisguiseToggled;
    public event Action? PeekRequested;
    public event Action? ControlCenterRequested;
    public event Action? LockToggled;
    public event Action? MuteToggled;
    public event Action? BossKeyRequested;
    public event Action? PickerRequested;
    public event Action? DetachRequested;

    public OverlayChromeControl()
    {
        InitializeComponent();
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: false);
    }

    public void UpdateTargetLabel(string label) => TxtTarget.Text = label;

    public void UpdateWarning(string? warning)
    {
        _fullWarningText = string.IsNullOrWhiteSpace(warning) ? null : warning;
        if (_fullWarningText is null)
        {
            BadgeWarning.Visibility = Visibility.Collapsed;
            BadgeWarning.Opacity = 0;
            TxtWarning.Text = string.Empty;
            BadgeWarning.ToolTip = null;
        }
        else
        {
            bool wasCollapsed = BadgeWarning.Visibility != Visibility.Visible;
            BadgeWarning.Visibility = Visibility.Visible;
            BadgeWarning.ToolTip = _fullWarningText;
            ApplyResponsiveChromeLayout();
            if (wasCollapsed)
            {
                MotionHelper.AnimateDouble(BadgeWarning, OpacityProperty, 1.0, 160, from: 0.0);
            }
            else
            {
                BadgeWarning.Opacity = 1;
            }
        }
    }

    private void OnChromeSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveChromeLayout();

    private void ApplyResponsiveChromeLayout()
    {
        double w = ActualWidth;
        bool isCompact = w > 0 && w < 540;
        BtnPicker.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
        if (_fullWarningText is not null)
        {
            TxtWarning.Text = isCompact ? "⚠" : _fullWarningText;
            TxtWarning.MaxWidth = isCompact ? 24 : (w < 680 ? 84 : 135);
        }
    }

    public void UpdateMuteVisual(bool muted)
    {
        BtnMute.Content = muted ? "已静音" : "静音";
        BtnMute.Style = (Style)FindResource(muted ? "GhostChromeWarnButtonStyle" : "GhostChromeButtonStyle");
    }

    public void UpdateViewModeVisual(OverlayViewMode mode)
    {
        bool cropped = mode == OverlayViewMode.CroppedStrip;
        bool disguised = mode == OverlayViewMode.TextDisguise;
        BtnCrop.Content = cropped ? "全屏" : "裁切";
        BtnCrop.Style = (Style)FindResource(cropped ? "GhostChromeWarnButtonStyle" : "GhostChromeButtonStyle");
        BtnDisguise.Content = disguised ? "画面" : "伪装";
        BtnDisguise.Style = (Style)FindResource(disguised ? "GhostChromeWarnButtonStyle" : "GhostChromeButtonStyle");
        BtnPeek.Visibility = disguised ? Visibility.Visible : Visibility.Collapsed;

        string dotKey = mode switch
        {
            OverlayViewMode.CroppedStrip => "AccentBrush",
            OverlayViewMode.TextDisguise => "SecondaryAccentBrush",
            _ => "SuccessDotBrush",
        };
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotKey);
        PulseStatusDot();
    }

    public void UpdatePeekVisual(bool peeking)
    {
        BtnPeek.Content = peeking ? "退回" : "闪看";
        BtnPeek.Style = (Style)FindResource(peeking ? "GhostChromeWarnButtonStyle" : "GhostChromeButtonStyle");
        if (peeking)
        {
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBorderBrush");
            PulseStatusDot();
        }
    }

    private void PulseStatusDot()
    {
        if (!MotionHelper.AnimationsEnabled) return;
        MotionHelper.AnimateDouble(StatusDotScale, ScaleTransform.ScaleXProperty, 1.0, 220, from: 1.55);
        MotionHelper.AnimateDouble(StatusDotScale, ScaleTransform.ScaleYProperty, 1.0, 220, from: 1.55);
    }

    private void OnDragAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragRequested?.Invoke();
        }
    }

    private void OnCropClick(object sender, RoutedEventArgs e) => CropToggled?.Invoke();
    private void OnDisguiseClick(object sender, RoutedEventArgs e) => DisguiseToggled?.Invoke();
    private void OnPeekClick(object sender, RoutedEventArgs e) => PeekRequested?.Invoke();
    private void OnControlCenterClick(object sender, RoutedEventArgs e) => ControlCenterRequested?.Invoke();
    private void OnLockClick(object sender, RoutedEventArgs e) => LockToggled?.Invoke();
    private void OnMuteClick(object sender, RoutedEventArgs e) => MuteToggled?.Invoke();
    private void OnBossClick(object sender, RoutedEventArgs e) => BossKeyRequested?.Invoke();
    private void OnPickerClick(object sender, RoutedEventArgs e) => PickerRequested?.Invoke();
    private void OnDetachClick(object sender, RoutedEventArgs e) => DetachRequested?.Invoke();
}
