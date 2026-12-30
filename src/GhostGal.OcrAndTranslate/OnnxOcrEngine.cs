using System.Diagnostics;
using System.Text;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GhostGal.OcrAndTranslate;

/// <summary>
/// Strictly lazy-loaded ONNX PP-OCRv5/v4 engine using pure-C# Span preprocessing (zero OpenCV)
/// and an automatic 60-second idle unload timer so Layer 1 visual modes incur 0 MB ONNX overhead.
/// </summary>
public sealed class OnnxOcrEngine : IOcrEngine, IDisposable
{
    private const int RecTargetHeight = 48;

    private readonly OnnxModelManager _modelManager;
    private readonly TimeSpan _idleUnloadDelay;
    private readonly object _lock = new();

    private InferenceSession? _detSession;
    private InferenceSession? _recSession;
    private string[]? _dictionary;
    private Timer? _idleTimer;
    private bool _disposed;

    public string Name => "ONNX-PP-OCR";
    public bool IsLoaded { get { lock (_lock) return _detSession is not null && _recSession is not null; } }
    public bool IsIdleUnloadScheduled { get { lock (_lock) return _idleTimer is not null; } }

    public OnnxOcrEngine(OnnxModelManager modelManager, TimeSpan? idleUnloadDelay = null)
    {
        _modelManager = modelManager ?? throw new ArgumentNullException(nameof(modelManager));
        _idleUnloadDelay = idleUnloadDelay ?? TimeSpan.FromSeconds(60);
    }

