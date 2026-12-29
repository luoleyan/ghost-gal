using System.Drawing;
using System.Windows.Forms;
using GhostGal.App.Theming;
using GhostGal.Core.Theming;

namespace GhostGal.App.Services;

/// <summary>
/// System tray icon with crisp state-aware GhostGal icons (Standby / Attached / Disguise / BossHidden),
/// exposing idempotent Boss Key actions and emergency recovery entry.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Dictionary<TrayVisualState, Icon> _stateIcons;
    private TrayVisualState _currentState = TrayVisualState.Standby;
    private bool _disposed;

    public event Action? OpenPickerRequested;
    public event Action? ControlCenterRequested;
    public event Action? NextCornerRequested;
    public event Action? ToggleDisguiseRequested;
    public event Action? PeekVisualRequested;
    public event Action? HideBossRequested;
    public event Action? ShowFromBossRequested;
    public event Action? ToggleClickThroughRequested;
    public event Action? EmergencyRestoreRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _stateIcons = AppIconFactory.CreateTrayIconSet(sizePx: 32);

        var menu = new ContextMenuStrip();
        menu.Items.Add("选择 / 附着游戏...", null, (_, _) => OpenPickerRequested?.Invoke());
        menu.Items.Add("控制中心...", null, (_, _) => ControlCenterRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("立即隐身 (老板键)", null, (_, _) => HideBossRequested?.Invoke());
        menu.Items.Add("恢复显示", null, (_, _) => ShowFromBossRequested?.Invoke());
        menu.Items.Add("切换穿透锁定", null, (_, _) => ToggleClickThroughRequested?.Invoke());
        menu.Items.Add("切换文本伪装", null, (_, _) => ToggleDisguiseRequested?.Invoke());
        menu.Items.Add("Peek 闪看原画面", null, (_, _) => PeekVisualRequested?.Invoke());
        menu.Items.Add("四角瞬移", null, (_, _) => NextCornerRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("应急恢复游戏窗口", null, (_, _) => EmergencyRestoreRequested?.Invoke());
        menu.Items.Add("退出并还原", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Icon = _stateIcons.TryGetValue(TrayVisualState.Standby, out var standby) ? standby : SystemIcons.Application,
            Text = "GhostGal — 待机",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => OpenPickerRequested?.Invoke();
    }

    public void UpdateVisualState(TrayVisualState state, string? targetName = null)
    {
        if (_disposed) return;
        if (_currentState != state && _stateIcons.TryGetValue(state, out var nextIcon))
        {
            _currentState = state;
            try { _notifyIcon.Icon = nextIcon; } catch { }
        }

        string statusLabel = state switch
        {
            TrayVisualState.BossHidden => "已隐身",
            TrayVisualState.Disguise => "文本伪装",
            TrayVisualState.Attached => "投影中",
            _ => "待机",
        };

        string tooltip = string.IsNullOrWhiteSpace(targetName)
            ? $"GhostGal — {statusLabel}"
            : $"GhostGal [{statusLabel}] {targetName}";
        if (tooltip.Length > 63) tooltip = tooltip[..60] + "...";

        try { _notifyIcon.Text = tooltip; } catch { }
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        try { _notifyIcon.ShowBalloonTip(2500, title, message, icon); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
        foreach (var icon in _stateIcons.Values)
        {
            try { icon.Dispose(); } catch { }
        }
        _stateIcons.Clear();
    }
}
