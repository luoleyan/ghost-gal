using System.Drawing;
using System.Windows.Forms;
using GhostGal.App.Theming;
using GhostGal.Core.Profiles;
using GhostGal.Core.Theming;

namespace GhostGal.App.Services;

/// <summary>
/// System tray icon with crisp state-aware GhostGal icons (Standby / Attached / Disguise / BossHidden),
/// checkable view/lock/mute quick actions, idempotent Boss Key actions, and emergency recovery entry.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Dictionary<TrayVisualState, Icon> _stateIcons;
    private readonly ToolStripMenuItem _itemQuickReconnect;
    private readonly ToolStripMenuItem _itemHideBoss;
    private readonly ToolStripMenuItem _itemShowBoss;
    private readonly ToolStripMenuItem _itemClickThrough;
    private readonly ToolStripMenuItem _itemMute;
    private readonly ToolStripMenuItem _itemVolumeMenu;
    private readonly ToolStripMenuItem _itemVolOriginal;
    private readonly ToolStripMenuItem _itemVol25;
    private readonly ToolStripMenuItem _itemVol50;
    private readonly ToolStripMenuItem _itemVol75;
    private readonly ToolStripMenuItem _itemViewFull;
    private readonly ToolStripMenuItem _itemViewCrop;
    private readonly ToolStripMenuItem _itemViewDisguise;
    private readonly ToolStripMenuItem _itemToggleDisguise;
    private readonly ToolStripMenuItem _itemCycleSkin;
    private readonly ToolStripMenuItem _itemForceRescan;
    private readonly ToolStripMenuItem _itemPeek;
    private readonly ToolStripMenuItem _itemCorner;
    private TrayVisualState _currentState = TrayVisualState.Standby;
    private bool _disposed;

    public event Action? MenuOpening;
    public event Action? QuickReconnectRequested;
    public event Action? OpenPickerRequested;
    public event Action? ControlCenterRequested;
    public event Action? NextCornerRequested;
    public event Action? ToggleDisguiseRequested;
    public event Action<OverlayViewMode>? SwitchViewModeRequested;
    public event Action? CycleSkinRequested;
    public event Action? ForceRescanRequested;
    public event Action? ToggleMuteRequested;
    public event Action<float?>? SetTargetVolumeRequested;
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
        menu.Opening += (_, _) => MenuOpening?.Invoke();

        _itemQuickReconnect = new ToolStripMenuItem("一键重连上次游戏", null, (_, _) => QuickReconnectRequested?.Invoke())
        {
            Visible = false,
            Enabled = false,
        };
        menu.Items.Add(_itemQuickReconnect);
        menu.Items.Add("选择 / 附着游戏...", null, (_, _) => OpenPickerRequested?.Invoke());
        menu.Items.Add("控制中心...", null, (_, _) => ControlCenterRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());

        _itemHideBoss = new ToolStripMenuItem("立即隐身 (老板键)", null, (_, _) => HideBossRequested?.Invoke());
        _itemShowBoss = new ToolStripMenuItem("恢复显示", null, (_, _) => ShowFromBossRequested?.Invoke());
        _itemClickThrough = new ToolStripMenuItem("穿透锁定", null, (_, _) => ToggleClickThroughRequested?.Invoke());
        _itemMute = new ToolStripMenuItem("目标进程静音", null, (_, _) => ToggleMuteRequested?.Invoke());

        _itemVolOriginal = new ToolStripMenuItem("恢复原音量 (不改)", null, (_, _) => SetTargetVolumeRequested?.Invoke(null));
        _itemVol25 = new ToolStripMenuItem("低调音量 25%", null, (_, _) => SetTargetVolumeRequested?.Invoke(0.25f));
        _itemVol50 = new ToolStripMenuItem("半音 50%", null, (_, _) => SetTargetVolumeRequested?.Invoke(0.50f));
        _itemVol75 = new ToolStripMenuItem("75%", null, (_, _) => SetTargetVolumeRequested?.Invoke(0.75f));
        _itemVolumeMenu = new ToolStripMenuItem("目标游戏音量");
        _itemVolumeMenu.DropDownItems.AddRange([_itemVolOriginal, _itemVol25, _itemVol50, _itemVol75]);

        _itemViewFull = new ToolStripMenuItem("完整画面 (FullVisual)", null, (_, _) => SwitchViewModeRequested?.Invoke(OverlayViewMode.FullVisual));
        _itemViewCrop = new ToolStripMenuItem("局部对话条 (CroppedStrip)", null, (_, _) => SwitchViewModeRequested?.Invoke(OverlayViewMode.CroppedStrip));
        _itemViewDisguise = new ToolStripMenuItem("文本伪装 (TextDisguise)", null, (_, _) => SwitchViewModeRequested?.Invoke(OverlayViewMode.TextDisguise));
        var viewMenu = new ToolStripMenuItem("切换视图模式");
        viewMenu.DropDownItems.AddRange([_itemViewFull, _itemViewCrop, _itemViewDisguise]);

        _itemToggleDisguise = new ToolStripMenuItem("快速切换文本伪装", null, (_, _) => ToggleDisguiseRequested?.Invoke());
        _itemCycleSkin = new ToolStripMenuItem("切换伪装皮肤", null, (_, _) => CycleSkinRequested?.Invoke());
        _itemForceRescan = new ToolStripMenuItem("立即重扫当前句 (OCR)", null, (_, _) => ForceRescanRequested?.Invoke());
        _itemPeek = new ToolStripMenuItem("Peek 闪看原画面", null, (_, _) => PeekVisualRequested?.Invoke());
        _itemCorner = new ToolStripMenuItem("四角瞬移", null, (_, _) => NextCornerRequested?.Invoke());

        menu.Items.Add(_itemHideBoss);
        menu.Items.Add(_itemShowBoss);
        menu.Items.Add(_itemClickThrough);
        menu.Items.Add(_itemMute);
        menu.Items.Add(_itemVolumeMenu);
        menu.Items.Add(viewMenu);
        menu.Items.Add(_itemToggleDisguise);
        menu.Items.Add(_itemCycleSkin);
        menu.Items.Add(_itemForceRescan);
        menu.Items.Add(_itemPeek);
        menu.Items.Add(_itemCorner);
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

        UpdateMenuStates(GhostGal.Core.Overlay.OverlayRunState.Detached, clickThrough: false, muted: false, OverlayViewMode.FullVisual);
    }

    public void UpdateQuickReconnectState(string? exeName, bool available, bool blockedByJournal = false)
    {
        if (_disposed) return;
        _itemQuickReconnect.Visible = !string.IsNullOrWhiteSpace(exeName) || blockedByJournal;
        _itemQuickReconnect.Enabled = available && !blockedByJournal;
        if (blockedByJournal)
        {
            _itemQuickReconnect.Text = "一键重连已暂停（请先安全恢复）";
        }
        else if (available && !string.IsNullOrWhiteSpace(exeName))
        {
            _itemQuickReconnect.Text = $"一键重连：{exeName}";
        }
        else if (!string.IsNullOrWhiteSpace(exeName))
        {
            _itemQuickReconnect.Text = $"上次游戏未运行：{exeName}";
        }
        else
        {
            _itemQuickReconnect.Text = "一键重连上次游戏";
        }
    }

    public void UpdateMenuStates(
        GhostGal.Core.Overlay.OverlayRunState runState,
        bool clickThrough,
        bool muted,
        OverlayViewMode viewMode,
        float? targetVolume = null)
    {
        if (_disposed) return;
        bool isAttached = runState != GhostGal.Core.Overlay.OverlayRunState.Detached;
        bool isActive = runState == GhostGal.Core.Overlay.OverlayRunState.AttachedActive;
        bool isBossHidden = runState == GhostGal.Core.Overlay.OverlayRunState.BossHidden;

        _itemHideBoss.Enabled = isActive;
        _itemShowBoss.Enabled = isBossHidden;
        _itemClickThrough.Enabled = isActive;
        _itemClickThrough.Checked = isAttached && clickThrough;
        _itemMute.Enabled = isAttached;
        _itemMute.Checked = isAttached && muted;

        _itemVolumeMenu.Enabled = isActive;
        _itemVolOriginal.Checked = isAttached && !targetVolume.HasValue;
        _itemVol25.Checked = isAttached && targetVolume is { } v25 && Math.Abs(v25 - 0.25f) <= 0.03f;
        _itemVol50.Checked = isAttached && targetVolume is { } v50 && Math.Abs(v50 - 0.50f) <= 0.03f;
        _itemVol75.Checked = isAttached && targetVolume is { } v75 && Math.Abs(v75 - 0.75f) <= 0.03f;

        _itemViewFull.Enabled = isActive;
        _itemViewCrop.Enabled = isActive;
        _itemViewDisguise.Enabled = isActive;
        _itemViewFull.Checked = isAttached && viewMode == OverlayViewMode.FullVisual;
        _itemViewCrop.Checked = isAttached && viewMode == OverlayViewMode.CroppedStrip;
        _itemViewDisguise.Checked = isAttached && viewMode == OverlayViewMode.TextDisguise;
        _itemToggleDisguise.Enabled = isActive;
        _itemCycleSkin.Enabled = isActive && viewMode == OverlayViewMode.TextDisguise;
        _itemForceRescan.Enabled = isActive && viewMode == OverlayViewMode.TextDisguise;
        _itemPeek.Enabled = isActive && viewMode == OverlayViewMode.TextDisguise;
        _itemCorner.Enabled = isActive;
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