    public Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct) =>
        Task.Run(() => RecognizeSync(bitmap, ct), ct);

    public void ScheduleIdleUnload()
    {
        lock (_lock)
        {
            if (_disposed || (_detSession is null && _recSession is null)) return;
            _idleTimer?.Dispose();
            _idleTimer = new Timer(_ => UnloadNow(), null, _idleUnloadDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public void CancelIdleUnload()
    {
        lock (_lock)
        {
            _idleTimer?.Dispose();
            _idleTimer = null;
        }
    }

    public void UnloadNow()
    {
        bool hadSessions = false;
        lock (_lock)
        {
            _idleTimer?.Dispose();
            _idleTimer = null;

            if (_detSession is not null)
            {
                _detSession.Dispose();
                _detSession = null;
                hadSessions = true;
            }
            if (_recSession is not null)
            {
                _recSession.Dispose();
                _recSession = null;
                hadSessions = true;
            }
            _dictionary = null;
        }

        if (hadSessions)
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        }
    }

    private OcrRecognitionResult RecognizeSync(RoiFrameBitmap bitmap, CancellationToken ct)
    {
        if (bitmap is null || bitmap.Width < 4 || bitmap.Height < 4 || bitmap.BgraPixels.Length < bitmap.Stride * bitmap.Height)
        {
            return new OcrRecognitionResult(false, string.Empty, 0, Name, "无效的 ROI 图像尺寸。");
        }

        ct.ThrowIfCancellationRequested();

        var sw = Stopwatch.StartNew();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CancelIdleUnload();

            if (!EnsureSessionsLoadedLocked(out string? loadWarning))
            {
                sw.Stop();
                return new OcrRecognitionResult(false, string.Empty, sw.ElapsedMilliseconds, Name, loadWarning);
            }

            try
            {
                var lineBoxes = DetectHorizontalLinesLocked(bitmap);
                if (lineBoxes.Count == 0)
                {
                    // Fallback: treat entire cropped dialogue ROI as a single horizontal line strip.
                    lineBoxes = [new PixelRect(0, 0, bitmap.Width, bitmap.Height)];
                }

                var lines = new List<string>(lineBoxes.Count);
                foreach (var box in lineBoxes)
                {
                    ct.ThrowIfCancellationRequested();
                    string line = RecognizeLineBoxLocked(bitmap, box);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        lines.Add(line);
                    }
                }

                sw.Stop();
                return new OcrRecognitionResult(true, string.Join(" ", lines), sw.ElapsedMilliseconds, Name);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                sw.Stop();
                return new OcrRecognitionResult(false, string.Empty, sw.ElapsedMilliseconds, Name, $"ONNX PP-OCR 推理失败: {ex.Message}");
            }
        }
    }

    private bool EnsureSessionsLoadedLocked(out string? warning)
    {
        if (_detSession is not null && _recSession is not null && _dictionary is not null)
        {
            warning = null;
            return true;
        }

        var status = _modelManager.GetStatus();
        if (status.State != OnnxModelInstallState.Installed)
        {
            warning = status.Summary;
            return false;
        }

        try
        {
            using var opts = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
                InterOpNumThreads = 1,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            };

            var det = new InferenceSession(_modelManager.DetModelPath, opts);
            try
            {
                var rec = new InferenceSession(_modelManager.RecModelPath, opts);
                var rawLines = File.ReadAllLines(_modelManager.DictPath, Encoding.UTF8);
                // CTC blank token at index 0, dictionary lines start at index 1, trailing space token for PP-OCR.
                var dict = new string[rawLines.Length + 2];
                dict[0] = string.Empty;
                for (int i = 0; i < rawLines.Length; i++) dict[i + 1] = rawLines[i];
                dict[rawLines.Length + 1] = " ";

                _detSession = det;
                _recSession = rec;
                _dictionary = dict;
                warning = null;
                return true;
            }
            catch
            {
                det.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            warning = $"无法加载 ONNX PP-OCR 模型（请检查模型完整性或切换 WinRT OCR）: {ex.Message}";
            return false;
        }
    }

    private IReadOnlyList<PixelRect> DetectHorizontalLinesLocked(RoiFrameBitmap bitmap)
    {
        int resizedW = Math.Max(32, ((bitmap.Width + 31) / 32) * 32);
        int resizedH = Math.Max(32, ((bitmap.Height + 31) / 32) * 32);
        const int maxSide = 960;
        if (resizedW > maxSide || resizedH > maxSide)
        {
            double ratio = (double)maxSide / Math.Max(resizedW, resizedH);
            resizedW = Math.Max(32, ((int)(resizedW * ratio) / 32) * 32);
            resizedH = Math.Max(32, ((int)(resizedH * ratio) / 32) * 32);
        }

        var tensor = new DenseTensor<float>([1, 3, resizedH, resizedW]);
        FillNormalizedTensor(bitmap, new PixelRect(0, 0, bitmap.Width, bitmap.Height), tensor, resizedW, resizedH, imageNetMeanStd: true);

        string inputName = _detSession!.InputMetadata.Keys.First();
        using var results = _detSession.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var output = results.First().AsTensor<float>();
        int outH = output.Dimensions.Length >= 4 ? output.Dimensions[2] : resizedH;
        int outW = output.Dimensions.Length >= 4 ? output.Dimensions[3] : resizedW;

        float[] probMap = new float[outW * outH];
        int idx = 0;
        foreach (float v in output)
        {
            if (idx >= probMap.Length) break;
            probMap[idx++] = v;
        }

        var rawBoxes = OnnxPostProcessMath.ExtractHorizontalLineBoxes(probMap, outW, outH, thresh: 0.3f, unclipRatio: 1.5f);
        double scaleX = (double)bitmap.Width / outW;
        double scaleY = (double)bitmap.Height / outH;

        var scaled = new List<PixelRect>(rawBoxes.Count);
        foreach (var b in rawBoxes)
        {
            int l = Math.Clamp((int)Math.Floor(b.Left * scaleX), 0, bitmap.Width - 1);
            int t = Math.Clamp((int)Math.Floor(b.Top * scaleY), 0, bitmap.Height - 1);
            int r = Math.Clamp((int)Math.Ceiling(b.Right * scaleX), l + 1, bitmap.Width);
            int bt = Math.Clamp((int)Math.Ceiling(b.Bottom * scaleY), t + 1, bitmap.Height);
            scaled.Add(new PixelRect(l, t, r, bt));
        }

        return scaled;
    }

    private string RecognizeLineBoxLocked(RoiFrameBitmap bitmap, PixelRect box)
    {
        double aspect = (double)Math.Max(1, box.Width) / Math.Max(1, box.Height);
        int targetW = Math.Clamp((int)Math.Ceiling(RecTargetHeight * aspect), 32, 1024);

        var tensor = new DenseTensor<float>([1, 3, RecTargetHeight, targetW]);
        FillNormalizedTensor(bitmap, box, tensor, targetW, RecTargetHeight, imageNetMeanStd: false);

        string inputName = _recSession!.InputMetadata.Keys.First();
        using var results = _recSession.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var output = results.First().AsTensor<float>();
        if (output.Dimensions.Length < 3) return string.Empty;

        int timeSteps = output.Dimensions[1];
        int numClasses = output.Dimensions[2];
        float[] flat = new float[timeSteps * numClasses];
        int idx = 0;
        foreach (float v in output)
        {
            if (idx >= flat.Length) break;
            flat[idx++] = v;
        }

        return OnnxPostProcessMath.DecodeCtcGreedy(flat, timeSteps, numClasses, _dictionary!);
    }

    private static void FillNormalizedTensor(
        RoiFrameBitmap bitmap,
        PixelRect srcBox,
        DenseTensor<float> tensor,
        int dstW,
        int dstH,
        bool imageNetMeanStd)
    {
        ReadOnlySpan<byte> pixels = bitmap.BgraPixels;
        int stride = bitmap.Stride;

        for (int y = 0; y < dstH; y++)
        {
            int sy = Math.Clamp(srcBox.Top + ((y * srcBox.Height) / dstH), 0, bitmap.Height - 1);
            int rowStart = sy * stride;
            for (int x = 0; x < dstW; x++)
            {
                int sx = Math.Clamp(srcBox.Left + ((x * srcBox.Width) / dstW), 0, bitmap.Width - 1);
                int p = rowStart + (sx * 4);
                float b = pixels[p] / 255.0f;
                float g = pixels[p + 1] / 255.0f;
                float r = pixels[p + 2] / 255.0f;

                if (imageNetMeanStd)
                {
                    tensor[0, 0, y, x] = (r - 0.485f) / 0.229f;
                    tensor[0, 1, y, x] = (g - 0.456f) / 0.224f;
                    tensor[0, 2, y, x] = (b - 0.406f) / 0.225f;
                }
                else
                {
                    tensor[0, 0, y, x] = (r - 0.5f) / 0.5f;
                    tensor[0, 1, y, x] = (g - 0.5f) / 0.5f;
                    tensor[0, 2, y, x] = (b - 0.5f) / 0.5f;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        UnloadNow();
    }
}
