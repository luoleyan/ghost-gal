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

public sealed record RoiCropResult(NormalizedRect Roi, bool IsSpeakerRoi);

/// <summary>
/// Transient zero-readback live adorner window placed directly over the D3D11 stage so users can drag-select
/// a dialogue or speaker ROI directly on top of the live GPU projection without CPU pixel readbacks.
/// </summary>
public partial class RoiCropEditorWindow : Window
{
    private readonly PixelRect _stageScreenRect;
    private readonly PixelSize _stageSize;
    private readonly PixelSize _capturedFrameSize;
    private readonly NormalizedRect? _initialRoi;

    private bool _isDragging;
    private WpfPoint _dragStartDip;
    private WpfRect _currentSelectionDip = WpfRect.Empty;
    private NormalizedRect? _validatedRoi;
    private bool _completionRaised;

    public RoiCropResult? Result { get; private set; }
    public event Action<RoiCropResult?>? Completed;

    public RoiCropEditorWindow(
        PixelRect stageScreenRect,
        PixelSize stageSize,
        PixelSize capturedFrameSize,
        NormalizedRect? existingDialogueRoi = null)
    {
        InitializeComponent();

        _stageScreenRect = stageScreenRect;
        _stageSize = new PixelSize(Math.Max(1, stageSize.Width), Math.Max(1, stageSize.Height));
        _capturedFrameSize = new PixelSize(Math.Max(1, capturedFrameSize.Width), Math.Max(1, capturedFrameSize.Height));
        _initialRoi = existingDialogueRoi;

        ThemeManager.Instance.ApplyToResourceDictionary(Resources, micaBackdropEnabled: false);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateScrimAndVisuals();
        Closed += OnClosed;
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
        if (_initialRoi.HasValue)
        {
            ApplyPreset(_initialRoi.Value);
        }
        else
        {
            UpdateScrimAndVisuals();
        }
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
        else if (e.Key == Key.Enter && _validatedRoi.HasValue)
        {
            CommitAndClose(isSpeakerRoi: false);
            e.Handled = true;
        }
    }

    private void OnCanvasMouseDown(object sender, WpfMouseButtonEventArgs e)
    {
        _isDragging = true;
        _dragStartDip = e.GetPosition(SelectionCanvas);
        _currentSelectionDip = new WpfRect(_dragStartDip, _dragStartDip);
        SelectionCanvas.CaptureMouse();
        EvaluateSelectionAndRefresh(showValidationHint: false);
    }

