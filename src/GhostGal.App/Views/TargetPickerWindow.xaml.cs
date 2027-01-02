using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using GhostGal.Platform.Win32;
using MediaBrush = System.Windows.Media.Brush;

namespace GhostGal.App.Views;

public sealed record CandidateDisplayRow(
    CandidateWindowInfo Raw,
    string Monogram,
    string ProcessName,
    string ProcessMetaLabel,
    string Title,
    string DpiLabel,
    string AccessStatusLabel,
    MediaBrush AccessBadgeBackground,
    MediaBrush AccessBadgeBorder,
    MediaBrush AccessBadgeForeground,
    string SavedProfileBadge = "",
    Visibility SavedProfileBadgeVisibility = Visibility.Collapsed,
    string EngineBadge = "",
    Visibility EngineBadgeVisibility = Visibility.Collapsed);

public partial class TargetPickerWindow : Window
{
    private readonly AppLifecycleCoordinator _coordinator;
    private readonly NativeOverlayWindowHost _overlayHost;
    private IReadOnlyList<CandidateWindowInfo> _allCandidates = [];
    private CandidateWindowInfo? _quickReconnectCandidate;
    private bool _micaEnabled;

    public bool IsQuickReconnectVisible => QuickReconnectBanner.Visibility == Visibility.Visible;

    public TargetPickerWindow(AppLifecycleCoordinator coordinator, NativeOverlayWindowHost overlayHost)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _overlayHost = overlayHost;
        Icon = AppIconFactory.GetWpfWindowIcon();

        ThemeManager.Instance.ThemeChanged += OnThemeChanged;
        _coordinator.WarningChanged += OnCoordinatorWarningChanged;
        Closed += (_, _) =>
        {
            AmbientBackdrop.DetachPointerTracking();
            ThemeManager.Instance.ThemeChanged -= OnThemeChanged;
            _coordinator.WarningChanged -= OnCoordinatorWarningChanged;
        };

