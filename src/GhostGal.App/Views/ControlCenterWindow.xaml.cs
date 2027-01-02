using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Theming;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate;
using GhostGal.OcrAndTranslate.Providers;
using GhostGal.Platform.Win32;
using MediaBrush = System.Windows.Media.Brush;
using WpfButton = System.Windows.Controls.Button;
using WpfClipboard = System.Windows.Clipboard;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace GhostGal.App.Views;

public sealed record HotkeyRowItem(
    HotkeyAction Action,
    string ActionLabel,
    string ChordText,
    string StatusText,
    string RecordButtonText,
    MediaBrush StatusBrush,
    MediaBrush RowBorderBrush);

public sealed record GameActionRowItem(
    GameActionType ActionType,
    string ActionLabel,
    string BindingSummary,
    string CaptureButtonText);

public sealed record GlossaryRowItem(
    string Source,
    string Target,
    string Display);

public sealed record SavedProfileRowItem(
    string ProfileKey,
    string ExeFileName,
    string SummaryBadges);

public partial class ControlCenterWindow : Window
{
    private readonly AppLifecycleCoordinator _coordinator;
    private readonly DispatcherTimer _sliderSaveDebounce;
    private List<HotkeyBinding> _draftHotkeys = [];
    private HotkeyAction? _recordingHotkeyAction;
    private GameActionType? _recordingGameAction;
    private CancellationTokenSource? _onnxDownloadCts;
    private CancellationTokenSource? _connTestCts;
    private bool _hasUnsavedDuplicateDraft;
    private bool _hasUnsavedTranslationDraft;
    private bool _hasUnsavedDisguiseTitleDraft;
    private bool _hasUnsavedOcrNoiseDraft;
    private bool _pendingSliderSave;
    private float? _pendingVolumeCommit;
    private string? _lastBoundProfileKey;
    private bool _suppressControlEvents;
    private bool _micaEnabled;

    public ControlCenterWindow(AppLifecycleCoordinator coordinator)
    {
        _coordinator = coordinator;
        _sliderSaveDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => FlushPendingSliderSave(), Dispatcher);
        _sliderSaveDebounce.Stop();
        _suppressControlEvents = true;
        try
        {
            InitializeComponent();
            Icon = AppIconFactory.GetWpfWindowIcon();
        }
        finally
        {
            _suppressControlEvents = false;
        }

        ThemeManager.Instance.ThemeChanged += OnThemeChanged;
        _coordinator.ProfileChanged += OnCoordinatorChanged;
        _coordinator.SettingsChanged += OnCoordinatorSettingsChanged;
        _coordinator.ViewModeChanged += OnCoordinatorViewModeChanged;
        _coordinator.HotkeysChanged += OnCoordinatorHotkeysChanged;
        _coordinator.WarningChanged += OnCoordinatorWarningChanged;
        _coordinator.TargetVolumeChanged += OnCoordinatorTargetVolumeChanged;
        _coordinator.CacheStatsChanged += OnCoordinatorCacheStatsChanged;
        Closed += OnWindowClosed;

