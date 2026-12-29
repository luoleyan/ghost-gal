using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using GhostGal.Platform.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace GhostGal.TestDummy;

internal sealed record DummyClickEvent(int X, int Y, uint Message);

internal sealed record DummyLogSnapshot(
    List<DummyClickEvent> Clicks,
    List<int> KeysDown,
    List<int> WheelDeltas,
    long Hwnd,
    int Pid,
    string ClassName,
    int ClientWidth,
    int ClientHeight,
    bool AudioSessionCreated,
    string? AudioError);

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Self-contained crash-helper mode for real cross-process Process.Kill() recovery tests.
        string? crashMode = GetArg(args, "--crash-mode");
        if (!string.IsNullOrWhiteSpace(crashMode))
        {
            return RunCrashHelper(crashMode, args);
        }

        string title = GetArg(args, "--title") ?? "GhostGal_TestDummy";
        string? logPath = GetArg(args, "--log");
        string? readyPath = GetArg(args, "--ready");
        string audioMode = GetArg(args, "--audio-mode") ?? "none";
        bool dialogueScript = args.Contains("--dialogue-script", StringComparer.OrdinalIgnoreCase);
        string? dialogueText = GetArg(args, "--dialogue-text");
        bool rejectToolWindow = args.Contains("--reject-toolwindow", StringComparer.OrdinalIgnoreCase);
        bool rejectAppWindow = args.Contains("--reject-appwindow", StringComparer.OrdinalIgnoreCase);
        bool rejectMinimize = args.Contains("--reject-minimize", StringComparer.OrdinalIgnoreCase);
        int x = ParseInt(GetArg(args, "--x"), 120);
        int y = ParseInt(GetArg(args, "--y"), 120);
        int w = ParseInt(GetArg(args, "--width"), 640);
        int h = ParseInt(GetArg(args, "--height"), 480);

        ApplicationConfiguration.Initialize();
        using var form = new DummyTargetForm(
            title, logPath, readyPath, audioMode,
            rejectToolWindow, rejectAppWindow, rejectMinimize,
            dialogueScript, dialogueText, x, y, w, h);
        Application.Run(form);
        return 0;
    }

    private static int RunCrashHelper(string mode, string[] args)
    {
        string journalPath = GetArg(args, "--journal") ?? string.Empty;
        var audio = new WasapiProcessAudioController();

        if (string.Equals(mode, "recover", StringComparison.OrdinalIgnoreCase))
        {
            var report = TargetWindowStower.RestoreFromJournal(journalPath, audio);
            string stagesText = string.Join(", ", report.FinalStages.Select(kv => $"{kv.Key}={kv.Value}"));
            Console.WriteLine($"IdentityStatus={report.IdentityStatus}");
            Console.WriteLine($"JournalDeleted={report.JournalDeleted}");
            Console.WriteLine($"Stages={stagesText}");
            Console.WriteLine($"Summary={report.Summary}");
            return report.JournalDeleted ? 0 : 2;
        }

        if (string.Equals(mode, "stow-crash", StringComparison.OrdinalIgnoreCase))
        {
            long hwnd = long.Parse(GetArg(args, "--hwnd") ?? "0");
            string faultPoint = GetArg(args, "--fault-point") ?? "AfterApplied";

            Action<string> faultHook = point =>
            {
                if (string.Equals(point, faultPoint, StringComparison.OrdinalIgnoreCase))
                {
                    Process.GetCurrentProcess().Kill();
                }
            };

            TargetWindowStower.Stow(
                hwnd,
                StowStrategy.OffscreenAndHideTaskbar,
                new PixelPoint(-24000, -24000),
                journalPath,
                audio,
                faultHook);

            if (string.Equals(faultPoint, "DuringBossHidden", StringComparison.OrdinalIgnoreCase))
            {
                TargetWindowStower.EnterBossHidden(
                    hwnd,
                    StowStrategy.OffscreenAndHideTaskbar,
                    hideTargetWindow: true,
                    useMinimizeFallback: false,
                    journalPath,
                    audio,
                    faultHook);
            }
            else if (string.Equals(faultPoint, "MidRecovery", StringComparison.OrdinalIgnoreCase))
            {
                TargetWindowStower.RestoreFromJournal(journalPath, audio, faultHook);
            }

            return 0;
        }

        return 1;
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(name.Length + 1)..];
            }
        }
        return null;
    }

    private static int ParseInt(string? val, int fallback) =>
        int.TryParse(val, out int parsed) ? parsed : fallback;
}

