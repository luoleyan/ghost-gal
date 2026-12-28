using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GhostGal.App.Views;

public partial class OverlayChromeControl : System.Windows.Controls.UserControl
{
    public event Action? DragRequested;
    public event Action? LockToggled;
    public event Action? MuteToggled;
    public event Action? BossKeyRequested;
    public event Action? PickerRequested;
    public event Action? DetachRequested;

    public OverlayChromeControl()
    {
        InitializeComponent();
    }

    public void UpdateTargetLabel(string label) => TxtTarget.Text = label;

    public void UpdateWarning(string? warning)
    {
        if (string.IsNullOrWhiteSpace(warning))
        {
            BadgeWarning.Visibility = Visibility.Collapsed;
            TxtWarning.Text = string.Empty;
            BadgeWarning.ToolTip = null;
        }
        else
        {
            BadgeWarning.Visibility = Visibility.Visible;
            TxtWarning.Text = warning;
            BadgeWarning.ToolTip = warning;
        }
    }

    public void UpdateMuteVisual(bool muted) => BtnMute.Content = muted ? "已静音" : "静音";

    private void OnDragAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragRequested?.Invoke();
        }
    }

    private void OnLockClick(object sender, RoutedEventArgs e) => LockToggled?.Invoke();
    private void OnMuteClick(object sender, RoutedEventArgs e) => MuteToggled?.Invoke();
    private void OnBossClick(object sender, RoutedEventArgs e) => BossKeyRequested?.Invoke();
    private void OnPickerClick(object sender, RoutedEventArgs e) => PickerRequested?.Invoke();
    private void OnDetachClick(object sender, RoutedEventArgs e) => DetachRequested?.Invoke();
}
