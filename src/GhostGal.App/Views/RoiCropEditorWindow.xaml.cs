using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GhostGal.App.Theming;
using GhostGal.Core.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;

namespace GhostGal.App.Views;

public enum RoiEditTarget
{
    Dialogue = 0,
    Speaker = 1,
}

public sealed record DualRoiCropResult(NormalizedRect? DialogueRoi, NormalizedRect? SpeakerRoi);

/// <summary>
/// Transient zero-readback live dual-ROI adorner placed directly over the D3D11 stage so users can view,
/// drag-select, and refine both Dialogue ROI and optional Speaker ROI simultaneously in one session.
/// </summary>
public partial class RoiCropEditorWindow : Window
{
    private readonly PixelRect _stageScreenRect;
    private readonly PixelSize _stageSize;
    private readonly PixelSize _capturedFrameSize;

    private RoiEditTarget _activeTarget = RoiEditTarget.Dialogue;
    private NormalizedRect? _dialogueRoi;
    private NormalizedRect? _speakerRoi;
    private bool _isDragging;
    private bool _dragPreviewValid = true;
    private WpfPoint _dragStartDip;
    private WpfRect _dragPreviewDip = WpfRect.Empty;
    private bool _suppressRadioEvents;
    private bool _completionRaised;

    public RoiEditTarget ActiveEditTarget => _activeTarget;
    public NormalizedRect? CurrentDialogueRoi => _dialogueRoi;
    public NormalizedRect? CurrentSpeakerRoi => _speakerRoi;
    public DualRoiCropResult? Result { get; private set; }
    public event Action<DualRoiCropResult?>? Completed;