        ApplyThemeVisuals();
        RefreshAll();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDwmBackdrop();
        AmbientBackdrop.AttachPointerTracking(this);
        PlayEntranceReveal();
    }

    private void OnThemeChanged(ResolvedTheme _)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                ApplyThemeVisuals();
                ApplyDwmBackdrop();
                ApplySearchFilter();
                AmbientBackdrop.PlayThemeCrossfade();
            });
            return;
        }

        ApplyThemeVisuals();
        ApplyDwmBackdrop();
        ApplySearchFilter();
        AmbientBackdrop.PlayThemeCrossfade();
    }

    private void ApplyThemeVisuals()
    {
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: _micaEnabled);
        BtnThemeToggle.Content = ThemeManager.Instance.ModeDisplayLabel;
    }

    private void ApplyDwmBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;

        bool isDark = ThemeManager.Instance.CurrentResolvedTheme == ResolvedTheme.Dark;
        _micaEnabled = SystemThemeInterop.TryApplyDwmWindowAppearance(
            hwnd,
            isDark,
            enableMicaBackdrop: true,
            smallRoundedCorners: false);

        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: _micaEnabled);
        Background = _micaEnabled
            ? System.Windows.Media.Brushes.Transparent
            : (MediaBrush)Resources["WindowBaseBrush"];
    }

    private void PlayEntranceReveal()
    {
        MotionHelper.PlaySlideFadeIn(ContentHost, offsetY: 10, baseMs: 220);
        NudgeAmbientGlow(18, -10);
    }

    private void NudgeAmbientGlow(double offsetX, double offsetY)
    {
        AmbientBackdrop.Nudge(offsetX, offsetY, durationMs: 300);
    }

    private void OnSearchFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (SearchBarBorder is null) return;
        bool focused = TxtSearch.IsKeyboardFocused;
        SearchBarBorder.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, focused ? "AccentBrush" : "BorderSubtleBrush");
    }

    private void OnCoordinatorWarningChanged(string? _)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateStartupWarningBanner);
            return;
        }
        UpdateStartupWarningBanner();
    }

    public void RefreshAll()
    {
        UpdateJournalBanner();
        UpdateStartupWarningBanner();
        RefreshCandidateList();
        UpdateAttachButtonState();
    }

    private void UpdateStartupWarningBanner()
    {
        string? warn = _coordinator.ActiveWarning;
        if (string.IsNullOrWhiteSpace(warn))
        {
            StartupWarningBanner.Visibility = Visibility.Collapsed;
            TxtStartupWarning.Text = string.Empty;
        }
        else
        {
            TxtStartupWarning.Text = warn;
            StartupWarningBanner.Visibility = Visibility.Visible;
        }
    }

    private void UpdateJournalBanner()
    {
        bool unresolved = _coordinator.HasUnresolvedJournal();
        bool wasCollapsed = JournalBanner.Visibility != Visibility.Visible;
        JournalBanner.Visibility = unresolved ? Visibility.Visible : Visibility.Collapsed;
        if (unresolved && wasCollapsed)
        {
            JournalBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }

    private void RefreshCandidateList()
    {
        var raw = TargetWindowInspector.EnumerateCandidateWindows(_overlayHost.TopHwnd)
            .OrderBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _quickReconnectCandidate = _coordinator.FindReconnectableLastCandidate(raw);
        bool showQuick = _quickReconnectCandidate is not null && !_coordinator.HasUnresolvedJournal();
        QuickReconnectBanner.Visibility = showQuick ? Visibility.Visible : Visibility.Collapsed;
        if (showQuick && _quickReconnectCandidate is { } qr)
        {
            TxtQuickReconnectTitle.Text = $"上次游玩的游戏正在运行：{qr.ProcessName}";
        }

        _allCandidates = CandidateSortOrder.OrderCandidates(
            raw,
            hasSavedProfile: c => _coordinator.FindProfileForCandidate(c) is not null,
            isLastAttached: c => _quickReconnectCandidate is not null && c.Hwnd == _quickReconnectCandidate.Hwnd,
            isElevated: c => c.IsElevatedOrInaccessible);

        ApplySearchFilter();
    }

    public static CandidateDisplayRow BuildCandidateRowForDisplay(
        CandidateWindowInfo c,
        bool hasSavedProfile,
        bool isLastAttached,
        ResourceDictionary resources)
    {
        var successBg = (MediaBrush)resources["SuccessBgBrush"];
        var successFg = (MediaBrush)resources["SuccessFgBrush"];
        var warnBg = (MediaBrush)resources["WarningBgBrush"];
        var warnBorder = (MediaBrush)resources["WarningBorderBrush"];
        var warnFg = (MediaBrush)resources["WarningFgBrush"];
        var borderSubtle = (MediaBrush)resources["BorderSubtleBrush"];

        int scalePct = (int)Math.Round((c.WindowDpi / 96.0) * 100.0);
        string mono = string.IsNullOrWhiteSpace(c.ProcessName)
            ? "G"
            : char.ToUpperInvariant(c.ProcessName.Trim()[0]).ToString();

        var engineHint = EngineHeuristicDetector.Detect(c.ClassName, c.ProcessName);
        string savedBadge = isLastAttached ? "上次 · 已配置" : (hasSavedProfile ? "已配置" : string.Empty);

        return new CandidateDisplayRow(
            Raw: c,
            Monogram: mono,
            ProcessName: c.ProcessName,
            ProcessMetaLabel: $"{c.ProcessName}  ·  PID {c.Pid}",
            Title: c.Title,
            DpiLabel: $"{c.WindowDpi} DPI ({scalePct}%)",
            AccessStatusLabel: c.IsElevatedOrInaccessible ? "⚠ UIPI 受限" : "● 可附着",
            AccessBadgeBackground: c.IsElevatedOrInaccessible ? warnBg : successBg,
            AccessBadgeBorder: c.IsElevatedOrInaccessible ? warnBorder : borderSubtle,
            AccessBadgeForeground: c.IsElevatedOrInaccessible ? warnFg : successFg,
            SavedProfileBadge: savedBadge,
            SavedProfileBadgeVisibility: string.IsNullOrEmpty(savedBadge) ? Visibility.Collapsed : Visibility.Visible,
            EngineBadge: engineHint.IsConfident ? engineHint.EngineDisplayName : string.Empty,
            EngineBadgeVisibility: engineHint.IsConfident ? Visibility.Visible : Visibility.Collapsed);
    }

    private void ApplySearchFilter()
    {
        string query = TxtSearch.Text ?? string.Empty;
        TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
        BtnClearSearch.Visibility = string.IsNullOrEmpty(query) ? Visibility.Collapsed : Visibility.Visible;

        var filtered = _allCandidates
            .Where(c => CandidateSearchFilter.Matches(c.ProcessName, c.Title, query))
            .Select(c => BuildCandidateRowForDisplay(
                c,
                hasSavedProfile: _coordinator.FindProfileForCandidate(c) is not null,
                isLastAttached: _quickReconnectCandidate is not null && c.Hwnd == _quickReconnectCandidate.Hwnd,
                Resources))
            .ToList();

        long? previousHwnd = (ListCandidates.SelectedItem as CandidateDisplayRow)?.Raw.Hwnd;
        ListCandidates.ItemsSource = filtered;
        if (previousHwnd.HasValue)
        {
            var match = filtered.FirstOrDefault(r => r.Raw.Hwnd == previousHwnd.Value);
            if (match is not null) ListCandidates.SelectedItem = match;
        }

        EmptyStatePanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtMatchCount.Text = string.IsNullOrWhiteSpace(query)
            ? $"{_allCandidates.Count} 个窗口"
            : $"{filtered.Count} / {_allCandidates.Count} 个窗口";

        if (ListCandidates.SelectedItem is null)
        {
            TxtFooterStatus.Text = $"已扫描到 {_allCandidates.Count} 个可见候选窗口，请选择目标并附着。";
        }
    }

    private void UpdateAttachButtonState()
    {
        bool hasUnresolved = _coordinator.HasUnresolvedJournal();
        var selected = ListCandidates.SelectedItem as CandidateDisplayRow;

        if (hasUnresolved)
        {
            BtnAttach.IsEnabled = false;
            return;
        }

        if (selected is null)
        {
            BtnAttach.IsEnabled = false;
            return;
        }

        if (selected.Raw.IsElevatedOrInaccessible)
        {
            BtnAttach.IsEnabled = false;
            TxtFooterStatus.Text = $"无法附着 {selected.ProcessName}：目标处于更高权限 (UIPI)，请取消管理员启动或同步提权。";
            return;
        }

        BtnAttach.IsEnabled = true;
        TxtFooterStatus.Text = $"就绪：{selected.ProcessName}（{selected.DpiLabel}）— 双击或点击「附着并投影」开始";
    }

    private StowStrategy SelectedStrategy()
    {
        if (OptOffscreen?.IsChecked == true) return StowStrategy.OffscreenAndHideTaskbar;
        if (OptKeepInPlace?.IsChecked == true) return StowStrategy.KeepInPlace;
        return StowStrategy.ZBottomAndHideTaskbar;
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        var next = ThemeManager.Instance.CycleMode();
        _coordinator.PersistThemeMode(next);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        MotionHelper.AnimateDouble(RefreshSpin, RotateTransform.AngleProperty, 360, 320, from: 0);
        HeaderLogo.PlayAccentPulse();
        RefreshAll();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ApplySearchFilter();
        UpdateAttachButtonState();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        TxtSearch.Clear();
        TxtSearch.Focus();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateAttachButtonState();
        int idx = ListCandidates.SelectedIndex;
        if (idx >= 0)
        {
            NudgeAmbientGlow(12 + ((idx % 4) * 14), -8 + ((idx % 3) * 10));
        }

        if (ListCandidates.SelectedItem is CandidateDisplayRow row)
        {
            var savedProfile = _coordinator.FindProfileForCandidate(row.Raw);
            if (savedProfile is not null)
            {
                OptZBottom.IsChecked = savedProfile.StowStrategy == StowStrategy.ZBottomAndHideTaskbar;
                OptOffscreen.IsChecked = savedProfile.StowStrategy == StowStrategy.OffscreenAndHideTaskbar;
                OptKeepInPlace.IsChecked = savedProfile.StowStrategy == StowStrategy.KeepInPlace;
                ChkExcludeCapture.IsChecked = savedProfile.ExcludeFromCapture;
                TxtFooterStatus.Text = $"已匹配历史配置：{savedProfile.ExeFileName}（{savedProfile.StowStrategy}{(savedProfile.DialogueRoi.HasValue ? " · 含对话 ROI" : string.Empty)}）";
            }
            else
            {
                // M2 minor #2: reset strategy and capture-exclusion controls to defaults for unprofiled windows.
                OptZBottom.IsChecked = true;
                OptOffscreen.IsChecked = false;
                OptKeepInPlace.IsChecked = false;
                ChkExcludeCapture.IsChecked = false;
            }
        }
    }

    private void OnStrategyChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        double shiftX = SelectedStrategy() switch
        {
            StowStrategy.OffscreenAndHideTaskbar => 36,
            StowStrategy.KeepInPlace => 64,
            _ => 8,
        };
        NudgeAmbientGlow(shiftX, 12);
    }

    private void OnCandidateDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BtnAttach.IsEnabled)
        {
            ExecuteAttach();
        }
    }

    private void OnRecoverJournalClick(object sender, RoutedEventArgs e)
    {
        var report = _coordinator.RecoverFromJournal();
        TxtJournalStatus.Text = report.Summary;
        TxtFooterStatus.Text = report.Summary;
        UpdateJournalBanner();
        RefreshCandidateList();
        UpdateAttachButtonState();
    }

    private void OnAttachClick(object sender, RoutedEventArgs e) => ExecuteAttach();

    private void OnQuickReconnectClick(object sender, RoutedEventArgs e)
    {
        var result = _coordinator.QuickReconnectLastGame(_overlayHost);
        if (!result.Succeeded)
        {
            TxtFooterStatus.Text = result.ErrorMessage ?? "一键重连失败。";
            RefreshAll();
            return;
        }
        Hide();
    }

    private void ExecuteAttach()
    {
        if (ListCandidates.SelectedItem is not CandidateDisplayRow row) return;

        var result = _coordinator.Attach(row.Raw, SelectedStrategy(), _overlayHost);
        if (!result.Succeeded)
        {
            TxtFooterStatus.Text = result.ErrorMessage ?? "附着失败。";
            UpdateJournalBanner();
            UpdateAttachButtonState();
            return;
        }

        bool exclude = ChkExcludeCapture.IsChecked == true;
        _coordinator.UpdateActiveProfile(p => p with { ExcludeFromCapture = exclude });

        Hide();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();
}