    private void OnCanvasMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (!_isDragging) return;
        WpfPoint current = ClampToCanvas(e.GetPosition(SelectionCanvas));
        _currentSelectionDip = new WpfRect(_dragStartDip, current);
        EvaluateSelectionAndRefresh(showValidationHint: false);
    }

    private void OnCanvasMouseUp(object sender, WpfMouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        SelectionCanvas.ReleaseMouseCapture();
        WpfPoint current = ClampToCanvas(e.GetPosition(SelectionCanvas));
        _currentSelectionDip = new WpfRect(_dragStartDip, current);
        EvaluateSelectionAndRefresh(showValidationHint: true);
    }

    private void OnPresetBottom25Click(object sender, RoutedEventArgs e) =>
        ApplyPreset(new NormalizedRect(0.04, 0.72, 0.92, 0.25));

    private void OnPresetBottom30Click(object sender, RoutedEventArgs e) =>
        ApplyPreset(new NormalizedRect(0.04, 0.67, 0.92, 0.30));

    private void OnPresetCenter80Click(object sender, RoutedEventArgs e) =>
        ApplyPreset(new NormalizedRect(0.10, 0.72, 0.80, 0.25));

    private void OnConfirmDialogueClick(object sender, RoutedEventArgs e) =>
        CommitAndClose(isSpeakerRoi: false);

    private void OnConfirmSpeakerClick(object sender, RoutedEventArgs e) =>
        CommitAndClose(isSpeakerRoi: true);

    private void OnCancelClick(object sender, RoutedEventArgs e) =>
        CancelAndClose();

    private void ApplyPreset(NormalizedRect roi)
    {
        _validatedRoi = roi;
        _currentSelectionDip = ProjectNormalizedRoiToCanvasDip(roi);
        SetHint(null);
        ConfirmDialogueButton.IsEnabled = true;
        ConfirmSpeakerButton.IsEnabled = true;
        UpdateScrimAndVisuals();
    }

    private void EvaluateSelectionAndRefresh(bool showValidationHint)
    {
        double canvasW = Math.Max(1.0, SelectionCanvas.ActualWidth);
        double canvasH = Math.Max(1.0, SelectionCanvas.ActualHeight);

        double scaleX = _stageSize.Width / canvasW;
        double scaleY = _stageSize.Height / canvasH;

        var pixelRect = new PixelRect(
            (int)Math.Round(_currentSelectionDip.Left * scaleX),
            (int)Math.Round(_currentSelectionDip.Top * scaleY),
            (int)Math.Round(_currentSelectionDip.Right * scaleX),
            (int)Math.Round(_currentSelectionDip.Bottom * scaleY));

        _validatedRoi = CoordinateMapper.MapStageSelectionToNormalizedCrop(
            pixelRect,
            _stageSize,
            _capturedFrameSize,
            minRatio: 0.02);

        bool valid = _validatedRoi.HasValue;
        ConfirmDialogueButton.IsEnabled = valid;
        ConfirmSpeakerButton.IsEnabled = valid;

        if (!valid && showValidationHint)
        {
            SetHint("选区过小（< 2%）或仅落在黑边区域内，请在游戏画面有效区域重新拖选，或点击上方快捷预设。");
        }
        else if (valid)
        {
            SetHint(null);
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
        double w = Math.Max(1.0, RootGrid.ActualWidth);
        double h = Math.Max(1.0, RootGrid.ActualHeight);
        var fullGeom = new RectangleGeometry(new WpfRect(0, 0, w, h));

        if (!_currentSelectionDip.IsEmpty && _currentSelectionDip.Width >= 2 && _currentSelectionDip.Height >= 2)
        {
            var holeGeom = new RectangleGeometry(_currentSelectionDip);
            ScrimPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, fullGeom, holeGeom);

            SelectionBorder.Visibility = Visibility.Visible;
            Canvas.SetLeft(SelectionBorder, _currentSelectionDip.Left);
            Canvas.SetTop(SelectionBorder, _currentSelectionDip.Top);
            SelectionBorder.Width = _currentSelectionDip.Width;
            SelectionBorder.Height = _currentSelectionDip.Height;

            if (_validatedRoi.HasValue)
            {
                var r = _validatedRoi.Value;
                int srcW = (int)Math.Round(r.Width * _capturedFrameSize.Width);
                int srcH = (int)Math.Round(r.Height * _capturedFrameSize.Height);
                DimensionBadgeText.Text = $"{srcW}×{srcH}  ({r.Width * 100:F0}% × {r.Height * 100:F0}%)";
            }
            else
            {
                DimensionBadgeText.Text = "无效选区";
            }

            DimensionBadge.Visibility = Visibility.Visible;
            double badgeLeft = Math.Clamp(_currentSelectionDip.Left, 8, Math.Max(8, w - 180));
            double badgeTop = _currentSelectionDip.Top >= 28 ? _currentSelectionDip.Top - 24 : _currentSelectionDip.Bottom + 6;
            Canvas.SetLeft(DimensionBadge, badgeLeft);
            Canvas.SetTop(DimensionBadge, Math.Clamp(badgeTop, 8, Math.Max(8, h - 26)));
        }
        else
        {
            ScrimPath.Data = fullGeom;
            SelectionBorder.Visibility = Visibility.Collapsed;
            DimensionBadge.Visibility = Visibility.Collapsed;
        }
    }

    private WpfPoint ClampToCanvas(WpfPoint pt) =>
        new(
            Math.Clamp(pt.X, 0.0, Math.Max(0.0, SelectionCanvas.ActualWidth)),
            Math.Clamp(pt.Y, 0.0, Math.Max(0.0, SelectionCanvas.ActualHeight)));

    private void SetHint(string? message)
    {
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

    private void CommitAndClose(bool isSpeakerRoi)
    {
        if (!_validatedRoi.HasValue) return;
        Result = new RoiCropResult(_validatedRoi.Value, isSpeakerRoi);
        Close();
    }

    private void CancelAndClose()
    {
        Result = null;
        Close();
    }
}