    public RoiCropEditorWindow(
        PixelRect stageScreenRect,
        PixelSize stageSize,
        PixelSize capturedFrameSize,
        NormalizedRect? existingDialogueRoi = null,
        NormalizedRect? existingSpeakerRoi = null)
    {
        _suppressRadioEvents = true;
        InitializeComponent();
        _suppressRadioEvents = false;

        _stageScreenRect = stageScreenRect;
        _stageSize = new PixelSize(Math.Max(1, stageSize.Width), Math.Max(1, stageSize.Height));
        _capturedFrameSize = new PixelSize(Math.Max(1, capturedFrameSize.Width), Math.Max(1, capturedFrameSize.Height));
        _dialogueRoi = existingDialogueRoi;
        _speakerRoi = existingSpeakerRoi;

        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: false);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateScrimAndVisuals();
        Closed += OnClosed;
    }

    public void SetActiveEditTarget(RoiEditTarget target)
    {
        _activeTarget = target;
        _suppressRadioEvents = true;
        try
        {
            if (RadTargetDialogue is not null) RadTargetDialogue.IsChecked = target == RoiEditTarget.Dialogue;
            if (RadTargetSpeaker is not null) RadTargetSpeaker.IsChecked = target == RoiEditTarget.Speaker;
        }
        finally
        {
            _suppressRadioEvents = false;
        }

        if (DialoguePresetPanel is not null)
        {
            DialoguePresetPanel.Visibility = target == RoiEditTarget.Dialogue ? Visibility.Visible : Visibility.Collapsed;
        }
        if (SpeakerPresetPanel is not null)
        {
            SpeakerPresetPanel.Visibility = target == RoiEditTarget.Speaker ? Visibility.Visible : Visibility.Collapsed;
        }

        UpdateActionButtonsAndVisuals();
    }

    public void ApplyPresetForActiveTarget(NormalizedRect roi)
    {
        if (_activeTarget == RoiEditTarget.Speaker)
        {
            _speakerRoi = roi;
        }
        else
        {
            _dialogueRoi = roi;
        }

        SetHint(null);
        UpdateActionButtonsAndVisuals();
    }

    public void ClearSpeakerRoi()
    {
        _speakerRoi = null;
        SetHint(null);
        UpdateActionButtonsAndVisuals();
    }

    public bool TryCommit()
    {
        if (!_dialogueRoi.HasValue)
        {
            SetHint("请先框选或选择预设来设置主对话区 ROI（角色名 ROI 可选）。");
            return false;
        }

        Result = new DualRoiCropResult(_dialogueRoi, _speakerRoi);
        Close();
        return true;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != nint.Zero)
        {
            PInvoke.SetWindowPos(
                new HWND(hwnd),
                new HWND((nint)(-1)), // HWND_TOPMOST
                _stageScreenRect.Left,
                _stageScreenRect.Top,
                Math.Max(64, _stageScreenRect.Width),
                Math.Max(64, _stageScreenRect.Height),
                SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SetActiveEditTarget(RoiEditTarget.Dialogue);
        UpdateActionButtonsAndVisuals();
        Focus();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (!_completionRaised)
        {
            _completionRaised = true;
            Completed?.Invoke(Result);
        }
    }

    private void OnWindowKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelAndClose();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            TryCommit();
            e.Handled = true;
        }
        else if (e.Key is Key.D1 or Key.NumPad1)
        {
            SetActiveEditTarget(RoiEditTarget.Dialogue);
            e.Handled = true;
        }
        else if (e.Key is Key.D2 or Key.NumPad2)
        {
            SetActiveEditTarget(RoiEditTarget.Speaker);
            e.Handled = true;
        }
    }

    private void OnTargetModeChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressRadioEvents) return;
        SetActiveEditTarget(RadTargetSpeaker.IsChecked == true ? RoiEditTarget.Speaker : RoiEditTarget.Dialogue);
    }

    private void OnCanvasMouseDown(object sender, WpfMouseButtonEventArgs e)
    {
        _isDragging = true;
        _dragPreviewValid = false;
        _dragStartDip = ClampToCanvas(e.GetPosition(SelectionCanvas));
        _dragPreviewDip = new WpfRect(_dragStartDip, _dragStartDip);
        SelectionCanvas.CaptureMouse();
        UpdateScrimAndVisuals();
    }

    private void OnCanvasMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDragging) return;
        WpfPoint current = ClampToCanvas(e.GetPosition(SelectionCanvas));
        _dragPreviewDip = new WpfRect(_dragStartDip, current);
        EvaluateDragSelection(showValidationHint: false);
    }

    private void OnCanvasMouseUp(object sender, WpfMouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        SelectionCanvas.ReleaseMouseCapture();
        WpfPoint current = ClampToCanvas(e.GetPosition(SelectionCanvas));
        _dragPreviewDip = new WpfRect(_dragStartDip, current);
        EvaluateDragSelection(showValidationHint: true);
        _dragPreviewDip = WpfRect.Empty;
        UpdateActionButtonsAndVisuals();
    }

    private void OnPresetBottom25Click(object sender, RoutedEventArgs e) =>
        ApplyPresetForActiveTarget(new NormalizedRect(0.04, 0.72, 0.92, 0.25));

    private void OnPresetBottom30Click(object sender, RoutedEventArgs e) =>
        ApplyPresetForActiveTarget(new NormalizedRect(0.04, 0.67, 0.92, 0.30));

    private void OnPresetCenter80Click(object sender, RoutedEventArgs e) =>
        ApplyPresetForActiveTarget(new NormalizedRect(0.10, 0.72, 0.80, 0.25));

    private void OnPresetSpeakerTopLeftClick(object sender, RoutedEventArgs e)
    {
        double dlgTop = _dialogueRoi?.Y ?? 0.72;
        double dlgLeft = _dialogueRoi?.X ?? 0.04;
        double h = 0.08;
        double y = Math.Clamp(dlgTop - h - 0.01, 0.02, 0.90);
        ApplyPresetForActiveTarget(new NormalizedRect(Math.Clamp(dlgLeft, 0.02, 0.70), y, 0.24, h));
    }

    private void OnPresetSpeakerCenterClick(object sender, RoutedEventArgs e)
    {
        double dlgTop = _dialogueRoi?.Y ?? 0.72;
        double h = 0.08;
        double y = Math.Clamp(dlgTop - h - 0.01, 0.02, 0.90);
        ApplyPresetForActiveTarget(new NormalizedRect(0.35, y, 0.30, h));
    }

    private void OnClearSpeakerClick(object sender, RoutedEventArgs e) => ClearSpeakerRoi();

    private void OnConfirmClick(object sender, RoutedEventArgs e) => TryCommit();

    private void OnCancelClick(object sender, RoutedEventArgs e) => CancelAndClose();

    private void EvaluateDragSelection(bool showValidationHint)
    {
        double canvasW = Math.Max(1.0, SelectionCanvas.ActualWidth);
        double canvasH = Math.Max(1.0, SelectionCanvas.ActualHeight);

        double scaleX = _stageSize.Width / canvasW;
        double scaleY = _stageSize.Height / canvasH;

        var pixelRect = new PixelRect(
            (int)Math.Round(_dragPreviewDip.Left * scaleX),
            (int)Math.Round(_dragPreviewDip.Top * scaleY),
            (int)Math.Round(_dragPreviewDip.Right * scaleX),
            (int)Math.Round(_dragPreviewDip.Bottom * scaleY));

        var validated = CoordinateMapper.MapStageSelectionToNormalizedCrop(
            pixelRect,
            _stageSize,
            _capturedFrameSize,
            minRatio: 0.02);

        _dragPreviewValid = validated.HasValue;
        if (validated.HasValue)
        {
            if (_activeTarget == RoiEditTarget.Speaker)
            {
                _speakerRoi = validated.Value;
            }
            else
            {
                _dialogueRoi = validated.Value;
            }
            SetHint(null);
        }
        else if (showValidationHint)
        {
            SetHint("选区过小（< 2%）或仅落在黑边区域内，请在游戏画面有效区域重新拖选，或点击上方快捷预设。");
        }

        UpdateActionButtonsAndVisuals();
    }

    private void UpdateActionButtonsAndVisuals()
    {
        if (ConfirmButton is not null)
        {
            ConfirmButton.IsEnabled = _dialogueRoi.HasValue;
        }
        if (ClearSpeakerButton is not null)
        {
            ClearSpeakerButton.IsEnabled = _speakerRoi.HasValue;
        }
        UpdateScrimAndVisuals();
    }

    private WpfRect ProjectNormalizedRoiToCanvasDip(NormalizedRect roi)
    {
        double canvasW = Math.Max(1.0, SelectionCanvas.ActualWidth);
        double canvasH = Math.Max(1.0, SelectionCanvas.ActualHeight);

        var (scaleX, scaleY, offsetX, offsetY) = CoordinateMapper.ComputeAspectFitNormalized(
            _stageSize,
            _capturedFrameSize,
            cropRect: null);

        double leftFrac = offsetX + (roi.X * scaleX);
        double topFrac = offsetY + (roi.Y * scaleY);
        double wFrac = roi.Width * scaleX;
        double hFrac = roi.Height * scaleY;

        return new WpfRect(leftFrac * canvasW, topFrac * canvasH, wFrac * canvasW, hFrac * canvasH);
    }

    private void UpdateScrimAndVisuals()
    {
        if (RootGrid is null || ScrimPath is null) return;

        double w = Math.Max(1.0, RootGrid.ActualWidth);
        double h = Math.Max(1.0, RootGrid.ActualHeight);
        Geometry scrimGeom = new RectangleGeometry(new WpfRect(0, 0, w, h));

        WpfRect dlgDip = _isDragging && _activeTarget == RoiEditTarget.Dialogue && !_dragPreviewDip.IsEmpty
            ? _dragPreviewDip
            : (_dialogueRoi.HasValue ? ProjectNormalizedRoiToCanvasDip(_dialogueRoi.Value) : WpfRect.Empty);

        WpfRect spkDip = _isDragging && _activeTarget == RoiEditTarget.Speaker && !_dragPreviewDip.IsEmpty
            ? _dragPreviewDip
            : (_speakerRoi.HasValue ? ProjectNormalizedRoiToCanvasDip(_speakerRoi.Value) : WpfRect.Empty);

        WpfRect spkBadgeRect = WpfRect.Empty;
        if (!spkDip.IsEmpty && spkDip.Width >= 2 && spkDip.Height >= 2)
        {
            scrimGeom = new CombinedGeometry(GeometryCombineMode.Exclude, scrimGeom, new RectangleGeometry(spkDip));
            bool spkDraggingInvalid = _isDragging && _activeTarget == RoiEditTarget.Speaker && !_dragPreviewValid;
            spkBadgeRect = PositionBoxAndBadge(
                SpeakerBorder, SpeakerBadge, SpeakerBadgeText,
                spkDip, spkDraggingInvalid ? null : _speakerRoi, "角色名",
                isActive: _activeTarget == RoiEditTarget.Speaker,
                preferRightAlign: false,
                avoidRectA: WpfRect.Empty,
                avoidRectB: WpfRect.Empty,
                w, h);
        }
        else
        {
            SpeakerBorder.Visibility = Visibility.Collapsed;
            SpeakerBadge.Visibility = Visibility.Collapsed;
        }

        if (!dlgDip.IsEmpty && dlgDip.Width >= 2 && dlgDip.Height >= 2)
        {
            scrimGeom = new CombinedGeometry(GeometryCombineMode.Exclude, scrimGeom, new RectangleGeometry(dlgDip));
            bool dlgDraggingInvalid = _isDragging && _activeTarget == RoiEditTarget.Dialogue && !_dragPreviewValid;
            // Right-align Dialogue badge & actively avoid colliding with SpeakerBorder / SpeakerBadge!
            PositionBoxAndBadge(
                DialogueBorder, DialogueBadge, DialogueBadgeText,
                dlgDip, dlgDraggingInvalid ? null : _dialogueRoi, "对话区",
                isActive: _activeTarget == RoiEditTarget.Dialogue,
                preferRightAlign: !spkDip.IsEmpty,
                avoidRectA: spkDip,
                avoidRectB: spkBadgeRect,
                w, h);
        }
        else
        {
            DialogueBorder.Visibility = Visibility.Collapsed;
            DialogueBadge.Visibility = Visibility.Collapsed;
        }

        ScrimPath.Data = scrimGeom;
    }

    private WpfRect PositionBoxAndBadge(
        Border border,
        Border badge,
        TextBlock badgeText,
        WpfRect dipRect,
        NormalizedRect? normalized,
        string label,
        bool isActive,
        bool preferRightAlign,
        WpfRect avoidRectA,
        WpfRect avoidRectB,
        double canvasW,
        double canvasH)
    {
        border.Visibility = Visibility.Visible;
        border.BorderThickness = isActive ? new Thickness(2.5) : new Thickness(1.5);
        border.Opacity = isActive ? 1.0 : 0.82;
        Canvas.SetLeft(border, dipRect.Left);
        Canvas.SetTop(border, dipRect.Top);
        border.Width = dipRect.Width;
        border.Height = dipRect.Height;

        if (normalized.HasValue)
        {
            var r = normalized.Value;
            int srcW = (int)Math.Round(r.Width * _capturedFrameSize.Width);
            int srcH = (int)Math.Round(r.Height * _capturedFrameSize.Height);
            badgeText.Text = $"{label} {srcW}×{srcH} ({r.Width * 100:F0}%×{r.Height * 100:F0}%)";
        }
        else
        {
            badgeText.Text = $"{label} (选区过小 < 2%)";
        }

        badge.Visibility = Visibility.Visible;
        badge.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double badgeW = Math.Max(130, badge.DesiredSize.Width);
        double badgeH = Math.Max(20, badge.DesiredSize.Height);

        double preferredLeft = preferRightAlign
            ? Math.Clamp(dipRect.Right - badgeW, 8, Math.Max(8, canvasW - badgeW - 8))
            : Math.Clamp(dipRect.Left, 8, Math.Max(8, canvasW - badgeW - 8));
        double topAbove = dipRect.Top >= badgeH + 6 ? dipRect.Top - badgeH - 4 : dipRect.Bottom + 4;
        double candidateTop = Math.Clamp(topAbove, 8, Math.Max(8, canvasH - badgeH - 6));

        var candidate = new WpfRect(preferredLeft, candidateTop, badgeW, badgeH);
        if (IntersectsNonEmpty(candidate, avoidRectA) || IntersectsNonEmpty(candidate, avoidRectB))
        {
            // Fallback: place neatly inside bottom-right of the box or below it so boxes never overlap!
            double insideBottomTop = Math.Clamp(dipRect.Bottom - badgeH - 4, 8, Math.Max(8, canvasH - badgeH - 6));
            candidate = new WpfRect(preferredLeft, insideBottomTop, badgeW, badgeH);
        }

        Canvas.SetLeft(badge, candidate.Left);
        Canvas.SetTop(badge, candidate.Top);
        return candidate;
    }

    private static bool IntersectsNonEmpty(WpfRect a, WpfRect b) =>
        !a.IsEmpty && !b.IsEmpty && a.IntersectsWith(b);

    private WpfPoint ClampToCanvas(WpfPoint pt) =>
        new(
            Math.Clamp(pt.X, 0.0, Math.Max(0.0, SelectionCanvas.ActualWidth)),
            Math.Clamp(pt.Y, 0.0, Math.Max(0.0, SelectionCanvas.ActualHeight)));

    private void SetHint(string? message)
    {
        if (HintBanner is null || HintText is null) return;
        if (string.IsNullOrWhiteSpace(message))
        {
            HintBanner.Visibility = Visibility.Collapsed;
            HintText.Text = string.Empty;
        }
        else
        {
            HintText.Text = message;
            HintBanner.Visibility = Visibility.Visible;
        }
    }

    private void CancelAndClose()
    {
        Result = null;
        Close();
    }
}