internal sealed class DummyTargetForm : Form
{
    private const int WM_STYLECHANGING = 0x007C;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_APP_STOP_AUDIO = 0x8001;

    private readonly string? _logPath;
    private readonly string? _readyPath;
    private readonly string _audioMode;
    private readonly bool _rejectToolWindow;
    private readonly bool _rejectAppWindow;
    private readonly bool _rejectMinimize;
    private readonly bool _dialogueScriptMode;
    private readonly string[] _scriptLines;
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly List<DummyClickEvent> _clicks = [];
    private readonly List<int> _keysDown = [];
    private readonly List<int> _wheelDeltas = [];

    private SilentWasapiHost? _audioHost;
    private int _frameCounter;
    private int _dialogueIndex;
    private bool _audioCreated;
    private string? _audioError;

    [StructLayout(LayoutKind.Sequential)]
    private struct STYLESTRUCT
    {
        public uint styleOld;
        public uint styleNew;
    }

    public DummyTargetForm(
        string title,
        string? logPath,
        string? readyPath,
        string audioMode,
        bool rejectToolWindow,
        bool rejectAppWindow,
        bool rejectMinimize,
        bool dialogueScriptMode,
        string? dialogueText,
        int x,
        int y,
        int width,
        int height)
    {
        _logPath = logPath;
        _readyPath = readyPath;
        _audioMode = audioMode;
        _rejectToolWindow = rejectToolWindow;
        _rejectAppWindow = rejectAppWindow;
        _rejectMinimize = rejectMinimize;
        _dialogueScriptMode = dialogueScriptMode || !string.IsNullOrWhiteSpace(dialogueText);
        _scriptLines = !string.IsNullOrWhiteSpace(dialogueText)
            ? [dialogueText]
            :
            [
                "今天的晚风真温柔，我们一起去海边吧。",
                "星光下的约定，我永远都不会忘记。",
                "明日の放課後、図書館で会いましょう。",
            ];

        Text = title;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(x, y);
        ClientSize = new Size(width, height);
        DoubleBuffered = true;
        BackColor = Color.FromArgb(24, 32, 48);

        _animTimer = new System.Windows.Forms.Timer { Interval = 33 };
        _animTimer.Tick += (_, _) =>
        {
            _frameCounter++;
            Invalidate();
        };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        if (!string.Equals(_audioMode, "none", StringComparison.OrdinalIgnoreCase))
        {
            bool preMute = string.Equals(_audioMode, "pre-muted", StringComparison.OrdinalIgnoreCase);
            _audioHost = new SilentWasapiHost();
            _audioCreated = _audioHost.Start(preMute, out _audioError);
        }

        _animTimer.Start();
        PersistSnapshot(_logPath);
        PersistSnapshot(_readyPath);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _animTimer.Stop();
        _animTimer.Dispose();
        _audioHost?.Dispose();
        base.OnFormClosed(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_rejectMinimize && WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if ((_rejectToolWindow || _rejectAppWindow) && m.Msg == WM_STYLECHANGING && (int)m.WParam == GWL_EXSTYLE && m.LParam != IntPtr.Zero)
        {
            var ss = Marshal.PtrToStructure<STYLESTRUCT>(m.LParam);
            if (_rejectToolWindow) ss.styleNew &= unchecked((uint)~WS_EX_TOOLWINDOW);
            if (_rejectAppWindow) ss.styleNew &= unchecked((uint)~WS_EX_APPWINDOW);
            Marshal.StructureToPtr(ss, m.LParam, false);
        }

        if (m.Msg == WM_APP_STOP_AUDIO)
        {
            _audioHost?.Dispose();
            _audioHost = null;
            _audioCreated = false;
            PersistSnapshot(_logPath);
            return;
        }

        if (m.Msg == WM_LBUTTONDOWN)
        {
            int lParam = (int)m.LParam.ToInt64();
            _clicks.Add(new DummyClickEvent((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF), (uint)m.Msg));
            PersistSnapshot(_logPath);
            Invalidate();
        }
        else if (m.Msg == WM_KEYDOWN)
        {
            _keysDown.Add((int)(m.WParam.ToInt64() & 0xFFFF));
            if (_dialogueScriptMode && _scriptLines.Length > 1)
            {
                _dialogueIndex = (_dialogueIndex + 1) % _scriptLines.Length;
            }
            PersistSnapshot(_logPath);
            Invalidate();
        }
        else if (m.Msg == WM_MOUSEWHEEL)
        {
            _wheelDeltas.Add((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
            PersistSnapshot(_logPath);
            Invalidate();
        }

        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int w = Math.Max(1, ClientSize.Width);
        int h = Math.Max(1, ClientSize.Height);

        using (var bgBrush = new SolidBrush(Color.FromArgb(30 + ((_frameCounter * 3) % 80), 40 + ((_frameCounter * 5) % 90), 70 + ((_frameCounter * 7) % 110))))
        {
            g.FillRectangle(bgBrush, 0, 0, w, h);
        }

        int barW = Math.Max(48, w / 6);
        int barX = (_frameCounter * 9) % Math.Max(1, w - barW);
        using (var barBrush = new SolidBrush(Color.FromArgb(245, 196, 64)))
        {
            g.FillRectangle(barBrush, barX, h / 3, barW, h / 4);
        }

        int dlgY = (int)(h * 0.72);
        if (_dialogueScriptMode)
        {
            // Keep the bottom dialogue ROI strictly static (crisp high-contrast ADV box)
            // while upper background continues animating to prove ROI isolation!
            int boxX = Math.Max(16, (int)(w * 0.04));
            int boxW = Math.Max(40, w - boxX * 2);
            int boxH = Math.Max(40, h - dlgY - 12);
            using var cardBrush = new SolidBrush(Color.White);
            g.FillRectangle(cardBrush, boxX, dlgY, boxW, boxH);
            using var borderPen = new Pen(Color.FromArgb(40, 50, 70), 2f);
            g.DrawRectangle(borderPen, boxX, dlgY, boxW, boxH);

            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            string line = _scriptLines[_dialogueIndex % _scriptLines.Length];
            using var advFont = new Font("Microsoft YaHei UI", 22f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var advBrush = new SolidBrush(Color.Black);
            var layoutRect = new RectangleF(boxX + 16, dlgY + 18, Math.Max(20, boxW - 32), Math.Max(20, boxH - 28));
            g.DrawString(line, advFont, advBrush, layoutRect);
            return;
        }

        using (var dlgBrush = new SolidBrush(Color.FromArgb(210, 16, 20, 32)))
        {
            g.FillRectangle(dlgBrush, 20, dlgY, Math.Max(10, w - 40), Math.Max(10, h - dlgY - 16));
        }

        using var font = new Font("Consolas", 14f, FontStyle.Bold);
        using var textBrush = new SolidBrush(Color.White);
        g.DrawString($"M1 TestDummy #{_frameCounter} | C:{_clicks.Count} K:{_keysDown.Count} W:{_wheelDeltas.Count}", font, textBrush, 28, dlgY + 12);
    }

    private void PersistSnapshot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var snap = new DummyLogSnapshot(
                [.. _clicks], [.. _keysDown], [.. _wheelDeltas],
                Handle.ToInt64(), Environment.ProcessId, ReadClassName(Handle),
                ClientSize.Width, ClientSize.Height, _audioCreated, _audioError);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static string ReadClassName(IntPtr hwnd)
    {
        unsafe
        {
            char* buf = stackalloc char[256];
            int len = PInvoke.GetClassName(new HWND(hwnd), buf, 256);
            return len > 0 ? new string(buf, 0, len) : string.Empty;
        }
    }
}

internal sealed class SilentWasapiHost : IDisposable
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioClient = typeof(IAudioClient).GUID;
    private static readonly Guid IidIAudioRenderClient = typeof(IAudioRenderClient).GUID;
    private static readonly Guid IidISimpleAudioVolume = typeof(ISimpleAudioVolume).GUID;

    private Thread? _worker;
    private CancellationTokenSource? _cts;

    public bool Start(bool preMute, out string? error)
    {
        error = null;
        var ready = new ManualResetEventSlim(false);
        bool created = false;
        string? localErr = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _worker = new Thread(() =>
        {
            var hr = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
            bool uninit = hr.Succeeded;
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? device = null;
            IAudioClient? audioClient = null;
            IAudioRenderClient? renderClient = null;
            ISimpleAudioVolume? simpleVol = null;

            try
            {
                Type? enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
                if (enumType is null) { localErr = "MMDeviceEnumerator unavailable."; ready.Set(); return; }
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);

                unsafe
                {
                    Guid iidClient = IidIAudioClient;
                    device.Activate(in iidClient, CLSCTX.CLSCTX_ALL, null, out object clientObj);
                    audioClient = (IAudioClient)clientObj;

                    audioClient.GetMixFormat(out var mixFmt);
                    try
                    {
                        Guid sessionGuid = Guid.NewGuid();
                        audioClient.Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, 0, 10_000_000, 0, mixFmt, &sessionGuid);
                    }
                    finally { PInvoke.CoTaskMemFree(mixFmt); }

                    Guid iidRender = IidIAudioRenderClient;
                    audioClient.GetService(&iidRender, out void* renderPtr);
                    renderClient = (IAudioRenderClient)Marshal.GetObjectForIUnknown((nint)renderPtr);
                    Marshal.Release((nint)renderPtr);

                    Guid iidVol = IidISimpleAudioVolume;
                    audioClient.GetService(&iidVol, out void* volPtr);
                    simpleVol = (ISimpleAudioVolume)Marshal.GetObjectForIUnknown((nint)volPtr);
                    Marshal.Release((nint)volPtr);

                    Guid ctx = Guid.Empty;
                    simpleVol.SetMute(preMute, in ctx);

                    audioClient.GetBufferSize(out uint bufferFrames);
                    renderClient.GetBuffer(bufferFrames, out byte* _);
                    renderClient.ReleaseBuffer(bufferFrames, (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT);
                    audioClient.Start();

                    created = true;
                    ready.Set();

                    while (!token.IsCancellationRequested)
                    {
                        Thread.Sleep(100);
                        audioClient.GetCurrentPadding(out uint padding);
                        uint avail = bufferFrames > padding ? bufferFrames - padding : 0;
                        if (avail > 0)
                        {
                            renderClient.GetBuffer(avail, out byte* _);
                            renderClient.ReleaseBuffer(avail, (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT);
                        }
                    }

                    audioClient.Stop();
                }
            }
            catch (Exception ex) { localErr = ex.Message; ready.Set(); }
            finally
            {
                ReleaseCom(simpleVol); ReleaseCom(renderClient); ReleaseCom(audioClient);
                ReleaseCom(device); ReleaseCom(enumerator);
                if (uninit) PInvoke.CoUninitialize();
            }
        }) { IsBackground = true, Name = "DummySilentWasapi" };

        _worker.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
        error = localErr;
        return created;
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); _worker?.Join(1500); } catch { }
        finally { _cts?.Dispose(); }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }
}