        ApplyThemeVisuals();
        RefreshAll();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ApplyDwmBackdrop();
        AmbientBackdrop.AttachPointerTracking(this);
        SizeChanged += OnWindowSizeChangedForIndicator;
        MotionHelper.PlaySlideFadeIn(ContentHost, offsetY: 8, baseMs: 200);
        AmbientBackdrop.Nudge(-24, -10, durationMs: 320);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => MoveTabIndicator(animate: false)));
    }

    private void OnWindowSizeChangedForIndicator(object sender, SizeChangedEventArgs e) =>
        MoveTabIndicator(animate: false);

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        FlushPendingSliderSave();
        CancelPendingRecording(resumeHotkeys: true);
        SizeChanged -= OnWindowSizeChangedForIndicator;
        AmbientBackdrop.DetachPointerTracking();
        try { _onnxDownloadCts?.Cancel(); } catch { }
        try { _onnxDownloadCts?.Dispose(); } catch { }
        _onnxDownloadCts = null;
        try { _connTestCts?.Cancel(); } catch { }
        try { _connTestCts?.Dispose(); } catch { }
        _connTestCts = null;
        ThemeManager.Instance.ThemeChanged -= OnThemeChanged;
        _coordinator.ProfileChanged -= OnCoordinatorChanged;
        _coordinator.SettingsChanged -= OnCoordinatorSettingsChanged;
        _coordinator.ViewModeChanged -= OnCoordinatorViewModeChanged;
        _coordinator.HotkeysChanged -= OnCoordinatorHotkeysChanged;
        _coordinator.WarningChanged -= OnCoordinatorWarningChanged;
        _coordinator.TargetVolumeChanged -= OnCoordinatorTargetVolumeChanged;
        _coordinator.CacheStatsChanged -= OnCoordinatorCacheStatsChanged;
    }

    private void OnThemeChanged(ResolvedTheme _)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                ApplyThemeVisuals();
                ApplyDwmBackdrop();
                RefreshHotkeyRows();
                AmbientBackdrop.PlayThemeCrossfade();
            });
            return;
        }
        ApplyThemeVisuals();
        ApplyDwmBackdrop();
        RefreshHotkeyRows();
        AmbientBackdrop.PlayThemeCrossfade();
    }

    private void OnCoordinatorChanged(GameProfile? _) => DispatchRefresh();
    private void OnCoordinatorSettingsChanged(AppSettings _) => DispatchRefresh();
    private void OnCoordinatorViewModeChanged(OverlayViewMode _) => DispatchRefresh();
    private void OnCoordinatorHotkeysChanged(IReadOnlyList<HotkeyRegistrationResult> _) => DispatchRefresh();
    private void OnCoordinatorWarningChanged(string? _) => DispatchRefresh();
    private void OnCoordinatorTargetVolumeChanged(float? _) => DispatchRefresh();
    private void OnCoordinatorCacheStatsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshCacheStatsOnly);
            return;
        }
        RefreshCacheStatsOnly();
    }

    private void RefreshCacheStatsOnly()
    {
        if (TxtCacheStats is null || BtnClearTranslationCache is null) return;
        bool attached = _coordinator.ActiveProfile is not null && _coordinator.AttachedTarget is not null;
        TxtCacheStats.Text = $"当前游戏持久化译文缓存：{_coordinator.CacheEntryCount} 条 · 本次命中 {_coordinator.CacheHitCount} 次（重启/读档 0ms 秒出，零密钥存储）";
        BtnClearTranslationCache.IsEnabled = attached && _coordinator.CacheEntryCount > 0;
    }

    private void DispatchRefresh()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshAll);
            return;
        }
        RefreshAll();
    }

    private void ApplyThemeVisuals()
    {
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: _micaEnabled);
        BtnThemeMode.Content = ThemeManager.Instance.ModeDisplayLabel;
    }

    private void ApplyDwmBackdrop()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == nint.Zero) return;

        bool isDark = ThemeManager.Instance.CurrentResolvedTheme == ResolvedTheme.Dark;
        _micaEnabled = SystemThemeInterop.TryApplyDwmWindowAppearance(hwnd, isDark, enableMicaBackdrop: true, smallRoundedCorners: false);
        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: _micaEnabled);
        Background = _micaEnabled ? System.Windows.Media.Brushes.Transparent : (MediaBrush)Resources["WindowBaseBrush"];
    }

    public void RefreshAll()
    {
        _suppressControlEvents = true;
        try
        {
            var profile = _coordinator.ActiveProfile;
            bool attached = profile is not null && _coordinator.AttachedTarget is not null;
            string? currentKey = profile?.ProfileKey;
            if (!string.Equals(currentKey, _lastBoundProfileKey, StringComparison.OrdinalIgnoreCase))
            {
                // Switching games or detaching must immediately drop any uncommitted slider/volume/noise drafts
                // from the previous game so they can never bleed into the newly attached game.
                _lastBoundProfileKey = currentKey;
                _pendingVolumeCommit = null;
                _pendingSliderSave = false;
                _hasUnsavedOcrNoiseDraft = false;
                _hasUnsavedDisguiseTitleDraft = false;
                _sliderSaveDebounce.Stop();
            }

            TxtHeaderSubtitle.Text = attached
                ? $"当前附着：{_coordinator.AttachedTarget!.ProcessName} · 视图：{_coordinator.CurrentViewMode} · 收纳：{profile!.StowStrategy}"
                : "未附着游戏 · 可预先调整全局快捷键与外观设置";

            string dotBrushKey = !attached
                ? "TextMutedBrush"
                : _coordinator.SessionState.RunState == GhostGal.Core.Overlay.OverlayRunState.BossHidden
                    ? "WarningBorderBrush"
                    : _coordinator.CurrentViewMode == OverlayViewMode.TextDisguise
                        ? "AccentBrush"
                        : "SuccessDotBrush";
            if (Resources.Contains(dotBrushKey))
            {
                HeaderStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dotBrushKey);
            }

            // Tab 1: View & Stealth
            BtnModeFull.IsEnabled = attached;
            BtnModeCrop.IsEnabled = attached;
            BtnModeDisguise.IsEnabled = attached;
            BtnEditRoi.IsEnabled = attached;
            BtnClearRoi.IsEnabled = attached && profile?.DialogueRoi is not null;
            BtnNextCorner.IsEnabled = attached;
            BtnNextMonitor.IsEnabled = attached;
            SliderNormalAlpha.IsEnabled = attached;
            SliderDodgedAlpha.IsEnabled = attached;
            SliderDesaturation.IsEnabled = attached;
            SliderDimming.IsEnabled = attached;
            SliderPrivacyBlur.IsEnabled = attached;
            SliderTargetVolume.IsEnabled = attached;
            BtnResetTargetVolume.IsEnabled = attached && profile?.TargetVolume is not null;
            ChkExcludeCapture.IsEnabled = attached;

            var activeHotkeys = _coordinator.GetActiveHotkeyBindings();
            BtnNextCorner.Content = FormatButtonWithHotkey("四角瞬移", HotkeyAction.NextCorner, activeHotkeys);
            BtnNextMonitor.Content = FormatButtonWithHotkey("切换显示器", HotkeyAction.NextMonitor, activeHotkeys);

            if (profile is not null)
            {
                TxtRoiSummary.Text = profile.DialogueRoi is { } r
                    ? $"当前对话框 ROI：X={r.X:P0}, Y={r.Y:P0}, W={r.Width:P0}, H={r.Height:P0}" +
                      (profile.SpeakerRoi is { } sr ? $" | 角色名 ROI：{sr.Width:P0}×{sr.Height:P0}" : string.Empty)
                    : "当前对话框 ROI：未配置（切入局部对话条时将自动唤起框选）";

                if (!_pendingSliderSave)
                {
                    SliderNormalAlpha.Value = profile.NormalAlpha;
                    TxtNormalAlphaValue.Text = $"{Math.Round(profile.NormalAlpha * 100.0 / 255.0):F0}%";
                    SliderDodgedAlpha.Value = profile.DodgedAlpha;
                    TxtDodgedAlphaValue.Text = $"{Math.Round(profile.DodgedAlpha * 100.0 / 255.0):F0}%";
                    SliderDesaturation.Value = Math.Round(profile.DesaturationAmount * 100.0);
                    TxtDesatValue.Text = $"{Math.Round(profile.DesaturationAmount * 100.0):F0}%";
                    SliderDimming.Value = Math.Round(profile.DimmingAmount * 100.0);
                    TxtDimmingValue.Text = $"{Math.Round(profile.DimmingAmount * 100.0):F0}%";
                    SliderPrivacyBlur.Value = Math.Round(profile.PrivacyBlurAmount * 100.0);
                    TxtPrivacyBlurValue.Text = $"{Math.Round(profile.PrivacyBlurAmount * 100.0):F0}%";
                    if (profile.TargetVolume is { } tv)
                    {
                        SliderTargetVolume.Value = Math.Round(tv * 100.0);
                        TxtTargetVolumeValue.Text = $"{Math.Round(tv * 100.0):F0}%";
                    }
                    else
                    {
                        float liveVol = _coordinator.GetTargetLiveVolume() ?? 1.0f;
                        SliderTargetVolume.Value = Math.Round(liveVol * 100.0);
                        TxtTargetVolumeValue.Text = "原音量";
                    }
                }
                ChkExcludeCapture.IsChecked = profile.ExcludeFromCapture;
            }
            else
            {
                TxtTargetVolumeValue.Text = "原音量";
            }

            // Tab 2: Hotkeys (M2 minor #1: preserve dirty duplicate draft across unrelated RefreshAll events)
            if (!_recordingHotkeyAction.HasValue && !_hasUnsavedDuplicateDraft)
            {
                _draftHotkeys = activeHotkeys.ToList();
            }
            TxtHotkeyPresetStatus.Text = $"当前预设：{FormatPresetName(_coordinator.CurrentSettings.ActiveHotkeyPreset)}";
            RefreshHotkeyRows();

            // Tab 3: Profile & Actions
            ChkBossHideTarget.IsEnabled = attached;
            if (profile is not null)
            {
                string shortKey = profile.ProfileKey.Length > 8 ? profile.ProfileKey[..8] : profile.ProfileKey;
                TxtProfileHeader.Text = $"{profile.ExeFileName}  (Profile #{shortKey})";
                TxtProfileMeta.Text = $"收纳策略：{profile.StowStrategy} · 输入模式：{profile.InputStrategy}（纯 PostMessage 零注入）";
                ChkBossHideTarget.IsChecked = profile.BossKeyHideTargetWindow;
            }
            else
            {
                TxtProfileHeader.Text = "当前未附着游戏";
                TxtProfileMeta.Text = "附着任意 Galgame 后将自动加载并持久化专属配置档（PostMessageOnly 零注入模式）。";
                ChkBossHideTarget.IsChecked = true;
            }
            RefreshGameActionRows();
            RefreshGlossaryRows(profile, attached);
            RefreshSavedProfilesList();

            // Tab 4: OCR, Translation & Disguise
            RefreshOcrAndTranslationTab(profile, attached);

            // Tab 5: Diagnostics
            RefreshDiagnostics();
        }
        finally
        {
            _suppressControlEvents = false;
        }
    }

    private void RefreshHotkeyRows()
    {
        var duplicates = HotkeyConflictDetector.FindDuplicates(_draftHotkeys);
        var dupActions = new HashSet<HotkeyAction>();
        foreach (var c in duplicates)
        {
            dupActions.Add(c.FirstAction);
            dupActions.Add(c.SecondAction);
        }

        var osResults = _coordinator.LastHotkeyResults.ToDictionary(r => r.Binding.Action);
        var borderSubtle = (MediaBrush)Resources["BorderSubtleBrush"];
        var dangerBorder = (MediaBrush)Resources["DangerBorderBrush"];
        var dangerFg = (MediaBrush)Resources["DangerFgBrush"];
        var warnFg = (MediaBrush)Resources["WarningSubtleTextBrush"];
        var successFg = (MediaBrush)Resources["SuccessFgBrush"];
        var mutedFg = (MediaBrush)Resources["TextMutedBrush"];
        var accentFg = (MediaBrush)Resources["AccentBrush"];

        var rows = new List<HotkeyRowItem>(_draftHotkeys.Count);
        var osFailedNames = new List<string>();

        foreach (var b in _draftHotkeys)
        {
            bool isRecording = _recordingHotkeyAction == b.Action;
            bool hasDup = dupActions.Contains(b.Action);
            bool hasOsFail = osResults.TryGetValue(b.Action, out var osRes) && !osRes.Succeeded;
            if (hasOsFail) osFailedNames.Add($"{FormatHotkeyAction(b.Action)} (err {osRes!.Win32Error})");

            string status;
            MediaBrush statusBrush;
            MediaBrush rowBorder = borderSubtle;

            if (isRecording)
            {
                status = "等待按键...";
                statusBrush = accentFg;
                rowBorder = (MediaBrush)Resources["AccentBrush"];
            }
            else if (hasDup)
            {
                status = "重复冲突";
                statusBrush = dangerFg;
                rowBorder = dangerBorder;
            }
            else if (b.VirtualKey == 0)
            {
                status = "未绑定";
                statusBrush = mutedFg;
            }
            else if (hasOsFail)
            {
                status = osRes!.Win32Error == 1409 ? "系统占用(1409)" : $"失败({osRes.Win32Error})";
                statusBrush = warnFg;
                rowBorder = (MediaBrush)Resources["WarningBorderBrush"];
            }
            else
            {
                status = osRes is not null ? "已注册" : "待附着生效";
                statusBrush = osRes is not null ? successFg : mutedFg;
            }

            rows.Add(new HotkeyRowItem(
                Action: b.Action,
                ActionLabel: FormatHotkeyAction(b.Action),
                ChordText: isRecording ? "请按下组合键..." : HotkeyFormatter.Format(b.Modifiers, b.VirtualKey),
                StatusText: status,
                RecordButtonText: isRecording ? "取消录键" : "录键",
                StatusBrush: statusBrush,
                RowBorderBrush: rowBorder));
        }

        HotkeyRowsList.ItemsSource = rows;

        if (_recordingHotkeyAction.HasValue)
        {
            HotkeyBanner.Visibility = Visibility.Visible;
            TxtHotkeyBanner.Text = $"正在录制「{FormatHotkeyAction(_recordingHotkeyAction.Value)}」：请按下组合键（如 Ctrl+Alt+K / Alt+Num1 / Alt+F9），Esc 取消，Backspace 清空。全局热键已暂停，避免误触。";
        }
        else if (duplicates.Count > 0)
        {
            HotkeyBanner.Visibility = Visibility.Visible;
            TxtHotkeyBanner.Text = $"检测到 {duplicates.Count} 处重复按键冲突（已红框高亮），请修改冲突项后再保存注册。";
        }
        else if (osFailedNames.Count > 0)
        {
            HotkeyBanner.Visibility = Visibility.Visible;
            TxtHotkeyBanner.Text = $"以下快捷键与系统或其他应用冲突：{string.Join("、", osFailedNames)}；其余热键仍正常工作，可点击「录键」或切换预设规避。";
        }
        else
        {
            HotkeyBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshGameActionRows()
    {
        var bindings = _coordinator.ActiveProfile?.ActionBindings
            ?? GameEnginePresets.BuildBindings(GameEnginePreset.UniversalAdv);

        var rows = new List<GameActionRowItem>();
        foreach (var act in Enum.GetValues<GameActionType>())
        {
            bindings.TryGetValue(act, out var b);
            b ??= GameActionBinding.Unbound;
            bool rec = _recordingGameAction == act;

            string summary = b.Kind switch
            {
                GameActionInputKind.Key => $"按键: {HotkeyFormatter.FormatVirtualKey(b.VirtualKey)}",
                GameActionInputKind.Wheel => b.WheelDelta > 0 ? $"滚轮向上 (+{b.WheelDelta})" : $"滚轮向下 ({b.WheelDelta})",
                GameActionInputKind.ClientClick => $"点击: ({b.NormalizedX:P0}, {b.NormalizedY:P0})",
                _ => "未绑定",
            };

            rows.Add(new GameActionRowItem(
                act,
                FormatGameAction(act),
                rec ? "请按下单个游戏按键 (Esc 取消)..." : summary,
                rec ? "取消" : "捕获按键"));
        }

        GameActionRowsList.ItemsSource = rows;
        TxtActionRecordHint.Visibility = _recordingGameAction.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (_recordingGameAction.HasValue)
        {
            TxtActionRecordHint.Text = $"正在为「{FormatGameAction(_recordingGameAction.Value)}」捕获目标按键：按下任意键保存（Esc 取消）。";
        }
    }

    private void RefreshDiagnostics()
    {
        string backend = _coordinator.AttachedHost?.Renderer.ActiveBackend.ToString() ?? "未附着";
        var borderless = _coordinator.LastBorderlessStatus;
        string borderlessText = borderless is null
            ? "未探测"
            : $"API={borderless.ApiAvailable}, Auth={borderless.AccessStatus}, SetOk={borderless.PropertySetSucceeded}, Readback={borderless.ReadbackIsBorderRequired}";
        var ocrTel = _coordinator.GetOcrTelemetry();
        TxtDiagSummary.Text = $"渲染后端：{backend} | 去黄框：{borderlessText}\nOCR 统计：Readback={ocrTel.StagingReadbackCount}, Invocations={ocrTel.OcrInvocationCount}, ONNXLoaded={ocrTel.OnnxLoadedInMemory}";
        TxtDiagWarnings.Text = string.IsNullOrWhiteSpace(_coordinator.ActiveWarning)
            ? "当前活动告警：无"
            : $"当前活动告警：{_coordinator.ActiveWarning}";

        var sb = new StringBuilder();
        foreach (var entry in _coordinator.Log.Snapshot().Reverse())
        {
            sb.AppendLine($"[{entry.TimestampUtc:HH:mm:ss}] [{entry.Level}] {entry.Message}");
        }
        TxtDiagLogs.Text = sb.ToString();
    }

    private void OnMainTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == MainTabs)
        {
            CancelPendingRecording(resumeHotkeys: true);
            if (IsLoaded && AmbientBackdrop is not null)
            {
                int idx = Math.Max(0, MainTabs.SelectedIndex);
                AmbientBackdrop.Nudge((idx - 2) * 26, -8 + ((idx % 2) * 14), durationMs: 300);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => MoveTabIndicator(animate: true)));
                if (MainTabs.SelectedItem is TabItem { Content: UIElement tabContent })
                {
                    MotionHelper.PlaySlideFadeIn(tabContent, offsetY: 7, baseMs: 180);
                }
            }
        }
    }

    private void MoveTabIndicator(bool animate)
    {
        if (TabIndicatorPill is null || MainTabs.SelectedItem is not TabItem tab || !tab.IsLoaded) return;
        if (tab.ActualWidth <= 4) return;
        try
        {
            var topLeft = tab.TransformToAncestor(MainTabs).Transform(new System.Windows.Point(0, 0));
            double targetW = Math.Max(20, tab.ActualWidth - 28);
            double targetX = topLeft.X + ((tab.ActualWidth - targetW) / 2.0);
            double targetY = topLeft.Y + tab.ActualHeight - 1.5;
            TabIndicatorShift.Y = targetY;

            if (!animate || !MotionHelper.AnimationsEnabled || TabIndicatorPill.Opacity < 0.05)
            {
                TabIndicatorShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
                TabIndicatorPill.BeginAnimation(WidthProperty, null);
                TabIndicatorShift.X = targetX;
                TabIndicatorPill.Width = targetW;
                TabIndicatorPill.Opacity = 0.95;
            }
            else
            {
                MotionHelper.AnimateDouble(TabIndicatorShift, System.Windows.Media.TranslateTransform.XProperty, targetX, 210);
                MotionHelper.AnimateDouble(TabIndicatorPill, WidthProperty, targetW, 210);
                TabIndicatorPill.Opacity = 0.95;
            }
        }
        catch { }
    }

    private void OnWindowPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (_recordingHotkeyAction.HasValue)
        {
            HandleHotkeyRecordKey(e);
            return;
        }

        if (_recordingGameAction.HasValue)
        {
            HandleGameActionRecordKey(e);
        }
    }

    private void HandleHotkeyRecordKey(WpfKeyEventArgs e)
    {
        e.Handled = true;
        var targetAction = _recordingHotkeyAction!.Value;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            CancelPendingRecording(resumeHotkeys: true);
            return;
        }

        if (key == Key.Back)
        {
            UpdateDraftBinding(targetAction, HotkeyModifiers.None, 0);
            _recordingHotkeyAction = null;
            CommitDraftHotkeysIfConflictFree();
            return;
        }

        if (IsPureModifierKey(key)) return;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return;

        HotkeyModifiers mods = HotkeyModifiers.NoRepeat;
        var wpfMods = Keyboard.Modifiers;
        if (wpfMods.HasFlag(ModifierKeys.Control)) mods |= HotkeyModifiers.Control;
        if (wpfMods.HasFlag(ModifierKeys.Alt)) mods |= HotkeyModifiers.Alt;
        if (wpfMods.HasFlag(ModifierKeys.Shift)) mods |= HotkeyModifiers.Shift;
        if (wpfMods.HasFlag(ModifierKeys.Windows)) mods |= HotkeyModifiers.Win;

        bool isFunctionOrNumpad = (vk >= 0x70 && vk <= 0x87) || (vk >= 0x60 && vk <= 0x6F);
        if ((mods & ~HotkeyModifiers.NoRepeat) == HotkeyModifiers.None && !isFunctionOrNumpad)
        {
            HotkeyBanner.Visibility = Visibility.Visible;
            TxtHotkeyBanner.Text = "为避免误拦正常输入，普通按键请至少搭配一个修饰键（Ctrl / Alt / Shift），或使用 F 键 / 小键盘。";
            return;
        }

        UpdateDraftBinding(targetAction, mods, vk);
        _recordingHotkeyAction = null;
        CommitDraftHotkeysIfConflictFree();
    }

    private void HandleGameActionRecordKey(WpfKeyEventArgs e)
    {
        e.Handled = true;
        var actionType = _recordingGameAction!.Value;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _recordingGameAction = null;
            RefreshGameActionRows();
            return;
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0 || vk > ushort.MaxValue) return;

        _recordingGameAction = null;
        _coordinator.UpdateActiveProfile(p =>
        {
            var next = new Dictionary<GameActionType, GameActionBinding>(p.ActionBindings)
            {
                [actionType] = GameActionBinding.FromKey((ushort)vk),
            };
            return p with { ActionBindings = next };
        });
        TxtFooter.Text = $"已更新「{FormatGameAction(actionType)}」为按键 {HotkeyFormatter.FormatVirtualKey(vk)}。";
        RefreshGameActionRows();
    }

    private void UpdateDraftBinding(HotkeyAction action, HotkeyModifiers mods, uint vk)
    {
        int idx = _draftHotkeys.FindIndex(b => b.Action == action);
        var updated = new HotkeyBinding(action, mods, vk);
        if (idx >= 0) _draftHotkeys[idx] = updated;
        else _draftHotkeys.Add(updated);
    }

    private void CommitDraftHotkeysIfConflictFree()
    {
        var duplicates = HotkeyConflictDetector.FindDuplicates(_draftHotkeys);
        if (duplicates.Count > 0)
        {
            _hasUnsavedDuplicateDraft = true;
            _coordinator.ResumeHotkeysAfterRecording();
            RefreshHotkeyRows();
            return;
        }

        _hasUnsavedDuplicateDraft = false;
        _coordinator.ApplyHotkeySettings(HotkeyPresetKind.Custom, _draftHotkeys);
        TxtFooter.Text = "自定义快捷键已保存并重新注册。";
        RefreshAll();
    }

    private void CancelPendingRecording(bool resumeHotkeys)
    {
        bool wasHotkeyRecording = _recordingHotkeyAction.HasValue;
        _recordingHotkeyAction = null;
        _recordingGameAction = null;
        if (wasHotkeyRecording && resumeHotkeys)
        {
            _coordinator.ResumeHotkeysAfterRecording();
        }
        RefreshHotkeyRows();
        RefreshGameActionRows();
    }

    private void OnCycleThemeClick(object sender, RoutedEventArgs e)
    {
        var mode = ThemeManager.Instance.CycleMode();
        _coordinator.PersistThemeMode(mode);
        HeaderLogo.PlayAccentPulse();
    }

    private void OnSwitchFullVisualClick(object sender, RoutedEventArgs e) => _coordinator.TrySwitchViewMode(OverlayViewMode.FullVisual);
    private void OnSwitchCroppedStripClick(object sender, RoutedEventArgs e) => _coordinator.TrySwitchViewMode(OverlayViewMode.CroppedStrip);
    private void OnSwitchTextDisguiseClick(object sender, RoutedEventArgs e) => _coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise);
    private void OnOpenRoiEditorClick(object sender, RoutedEventArgs e) => _coordinator.RequestOpenRoiCropEditor();
    private void OnClearRoiClick(object sender, RoutedEventArgs e) => _coordinator.ApplyDualRoi(null, null, switchToCroppedStrip: false);
    private void OnAlphaDownClick(object sender, RoutedEventArgs e) => _coordinator.StepNormalOpacity(-10);
    private void OnAlphaUpClick(object sender, RoutedEventArgs e) => _coordinator.StepNormalOpacity(+10);
    private void OnNextCornerClick(object sender, RoutedEventArgs e) => _coordinator.TeleportToNextCorner();
    private void OnNextMonitorClick(object sender, RoutedEventArgs e)
    {
        if (!_coordinator.MoveToNextMonitor())
        {
            TxtFooter.Text = "当前仅检测到单显示器，无需跨屏切换。";
        }
    }

    private void OnNormalAlphaChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtNormalAlphaValue is null) return;
        byte val = (byte)Math.Clamp((int)Math.Round(e.NewValue), 38, 255);
        TxtNormalAlphaValue.Text = $"{Math.Round(val * 100.0 / 255.0):F0}%";
        _coordinator.PreviewVisualSettings(normalAlpha: val);
        ScheduleDebouncedSliderSave();
    }

    private void OnDodgedAlphaChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtDodgedAlphaValue is null) return;
        byte val = (byte)Math.Clamp((int)Math.Round(e.NewValue), 13, 200);
        TxtDodgedAlphaValue.Text = $"{Math.Round(val * 100.0 / 255.0):F0}%";
        _coordinator.PreviewVisualSettings(dodgedAlpha: val);
        ScheduleDebouncedSliderSave();
    }

    private void OnDesaturationChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtDesatValue is null) return;
        float amount = (float)Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
        TxtDesatValue.Text = $"{Math.Round(amount * 100.0):F0}%";
        _coordinator.PreviewVisualSettings(desaturation: amount);
        ScheduleDebouncedSliderSave();
    }

    private void OnDimmingChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtDimmingValue is null) return;
        float amount = (float)Math.Clamp(e.NewValue / 100.0, 0.0, GameProfile.MaxDimmingAmount);
        TxtDimmingValue.Text = $"{Math.Round(amount * 100.0):F0}%";
        _coordinator.PreviewVisualSettings(dimming: amount);
        ScheduleDebouncedSliderSave();
    }

    private void OnPrivacyBlurChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtPrivacyBlurValue is null) return;
        float amount = (float)Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
        TxtPrivacyBlurValue.Text = $"{Math.Round(amount * 100.0):F0}%";
        _coordinator.PreviewVisualSettings(privacyBlur: amount);
        ScheduleDebouncedSliderSave();
    }

    private void OnTargetVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtTargetVolumeValue is null) return;
        float vol = (float)Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
        TxtTargetVolumeValue.Text = $"{Math.Round(vol * 100.0):F0}%";
        _pendingVolumeCommit = vol;
        ScheduleDebouncedSliderSave();
    }

    private void OnResetTargetVolumeClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator?.ActiveProfile is null) return;
        _pendingVolumeCommit = null;
        bool ok = _coordinator.SetTargetVolume(null);
        if (ok || _coordinator.ActiveProfile.TargetVolume is null)
        {
            bool prevSuppress = _suppressControlEvents;
            _suppressControlEvents = true;
            try
            {
                float liveVol = _coordinator.GetTargetLiveVolume() ?? 1.0f;
                SliderTargetVolume.Value = Math.Round(liveVol * 100.0);
                TxtTargetVolumeValue.Text = "原音量";
                BtnResetTargetVolume.IsEnabled = false;
            }
            finally
            {
                _suppressControlEvents = prevSuppress;
            }
            TxtFooter.Text = "已恢复目标游戏原始音量。";
        }
        else
        {
            TxtFooter.Text = "目标游戏音频会话无响应，未能恢复原始音量，请稍后重试。";
        }
    }

    private void ScheduleDebouncedSliderSave()
    {
        _pendingSliderSave = true;
        _sliderSaveDebounce.Stop();
        _sliderSaveDebounce.Start();
    }

    private void FlushPendingSliderSave()
    {
        _sliderSaveDebounce.Stop();
        if (!_pendingSliderSave)
        {
            _pendingVolumeCommit = null;
            return;
        }
        _pendingSliderSave = false;
        if (_coordinator.ActiveProfile is null)
        {
            _pendingVolumeCommit = null;
            return;
        }

        byte normalVal = (byte)Math.Clamp((int)Math.Round(SliderNormalAlpha.Value), 38, 255);
        byte dodgedVal = (byte)Math.Clamp((int)Math.Round(SliderDodgedAlpha.Value), 13, 200);
        float desatVal = (float)Math.Clamp(SliderDesaturation.Value / 100.0, 0.0, 1.0);
        float dimVal = (float)Math.Clamp(SliderDimming.Value / 100.0, 0.0, GameProfile.MaxDimmingAmount);
        float blurVal = (float)Math.Clamp(SliderPrivacyBlur.Value / 100.0, 0.0, 1.0);
        double fontVal = Math.Clamp(Math.Round(SliderDisguiseFontSize.Value * 2.0) / 2.0, 10.0, 22.0);
        double lineVal = Math.Clamp(Math.Round(SliderDisguiseLineHeight.Value * 20.0) / 20.0, 1.0, 2.0);
        byte ocrThreshVal = (byte)Math.Clamp((int)Math.Round(SliderOcrThreshold.Value), 40, 235);

        _coordinator.UpdateActiveProfile(p => p with
        {
            NormalAlpha = normalVal,
            DodgedAlpha = dodgedVal,
            DesaturationAmount = desatVal,
            DimmingAmount = dimVal,
            PrivacyBlurAmount = blurVal,
            DisguiseFontSize = fontVal,
            DisguiseLineHeight = lineVal,
            OcrBinarizeThreshold = ocrThreshVal,
        });

        if (_pendingVolumeCommit is { } pendingVol)
        {
            _pendingVolumeCommit = null;
            if (!_coordinator.SetTargetVolume(pendingVol))
            {
                TxtFooter.Text = "目标游戏音频会话尚未就绪，音量设置未能生效（已回退显示）。";
                RefreshAll();
            }
        }
    }

    private void OnExcludeCaptureChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        bool exclude = ChkExcludeCapture.IsChecked == true;
        _coordinator.UpdateActiveProfile(p => p with { ExcludeFromCapture = exclude });
    }

    private void OnBossHideTargetChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        bool hide = ChkBossHideTarget.IsChecked == true;
        _coordinator.UpdateActiveProfile(p => p with { BossKeyHideTargetWindow = hide });
    }

    private void OnPresetDefaultSafeClick(object sender, RoutedEventArgs e) => ApplyPreset(HotkeyPresetKind.DefaultSafe);
    private void OnPresetNumpadClick(object sender, RoutedEventArgs e) => ApplyPreset(HotkeyPresetKind.Numpad);
    private void OnPresetFunctionKeysClick(object sender, RoutedEventArgs e) => ApplyPreset(HotkeyPresetKind.FunctionKeys);

    private void ApplyPreset(HotkeyPresetKind preset)
    {
        _recordingHotkeyAction = null;
        _hasUnsavedDuplicateDraft = false;
        var list = HotkeyPresets.GetPreset(preset);
        _draftHotkeys = list.ToList();
        _coordinator.ApplyHotkeySettings(preset, list);
        TxtFooter.Text = $"已切换热键预设：{FormatPresetName(preset)}。";
        RefreshAll();
    }

    private void OnRecordHotkeyRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not HotkeyAction action) return;
        if (_recordingHotkeyAction == action)
        {
            CancelPendingRecording(resumeHotkeys: true);
            return;
        }

        _recordingGameAction = null;
        _recordingHotkeyAction = action;
        _coordinator.SuspendHotkeysForRecording();
        RefreshHotkeyRows();
        Focus();
    }

    private void OnClearHotkeyRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not HotkeyAction action) return;
        _recordingHotkeyAction = null;
        UpdateDraftBinding(action, HotkeyModifiers.None, 0);
        CommitDraftHotkeysIfConflictFree();
    }

    private void OnEngineUniversalClick(object sender, RoutedEventArgs e) => ApplyEnginePreset(GameEnginePreset.UniversalAdv);
    private void OnEngineKirikiriClick(object sender, RoutedEventArgs e) => ApplyEnginePreset(GameEnginePreset.KirikiriArtemis);
    private void OnEngineRenPyClick(object sender, RoutedEventArgs e) => ApplyEnginePreset(GameEnginePreset.RenPy);
    private void OnEngineUnityClick(object sender, RoutedEventArgs e) => ApplyEnginePreset(GameEnginePreset.Unity);
    private void OnEngineCatSystem2Click(object sender, RoutedEventArgs e) => ApplyEnginePreset(GameEnginePreset.CatSystem2);

    private void ApplyEnginePreset(GameEnginePreset preset)
    {
        if (_coordinator.ActiveProfile is null) return;
        _coordinator.UpdateActiveProfile(p => p with { ActionBindings = GameEnginePresets.BuildBindings(preset) });
        TxtFooter.Text = $"已套用引擎模板：{preset}。";
        RefreshGameActionRows();
    }

    private void OnCaptureGameActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not GameActionType action || _coordinator.ActiveProfile is null) return;
        _recordingGameAction = _recordingGameAction == action ? null : action;
        RefreshGameActionRows();
        Focus();
    }

    private void OnClearGameActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not WpfButton btn || btn.Tag is not GameActionType action || _coordinator.ActiveProfile is null) return;
        _recordingGameAction = null;
        _coordinator.UpdateActiveProfile(p =>
        {
            var next = new Dictionary<GameActionType, GameActionBinding>(p.ActionBindings)
            {
                [action] = GameActionBinding.Unbound,
            };
            return p with { ActionBindings = next };
        });
        RefreshGameActionRows();
    }

    private void OnRefreshLogsClick(object sender, RoutedEventArgs e) => RefreshDiagnostics();

    private void OnCopyLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            WpfClipboard.SetText(TxtDiagLogs.Text);
            TxtFooter.Text = "已复制脱敏诊断日志到剪贴板。";
        }
        catch { }
    }

    private void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.SaveFileDialog
        {
            Title = "导出脱敏诊断包",
            Filter = "UTF-8 文本报告 (*.txt)|*.txt",
            DefaultExt = "txt",
            FileName = $"ghostgal-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.txt",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            string bundle = _coordinator.BuildSanitizedDiagnosticBundle();
            System.IO.File.WriteAllText(dlg.FileName, bundle, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            TxtFooter.Text = $"已导出脱敏诊断包：{System.IO.Path.GetFileName(dlg.FileName)}（零路径、零密钥）。";
        }
        catch (Exception ex)
        {
            TxtFooter.Text = $"导出诊断包失败：{GhostGal.Core.Diagnostics.PathSanitizer.SanitizeText(ex.Message)}";
        }
    }

    private void RefreshGlossaryRows(GameProfile? profile, bool attached)
    {
        TxtGlossarySource.IsEnabled = attached;
        TxtGlossaryTarget.IsEnabled = attached;
        BtnAddGlossary.IsEnabled = attached;
        var glossary = profile?.Glossary;
        int count = glossary?.Count ?? 0;
        TxtGlossaryHeader.Text = $"角色名 / 专有术语表（{count} 条，自动注入 OpenAI / Ollama 提示词并隔离缓存）";
        if (glossary is null || glossary.Count == 0)
        {
            GlossaryRowsList.ItemsSource = Array.Empty<GlossaryRowItem>();
            return;
        }
        GlossaryRowsList.ItemsSource = glossary
            .OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(k => new GlossaryRowItem(k.Key, k.Value, $"{k.Key}  ⇒  {k.Value}"))
            .ToArray();
    }

    public void PrefillGlossaryEntry(string source, string suggestedTarget)
    {
        MainTabs.SelectedIndex = 2; // Tab 3: 游戏配置与按键映射
        TxtGlossarySource.Text = source ?? string.Empty;
        TxtGlossaryTarget.Text = suggestedTarget ?? string.Empty;
        TxtFooter.Text = "已预填原文术语，请补充固定译名后点击「添加 / 更新」。";
        TxtGlossaryTarget.Focus();
    }

    private void OnGlossaryInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtGlossarySourceHint is not null)
        {
            TxtGlossarySourceHint.Visibility = string.IsNullOrEmpty(TxtGlossarySource.Text) ? Visibility.Visible : Visibility.Collapsed;
        }
        if (TxtGlossaryTargetHint is not null)
        {
            TxtGlossaryTargetHint.Visibility = string.IsNullOrEmpty(TxtGlossaryTarget.Text) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnAddGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator.ActiveProfile is null) return;
        string src = TxtGlossarySource.Text;
        string dst = TxtGlossaryTarget.Text;
        if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst))
        {
            TxtFooter.Text = "请填写原文术语和固定译名后再添加。";
            return;
        }
        bool added = _coordinator.UpsertGlossaryEntry(src, dst);
        if (!added)
        {
            TxtFooter.Text = $"术语表已达上限 ({GameProfile.MaxGlossaryEntries} 条)，未能添加。";
            return;
        }
        TxtGlossarySource.Clear();
        TxtGlossaryTarget.Clear();
        TxtFooter.Text = "术语表已更新（缓存键已自动隔离）。";
    }

    private void OnDeleteGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (sender is WpfButton btn && btn.Tag is string key)
        {
            _coordinator.RemoveGlossaryEntry(key);
            TxtFooter.Text = "已删除术语表条目。";
        }
    }

    private void RefreshSavedProfilesList()
    {
        var profiles = _coordinator.ProfileStore.LoadAll(out _);
        SavedProfilesList.ItemsSource = profiles
            .OrderBy(p => p.ExeFileName, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                string roiBadge = p.DialogueRoi.HasValue ? (p.SpeakerRoi.HasValue ? "双ROI" : "单ROI") : "无ROI";
                int glossCount = p.Glossary?.Count ?? 0;
                string preBadge = p.OcrPreprocessMode == OcrPreprocessMode.None ? string.Empty : $" · {p.OcrPreprocessMode}";
                return new SavedProfileRowItem(p.ProfileKey, p.ExeFileName, $"{roiBadge} · 术语{glossCount}{preBadge}");
            })
            .ToArray();
        BtnExportProfiles.IsEnabled = profiles.Count > 0;
        BtnDeleteProfile.IsEnabled = profiles.Count > 0;
        if (TxtProfilesEmptyHint is not null)
        {
            TxtProfilesEmptyHint.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnExportProfilesClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.SaveFileDialog
        {
            Title = "导出无密钥游戏配置档",
            Filter = "GhostGal 配置档 JSON (*.json)|*.json",
            DefaultExt = "json",
            FileName = $"ghostgal-profiles-{DateTime.Now:yyyyMMdd}.json",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            string json = _coordinator.ExportProfilesJson([]);
            System.IO.File.WriteAllText(dlg.FileName, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            TxtFooter.Text = $"已导出配置档至 {System.IO.Path.GetFileName(dlg.FileName)}（不含任何 API Key）。";
        }
        catch (Exception ex)
        {
            TxtFooter.Text = $"导出配置档失败：{GhostGal.Core.Diagnostics.PathSanitizer.SanitizeText(ex.Message)}";
        }
    }

    private void OnImportProfilesClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Title = "导入 GhostGal 无密钥配置档 JSON",
            Filter = "GhostGal 配置档 JSON (*.json)|*.json",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            string json = System.IO.File.ReadAllText(dlg.FileName, Encoding.UTF8);
            int count = _coordinator.ImportProfilesJson(json);
            TxtFooter.Text = $"已成功导入 {count} 个游戏配置档。";
            RefreshAll();
        }
        catch (Exception ex)
        {
            TxtFooter.Text = $"导入失败：{GhostGal.Core.Diagnostics.PathSanitizer.SanitizeText(ex.Message)}";
        }
    }

    private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (SavedProfilesList.SelectedItem is not SavedProfileRowItem row)
        {
            TxtFooter.Text = "请先在列表中选中一个配置档。";
            return;
        }
        if (_coordinator.ActiveProfile is not null &&
            string.Equals(_coordinator.ActiveProfile.ProfileKey, row.ProfileKey, StringComparison.OrdinalIgnoreCase))
        {
            TxtFooter.Text = "不能删除当前正在附着使用的配置档，请先解绑。";
            return;
        }
        _coordinator.DeleteProfile(row.ProfileKey);
        TxtFooter.Text = $"已删除配置档：{row.ExeFileName}。";
        RefreshSavedProfilesList();
    }

    private void OnEmergencyRestoreClick(object sender, RoutedEventArgs e)
    {
        var report = _coordinator.DetachAndRestore();
        TxtFooter.Text = $"应急还原结果：{report.Summary}";
        RefreshAll();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static bool IsPureModifierKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    private static string FormatPresetName(HotkeyPresetKind preset) =>
        preset switch
        {
            HotkeyPresetKind.Numpad => "小键盘 (Alt+Num)",
            HotkeyPresetKind.FunctionKeys => "F 键 (Alt+F6~F12)",
            HotkeyPresetKind.Custom => "自定义",
            _ => "安全默认 (Ctrl+Alt)",
        };

    private static string FormatHotkeyAction(HotkeyAction action) =>
        action switch
        {
            HotkeyAction.BossKey => "老板键（隐身/恢复）",
            HotkeyAction.ToggleClickThrough => "切换鼠标穿透锁定",
            HotkeyAction.AdvanceNext => "推进下一句对话",
            HotkeyAction.BacklogUp => "滚轮回看（上）",
            HotkeyAction.BacklogDown => "滚轮回看（下）",
            HotkeyAction.EmergencyRestore => "应急全量还原",
            HotkeyAction.ToggleCropStrip => "切换局部对话裁切",
            HotkeyAction.NextCorner => "四角瞬移",
            HotkeyAction.NextMonitor => "切换显示器",
            HotkeyAction.AutoToggle => "Auto 自动推进",
            HotkeyAction.SkipToggle => "Skip 快进",
            HotkeyAction.HideGameUi => "隐藏游戏对话框",
            HotkeyAction.OpacityUp => "增加透明度 (+10%)",
            HotkeyAction.OpacityDown => "降低透明度 (-10%)",
            HotkeyAction.ToggleTextDisguise => "切换文本伪装模式",
            HotkeyAction.PeekVisual => "Peek 闪看原画面",
            HotkeyAction.CycleDisguiseSkin => "循环切换伪装皮肤",
            HotkeyAction.ForceOcrRescan => "强制重扫当前句 (OCR)",
            _ => action.ToString(),
        };

    private static string FormatButtonWithHotkey(string baseText, HotkeyAction action, IReadOnlyList<HotkeyBinding> bindings)
    {
        var binding = bindings.FirstOrDefault(b => b.Action == action);
        if (binding is null || binding.VirtualKey == 0) return baseText;
        return $"{baseText} ({HotkeyFormatter.Format(binding.Modifiers, binding.VirtualKey)})";
    }

    private void RefreshOcrAndTranslationTab(GameProfile? profile, bool attached)
    {
        DisguiseSkinKind skin = profile?.ActiveSkin ?? DisguiseSkinKind.Terminal;
        RadSkinTerminal.IsChecked = skin == DisguiseSkinKind.Terminal;
        RadSkinIde.IsChecked = skin == DisguiseSkinKind.IdeComment;
        RadSkinMinimal.IsChecked = skin == DisguiseSkinKind.MinimalReader;
        RadSkinSpreadsheet.IsChecked = skin == DisguiseSkinKind.SpreadsheetLog;
        RadSkinTerminal.IsEnabled = attached;
        RadSkinIde.IsEnabled = attached;
        RadSkinMinimal.IsEnabled = attached;
        RadSkinSpreadsheet.IsEnabled = attached;

        ChkPeekAutoReturn.IsChecked = profile?.PeekAutoReturnOnClick ?? true;
        ChkPeekAutoReturn.IsEnabled = attached;
        ChkStealthAutoHideButtons.IsChecked = profile?.StealthAutoHideButtons ?? false;
        ChkStealthAutoHideButtons.IsEnabled = attached;

        SliderDisguiseFontSize.IsEnabled = attached;
        SliderDisguiseLineHeight.IsEnabled = attached;
        TxtCustomHeaderTitle.IsEnabled = attached;
        TxtCustomStatusText.IsEnabled = attached;
        BtnSaveDisguiseTitles.IsEnabled = attached;
        BtnResetDisguiseDefaults.IsEnabled = attached;

        if (profile is not null && !_pendingSliderSave)
        {
            SliderDisguiseFontSize.Value = profile.DisguiseFontSize;
            TxtDisguiseFontSizeValue.Text = $"{profile.DisguiseFontSize:F1}px";
            SliderDisguiseLineHeight.Value = profile.DisguiseLineHeight;
            TxtDisguiseLineHeightValue.Text = $"{profile.DisguiseLineHeight:F2}×";
        }
        if (!_hasUnsavedDisguiseTitleDraft)
        {
            TxtCustomHeaderTitle.Text = profile?.CustomDisguiseHeaderTitle ?? string.Empty;
            TxtCustomStatusText.Text = profile?.CustomDisguiseStatusText ?? string.Empty;
        }

        OcrEnginePreference ocrPref = profile?.OcrEnginePreference ?? OcrEnginePreference.WinRtBuiltIn;
        RadOcrWinRt.IsChecked = ocrPref == OcrEnginePreference.WinRtBuiltIn;
        RadOcrOnnx.IsChecked = ocrPref == OcrEnginePreference.OnnxPpOcr;
        RadOcrWinRt.IsEnabled = attached;
        RadOcrOnnx.IsEnabled = attached;

        OcrLanguage lang = profile?.OcrLanguage ?? OcrLanguage.Auto;
        RadLangAuto.IsChecked = lang == OcrLanguage.Auto;
        RadLangZh.IsChecked = lang == OcrLanguage.ZhHans;
        RadLangJa.IsChecked = lang == OcrLanguage.Japanese;
        RadLangEn.IsChecked = lang == OcrLanguage.English;
        RadLangAuto.IsEnabled = attached;
        RadLangZh.IsEnabled = attached;
        RadLangJa.IsEnabled = attached;
        RadLangEn.IsEnabled = attached;

        OcrPreprocessMode preMode = profile?.OcrPreprocessMode ?? OcrPreprocessMode.None;
        RadPreNone.IsChecked = preMode == OcrPreprocessMode.None;
        RadPreContrast.IsChecked = preMode == OcrPreprocessMode.HighContrast;
        RadPreInvert.IsChecked = preMode == OcrPreprocessMode.AutoInvert;
        RadPreBinarize.IsChecked = preMode == OcrPreprocessMode.Binarize;
        RadPreNone.IsEnabled = attached;
        RadPreContrast.IsEnabled = attached;
        RadPreInvert.IsEnabled = attached;
        RadPreBinarize.IsEnabled = attached;
        SliderOcrThreshold.IsEnabled = attached && preMode == OcrPreprocessMode.Binarize;
        if (profile is not null && !_pendingSliderSave)
        {
            SliderOcrThreshold.Value = profile.OcrBinarizeThreshold;
            TxtOcrThresholdValue.Text = profile.OcrBinarizeThreshold.ToString();
        }

        ChkStripOcrSymbols.IsChecked = profile?.StripOcrControlSymbols ?? true;
        ChkStripOcrSymbols.IsEnabled = attached;
        TxtOcrNoiseTerms.IsEnabled = attached;
        BtnSaveOcrNoise.IsEnabled = attached;
        if (!_hasUnsavedOcrNoiseDraft)
        {
            TxtOcrNoiseTerms.Text = profile?.OcrNoiseTerms is { Count: > 0 } noiseList
                ? string.Join(", ", noiseList)
                : string.Empty;
        }

        TxtCacheStats.Text = $"当前游戏持久化译文缓存：{_coordinator.CacheEntryCount} 条 · 本次命中 {_coordinator.CacheHitCount} 次（重启/读档 0ms 秒出，零密钥存储）";
        BtnClearTranslationCache.IsEnabled = attached && _coordinator.CacheEntryCount > 0;

        var installedWinRt = WinRtOcrEngine.GetInstalledLanguageTags();
        TxtWinRtLangs.Text = installedWinRt.Count > 0
            ? $"系统已安装 WinRT OCR 语言包：{string.Join(", ", installedWinRt)}"
            : "系统未检测到 WinRT OCR 语言包：请在 Windows 设置安装，或导入 ONNX PP-OCR 模型。";

        var onnxStatus = _coordinator.OnnxModelManager.GetStatus();
        string memText = _coordinator.IsOnnxLoaded ? "当前已驻留内存" : "当前未驻留内存 (0 MB 额外开销)";
        TxtOnnxStatus.Text = $"ONNX PP-OCR：{onnxStatus.Summary} · {memText}";
        BtnOnnxUnload.IsEnabled = _coordinator.IsOnnxLoaded;

        TranslationMode tMode = profile?.TranslationMode ?? TranslationMode.OriginalOnly;
        RadTransOriginal.IsChecked = tMode == TranslationMode.OriginalOnly;
        RadTransOnly.IsChecked = tMode == TranslationMode.TranslatedOnly;
        RadTransBilingual.IsChecked = tMode == TranslationMode.Bilingual;
        RadTransOriginal.IsEnabled = attached;
        RadTransOnly.IsEnabled = attached;
        RadTransBilingual.IsEnabled = attached;

        var cfg = _coordinator.CurrentSettings.EffectiveTranslationConfig;
        if (!_hasUnsavedTranslationDraft)
        {
            RadProvNone.IsChecked = cfg.Provider == TranslationProviderId.None;
            RadProvOpenAi.IsChecked = cfg.Provider == TranslationProviderId.OpenAiCompatible;
            RadProvDeepL.IsChecked = cfg.Provider == TranslationProviderId.DeepL;
            RadProvOllama.IsChecked = cfg.Provider == TranslationProviderId.Ollama;

            TxtEndpointUrl.Text = cfg.EndpointUrl;
            TxtModelId.Text = cfg.ModelId;
            TxtPromptVersion.Text = cfg.PromptVersion;
            TxtSourceLang.Text = cfg.SourceLang;
            TxtTargetLang.Text = cfg.TargetLang;
            ChkUseContext.IsChecked = cfg.UseContext;
            SliderContextWindow.Value = cfg.ContextWindowSize;
            TxtContextWindowValue.Text = $"{cfg.ContextWindowSize}句";
            TxtCustomSystemPrompt.Text = cfg.CustomSystemPrompt ?? string.Empty;
            SelectFallbackProviderCombo(cfg.FallbackProvider);
            TxtFallbackEndpointUrl.Text = cfg.FallbackEndpointUrl ?? string.Empty;
            TxtFallbackModelId.Text = cfg.FallbackModelId ?? string.Empty;
            UpdateFallbackFieldsEnabled(cfg.FallbackProvider);
        }

        UpdateSecretStatusDisplay(_hasUnsavedTranslationDraft ? GetSelectedTranslationProvider() : cfg.Provider);
    }

    private void UpdateSecretStatusDisplay(TranslationProviderId provider)
    {
        string? secretKey = TranslationSecretKeys.KeyForProvider(provider);
        if (secretKey is null)
        {
            TxtSecretStatus.Text = provider == TranslationProviderId.Ollama ? "本地无需密钥" : "未启用云端翻译";
            PwdApiKey.IsEnabled = false;
            BtnClearApiKey.IsEnabled = false;
            return;
        }

        bool hasKey = _coordinator.SecretStore.HasSecret(secretKey);
        if (provider == TranslationProviderId.DeepL && DeepLProvider.IsCustomEndpoint(TxtEndpointUrl?.Text))
        {
            TxtSecretStatus.Text = hasKey ? "已加密存储 (自定义反代可选)" : "可选密钥（自定义 DeepLX/反代可留空）";
        }
        else
        {
            TxtSecretStatus.Text = hasKey ? "已加密存储 (Windows DPAPI)" : "未配置密钥";
        }
        PwdApiKey.IsEnabled = true;
        BtnClearApiKey.IsEnabled = hasKey;
    }

    private TranslationProviderId GetSelectedTranslationProvider() =>
        RadProvOpenAi.IsChecked == true ? TranslationProviderId.OpenAiCompatible
        : RadProvDeepL.IsChecked == true ? TranslationProviderId.DeepL
        : RadProvOllama.IsChecked == true ? TranslationProviderId.Ollama
        : TranslationProviderId.None;

    private void OnDisguiseSkinChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        DisguiseSkinKind skin = RadSkinIde.IsChecked == true ? DisguiseSkinKind.IdeComment
            : RadSkinMinimal.IsChecked == true ? DisguiseSkinKind.MinimalReader
            : RadSkinSpreadsheet.IsChecked == true ? DisguiseSkinKind.SpreadsheetLog
            : DisguiseSkinKind.Terminal;
        _coordinator.UpdateActiveProfile(p => p with { ActiveSkin = skin });
        TxtFooter.Text = $"已切换伪装皮肤：{skin}。";
    }

    private void OnOcrNoiseTextEdited(object sender, TextChangedEventArgs e)
    {
        if (!_suppressControlEvents) _hasUnsavedOcrNoiseDraft = true;
    }

    private void OnOcrNoiseToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        bool strip = ChkStripOcrSymbols.IsChecked == true;
        _hasUnsavedOcrNoiseDraft = false;
        _coordinator.UpdateOcrNoiseFilter(strip, ParseNoiseTerms(TxtOcrNoiseTerms.Text));
    }

    private void OnSaveOcrNoiseClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator?.ActiveProfile is null) return;
        bool strip = ChkStripOcrSymbols.IsChecked == true;
        var terms = ParseNoiseTerms(TxtOcrNoiseTerms.Text);
        _hasUnsavedOcrNoiseDraft = false;
        _coordinator.UpdateOcrNoiseFilter(strip, terms);
        TxtFooter.Text = $"已更新 OCR 噪声过滤（符号清理={(strip ? "开" : "关")}，自定义剔除词 {terms.Count} 条）。";
    }

    private static List<string> ParseNoiseTerms(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        return raw.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(GameProfile.MaxOcrNoiseTerms)
            .ToList();
    }

    private void OnClearTranslationCacheClick(object sender, RoutedEventArgs e)
    {
        _coordinator.ClearActiveGameTranslationCache();
        TxtFooter.Text = "已清空当前游戏的持久化译文缓存。";
        RefreshAll();
    }

    private void OnPeekAutoReturnChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        bool autoRet = ChkPeekAutoReturn.IsChecked == true;
        _coordinator.UpdateActiveProfile(p => p with { PeekAutoReturnOnClick = autoRet });
    }

    private void OnStealthAutoHideButtonsChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        bool autoHide = ChkStealthAutoHideButtons.IsChecked == true;
        _coordinator.UpdateActiveProfile(p => p with { StealthAutoHideButtons = autoHide });
    }

    private void OnOcrPreprocessChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        OcrPreprocessMode mode = RadPreContrast.IsChecked == true ? OcrPreprocessMode.HighContrast
            : RadPreInvert.IsChecked == true ? OcrPreprocessMode.AutoInvert
            : RadPreBinarize.IsChecked == true ? OcrPreprocessMode.Binarize
            : OcrPreprocessMode.None;
        SliderOcrThreshold.IsEnabled = mode == OcrPreprocessMode.Binarize;
        _coordinator.UpdateActiveProfile(p => p with { OcrPreprocessMode = mode });
    }

    private void OnOcrThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtOcrThresholdValue is null) return;
        byte val = (byte)Math.Clamp((int)Math.Round(e.NewValue), 40, 235);
        TxtOcrThresholdValue.Text = val.ToString();
        ScheduleDebouncedSliderSave();
    }

    private void OnDisguiseFontSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtDisguiseFontSizeValue is null) return;
        double val = Math.Clamp(Math.Round(e.NewValue * 2.0) / 2.0, 10.0, 22.0);
        TxtDisguiseFontSizeValue.Text = $"{val:F1}px";
        _coordinator.PreviewDisguiseTypography(fontSize: val);
        ScheduleDebouncedSliderSave();
    }

    private void OnDisguiseLineHeightChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null || TxtDisguiseLineHeightValue is null) return;
        double val = Math.Clamp(Math.Round(e.NewValue * 20.0) / 20.0, 1.0, 2.0);
        TxtDisguiseLineHeightValue.Text = $"{val:F2}×";
        _coordinator.PreviewDisguiseTypography(lineHeight: val);
        ScheduleDebouncedSliderSave();
    }

    private void OnCustomDisguiseTitleEdited(object sender, TextChangedEventArgs e)
    {
        if (!_suppressControlEvents) _hasUnsavedDisguiseTitleDraft = true;
    }

    private void OnSaveDisguiseTitlesClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator?.ActiveProfile is null) return;
        FlushPendingSliderSave();
        _hasUnsavedDisguiseTitleDraft = false;
        string? header = TxtCustomHeaderTitle.Text;
        string? status = TxtCustomStatusText.Text;
        _coordinator.UpdateActiveProfile(p => p with
        {
            CustomDisguiseHeaderTitle = header,
            CustomDisguiseStatusText = status,
        });
        TxtFooter.Text = "自定义伪装假标题与状态栏已保存。";
        RefreshAll();
    }

    private void OnResetDisguiseDefaultsClick(object sender, RoutedEventArgs e)
    {
        if (_coordinator?.ActiveProfile is null) return;
        _hasUnsavedDisguiseTitleDraft = false;
        _pendingSliderSave = false;
        _sliderSaveDebounce.Stop();
        _coordinator.UpdateActiveProfile(p => p with
        {
            DisguiseFontSize = GameProfile.DefaultDisguiseFontSize,
            DisguiseLineHeight = GameProfile.DefaultDisguiseLineHeight,
            CustomDisguiseHeaderTitle = null,
            CustomDisguiseStatusText = null,
            StealthAutoHideButtons = false,
        });
        TxtFooter.Text = "已恢复当前皮肤默认伪装排版与假标题。";
        RefreshAll();
    }

    private void OnOcrEngineChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        OcrEnginePreference pref = RadOcrOnnx.IsChecked == true ? OcrEnginePreference.OnnxPpOcr : OcrEnginePreference.WinRtBuiltIn;
        _coordinator.UpdateActiveProfile(p => p with { OcrEnginePreference = pref });
        TxtFooter.Text = $"OCR 引擎已切换为：{pref}。";
    }

    private void OnOcrLanguageChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        OcrLanguage lang = RadLangZh.IsChecked == true ? OcrLanguage.ZhHans
            : RadLangJa.IsChecked == true ? OcrLanguage.Japanese
            : RadLangEn.IsChecked == true ? OcrLanguage.English
            : OcrLanguage.Auto;
        _coordinator.UpdateActiveProfile(p => p with { OcrLanguage = lang });
    }

    private void OnOnnxImportOfflineClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择包含 ONNX PP-OCR 模型 (*det*.onnx, *rec*.onnx, *dict*.txt) 的离线目录",
            UseDescriptionForTitle = true,
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        var res = _coordinator.OnnxModelManager.ImportOfflineDirectory(dlg.SelectedPath);
        TxtFooter.Text = res.Message;
        RefreshAll();
    }

    private async void OnOnnxDownloadMirrorsClick(object sender, RoutedEventArgs e)
    {
        if (_onnxDownloadCts is not null) return;
        _onnxDownloadCts = new CancellationTokenSource();
        BtnOnnxDownload.IsEnabled = false;
        BtnOnnxImport.IsEnabled = false;
        TxtFooter.Text = "正在从 ModelScope 主镜像（失败自动回退 GitHub）下载 PP-OCRv5 模型...";
        try
        {
            var progress = new Progress<double>(p => TxtFooter.Text = $"ONNX 模型下载进度：{p:P0}...");
            var res = await _coordinator.OnnxModelManager.DownloadFromMirrorsAsync(progress, _onnxDownloadCts.Token);
            TxtFooter.Text = res.Message;
        }
        finally
        {
            _onnxDownloadCts?.Dispose();
            _onnxDownloadCts = null;
            BtnOnnxDownload.IsEnabled = true;
            BtnOnnxImport.IsEnabled = true;
            RefreshAll();
        }
    }

    private void OnOnnxUnloadNowClick(object sender, RoutedEventArgs e)
    {
        _coordinator.UnloadOnnxModelsNow();
        TxtFooter.Text = "已主动卸载 ONNX 推理会话并释放内存。";
        RefreshAll();
    }

    private void OnTranslationModeChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || _coordinator?.ActiveProfile is null) return;
        TranslationMode mode = RadTransOnly.IsChecked == true ? TranslationMode.TranslatedOnly
            : RadTransBilingual.IsChecked == true ? TranslationMode.Bilingual
            : TranslationMode.OriginalOnly;
        _coordinator.UpdateActiveProfile(p => p with { TranslationMode = mode });
    }

    private void OnTranslationFieldEdited(object sender, TextChangedEventArgs e)
    {
        if (!_suppressControlEvents)
        {
            _hasUnsavedTranslationDraft = true;
            if (ReferenceEquals(sender, TxtEndpointUrl))
            {
                UpdateSecretStatusDisplay(GetSelectedTranslationProvider());
            }
        }
    }

    private void OnTranslationContextToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressControlEvents) _hasUnsavedTranslationDraft = true;
    }

    private void OnTranslationProviderSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents || TxtEndpointUrl is null || TxtModelId is null) return;
        _hasUnsavedTranslationDraft = true;
        var prov = GetSelectedTranslationProvider();
        UpdateSecretStatusDisplay(prov);

        // Offer sensible default endpoint/model when user switches provider from another provider's default.
        string curUrl = TxtEndpointUrl.Text.Trim();
        bool isKnownDefaultUrl =
            string.IsNullOrEmpty(curUrl) ||
            curUrl.Equals("https://api.openai.com/v1/chat/completions", StringComparison.OrdinalIgnoreCase) ||
            curUrl.Equals("https://api-free.deepl.com/v2/translate", StringComparison.OrdinalIgnoreCase) ||
            curUrl.Equals("http://127.0.0.1:11434/api/chat", StringComparison.OrdinalIgnoreCase);

        if (isKnownDefaultUrl)
        {
            TxtEndpointUrl.Text = prov switch
            {
                TranslationProviderId.DeepL => "https://api-free.deepl.com/v2/translate",
                TranslationProviderId.Ollama => "http://127.0.0.1:11434/api/chat",
                _ => "https://api.openai.com/v1/chat/completions",
            };
        }

        string curModel = TxtModelId.Text.Trim();
        bool isKnownDefaultModel =
            string.IsNullOrEmpty(curModel) ||
            curModel.Equals("gpt-4o-mini", StringComparison.OrdinalIgnoreCase) ||
            curModel.Equals("deepl-v2", StringComparison.OrdinalIgnoreCase) ||
            curModel.Equals("qwen2.5:7b", StringComparison.OrdinalIgnoreCase);

        if (isKnownDefaultModel)
        {
            TxtModelId.Text = prov switch
            {
                TranslationProviderId.DeepL => "deepl-v2",
                TranslationProviderId.Ollama => "qwen2.5:7b",
                _ => "gpt-4o-mini",
            };
        }
    }

    private void OnContextWindowChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtContextWindowValue is null) return;
        TxtContextWindowValue.Text = $"{(int)Math.Round(e.NewValue)}句";
        if (!_suppressControlEvents) _hasUnsavedTranslationDraft = true;
    }

    private TranslationProviderId GetSelectedFallbackProvider()
    {
        if (CmbFallbackProvider?.SelectedItem is ComboBoxItem item &&
            item.Tag is string tag &&
            Enum.TryParse<TranslationProviderId>(tag, out var id))
        {
            return id;
        }
        return TranslationProviderId.None;
    }

    private void SelectFallbackProviderCombo(TranslationProviderId provider)
    {
        string targetTag = provider.ToString();
        foreach (var obj in CmbFallbackProvider.Items)
        {
            if (obj is ComboBoxItem item && string.Equals(item.Tag as string, targetTag, StringComparison.Ordinal))
            {
                CmbFallbackProvider.SelectedItem = item;
                return;
            }
        }
        CmbFallbackProvider.SelectedIndex = 0;
    }

    private void UpdateFallbackFieldsEnabled(TranslationProviderId fallback)
    {
        bool enabled = fallback != TranslationProviderId.None;
        TxtFallbackEndpointUrl.IsEnabled = enabled;
        TxtFallbackModelId.IsEnabled = enabled;
    }

    private void OnFallbackProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressControlEvents || TxtFallbackEndpointUrl is null || TxtFallbackModelId is null) return;
        _hasUnsavedTranslationDraft = true;
        var fb = GetSelectedFallbackProvider();
        var primary = GetSelectedTranslationProvider();
        UpdateFallbackFieldsEnabled(fb);
        if (fb != TranslationProviderId.None && fb == primary)
        {
            TxtFooter.Text = "提示：备选回退后端与主后端相同，保存时将自动视为「无回退」。";
        }

        if (fb != TranslationProviderId.None)
        {
            string curUrl = TxtFallbackEndpointUrl.Text.Trim();
            bool isKnownDefaultUrl =
                string.IsNullOrEmpty(curUrl) ||
                curUrl.Equals("https://api.openai.com/v1/chat/completions", StringComparison.OrdinalIgnoreCase) ||
                curUrl.Equals("https://api-free.deepl.com/v2/translate", StringComparison.OrdinalIgnoreCase) ||
                curUrl.Equals("https://api.deepl.com/v2/translate", StringComparison.OrdinalIgnoreCase) ||
                curUrl.Equals("http://127.0.0.1:11434/api/chat", StringComparison.OrdinalIgnoreCase);

            if (isKnownDefaultUrl)
            {
                TxtFallbackEndpointUrl.Text = fb switch
                {
                    TranslationProviderId.DeepL => "https://api-free.deepl.com/v2/translate",
                    TranslationProviderId.Ollama => "http://127.0.0.1:11434/api/chat",
                    _ => "https://api.openai.com/v1/chat/completions",
                };
            }

            string curModel = TxtFallbackModelId.Text.Trim();
            bool isKnownDefaultModel =
                string.IsNullOrEmpty(curModel) ||
                curModel.Equals("gpt-4o-mini", StringComparison.OrdinalIgnoreCase) ||
                curModel.Equals("deepl-v2", StringComparison.OrdinalIgnoreCase) ||
                curModel.Equals("qwen2.5:7b", StringComparison.OrdinalIgnoreCase);

            if (isKnownDefaultModel)
            {
                TxtFallbackModelId.Text = fb switch
                {
                    TranslationProviderId.DeepL => "deepl-v2",
                    TranslationProviderId.Ollama => "qwen2.5:7b",
                    _ => "gpt-4o-mini",
                };
            }
        }
    }

    private TranslationProviderConfig BuildDraftTranslationConfig()
    {
        var cur = _coordinator.CurrentSettings.EffectiveTranslationConfig;
        return new TranslationProviderConfig(
            Provider: GetSelectedTranslationProvider(),
            EndpointUrl: TxtEndpointUrl.Text,
            ModelId: TxtModelId.Text,
            PromptVersion: TxtPromptVersion.Text,
            SourceLang: TxtSourceLang.Text,
            TargetLang: TxtTargetLang.Text,
            ContextWindowSize: (int)Math.Round(SliderContextWindow.Value),
            UseContext: ChkUseContext.IsChecked == true,
            TimeoutMs: cur.TimeoutMs,
            CustomSystemPrompt: TxtCustomSystemPrompt.Text,
            FallbackProvider: GetSelectedFallbackProvider(),
            FallbackEndpointUrl: TxtFallbackEndpointUrl.Text,
            FallbackModelId: TxtFallbackModelId.Text).Normalize();
    }

    private void OnSaveTranslationClick(object sender, RoutedEventArgs e)
    {
        _hasUnsavedTranslationDraft = false;
        var next = BuildDraftTranslationConfig();
        var prov = next.Provider;

        string? newKey = string.IsNullOrWhiteSpace(PwdApiKey.Password) ? null : PwdApiKey.Password.Trim();
        _coordinator.UpdateTranslationConfig(next, newApiKey: newKey, clearApiKey: false);
        PwdApiKey.Clear();
        TxtFooter.Text = newKey is not null
            ? $"翻译配置已保存，API Key 已通过 Windows DPAPI 加密存储。"
            : $"翻译配置已保存（后端：{prov}，回退：{next.FallbackProvider}）。";
        RefreshAll();
    }

    private async void OnTestTranslationClick(object sender, RoutedEventArgs e)
    {
        if (_connTestCts is not null) return;
        var localCts = new CancellationTokenSource();
        _connTestCts = localCts;
        BtnTestTranslation.IsEnabled = false;
        TestResultBanner.Visibility = Visibility.Visible;
        TestResultBanner.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        TxtTranslationTestResult.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
        TxtTranslationTestResult.Text = "正在测试翻译连接...";
        try
        {
            var draft = BuildDraftTranslationConfig();
            string? transientKey = string.IsNullOrWhiteSpace(PwdApiKey.Password) ? null : PwdApiKey.Password.Trim();
            var res = await _coordinator.TestTranslationConnectionAsync(draft, transientKey, localCts.Token);
            if (!IsLoaded) return;
            if (res.Succeeded)
            {
                string fgKey = res.UsedFallback ? "WarningSubtleTextBrush" : "SuccessFgBrush";
                string bdKey = res.UsedFallback ? "WarningBorderBrush" : "SuccessDotBrush";
                TestResultBanner.SetResourceReference(Border.BorderBrushProperty, bdKey);
                TxtTranslationTestResult.SetResourceReference(ForegroundProperty, fgKey);
                string badge = res.UsedFallback ? $"[Fallback] {res.FallbackNote} · " : string.Empty;
                TxtTranslationTestResult.Text = $"✓ {badge}{res.ElapsedMs}ms · 预览：{res.TranslatedPreview}";
            }
            else
            {
                TestResultBanner.SetResourceReference(Border.BorderBrushProperty, "DangerBorderBrush");
                TxtTranslationTestResult.SetResourceReference(ForegroundProperty, "DangerFgBrush");
                TxtTranslationTestResult.Text = $"✗ {res.ElapsedMs}ms · {res.ErrorMessage}";
            }
            MotionHelper.PlaySlideFadeIn(TestResultBanner, offsetY: 5, baseMs: 160);
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) TxtTranslationTestResult.Text = "连接测试已取消。";
        }
        finally
        {
            if (ReferenceEquals(_connTestCts, localCts))
            {
                _connTestCts = null;
            }
            localCts.Dispose();
            if (IsLoaded) BtnTestTranslation.IsEnabled = true;
        }
    }

    private void OnClearApiKeyClick(object sender, RoutedEventArgs e)
    {
        var prov = GetSelectedTranslationProvider();
        _coordinator.ClearTranslationSecret(prov);
        PwdApiKey.Clear();
        TxtFooter.Text = $"已清除 {prov} 的 DPAPI 加密密钥（未改动已保存的翻译后端配置）。";
        UpdateSecretStatusDisplay(prov);
    }

    private static string FormatGameAction(GameActionType action) =>
        action switch
        {
            GameActionType.Next => "推进下一句 (Next)",
            GameActionType.Auto => "自动阅读 (Auto)",
            GameActionType.Skip => "快进跳过 (Skip)",
            GameActionType.BacklogUp => "回看上一条 (BacklogUp)",
            GameActionType.BacklogDown => "回看下一条 (BacklogDown)",
            GameActionType.HideGameUi => "隐藏界面 (HideGameUi)",
            GameActionType.BossPauseKey => "老板键前补发暂停键",
            _ => action.ToString(),
        };
}
