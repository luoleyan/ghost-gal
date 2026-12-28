using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace GhostGal.SpikeTargetDummy;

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
    private static void Main(string[] args)
    {
        string title = GetArg(args, "--title") ?? "GhostGal_SpikeTargetDummy";
        string? logPath = GetArg(args, "--log");
        string? readyPath = GetArg(args, "--ready");
        string audioMode = GetArg(args, "--audio-mode") ?? "none";
        bool rejectToolWindow = args.Contains("--reject-toolwindow", StringComparer.OrdinalIgnoreCase);
        bool rejectAppWindow = args.Contains("--reject-appwindow", StringComparer.OrdinalIgnoreCase);
        bool rejectMinimize = args.Contains("--reject-minimize", StringComparer.OrdinalIgnoreCase);
        int x = ParseInt(GetArg(args, "--x"), 120);
        int y = ParseInt(GetArg(args, "--y"), 120);
        int w = ParseInt(GetArg(args, "--width"), 640);
        int h = ParseInt(GetArg(args, "--height"), 480);

        ApplicationConfiguration.Initialize();
        using var form = new DummyTargetForm(title, logPath, readyPath, audioMode, rejectToolWindow, rejectAppWindow, rejectMinimize, x, y, w, h);
        Application.Run(form);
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
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly List<DummyClickEvent> _clicks = [];
    private readonly List<int> _keysDown = [];
    private readonly List<int> _wheelDeltas = [];
    private readonly List<Point> _markers = [];

    private SilentWasapiHost? _audioHost;
    private int _frameCounter;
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

    protected override void WndProc(ref Message m)
    {
        if ((_rejectToolWindow || _rejectAppWindow) && m.Msg == WM_STYLECHANGING && (int)m.WParam == GWL_EXSTYLE && m.LParam != IntPtr.Zero)
        {
            var ss = Marshal.PtrToStructure<STYLESTRUCT>(m.LParam);
            if (_rejectToolWindow)
            {
                ss.styleNew &= unchecked((uint)~WS_EX_TOOLWINDOW);
            }
            if (_rejectAppWindow)
            {
                ss.styleNew &= unchecked((uint)~WS_EX_APPWINDOW);
            }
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
            int cx = (short)(lParam & 0xFFFF);
            int cy = (short)((lParam >> 16) & 0xFFFF);
            _clicks.Add(new DummyClickEvent(cx, cy, (uint)m.Msg));
            _markers.Add(new Point(cx, cy));
            if (_markers.Count > 32)
            {
                _markers.RemoveAt(0);
            }
            PersistSnapshot(_logPath);
            Invalidate();
        }
        else if (m.Msg == WM_KEYDOWN)
        {
            int vk = (int)(m.WParam.ToInt64() & 0xFFFF);
            _keysDown.Add(vk);
            PersistSnapshot(_logPath);
            Invalidate();
        }
        else if (m.Msg == WM_MOUSEWHEEL)
        {
            int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            _wheelDeltas.Add(delta);
            PersistSnapshot(_logPath);
            Invalidate();
        }

        base.WndProc(ref m);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_rejectMinimize && WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int w = Math.Max(1, ClientSize.Width);
        int h = Math.Max(1, ClientSize.Height);

        // Moving colorful bar + changing background tint so every frame has measurable pixel variance.
        int r = 30 + ((_frameCounter * 3) % 80);
        int gr = 40 + ((_frameCounter * 5) % 90);
        int b = 70 + ((_frameCounter * 7) % 110);
        using (var bgBrush = new SolidBrush(Color.FromArgb(r, gr, b)))
        {
            g.FillRectangle(bgBrush, 0, 0, w, h);
        }

        int barW = Math.Max(48, w / 6);
        int barX = (_frameCounter * 9) % Math.Max(1, w - barW);
        using (var barBrush = new SolidBrush(Color.FromArgb(245, 196, 64)))
        {
            g.FillRectangle(barBrush, barX, h / 3, barW, h / 4);
        }

        // Simulated ADV dialogue box region at bottom 25%.
        int dlgY = (int)(h * 0.72);
        using (var dlgBrush = new SolidBrush(Color.FromArgb(210, 16, 20, 32)))
        {
            g.FillRectangle(dlgBrush, 20, dlgY, Math.Max(10, w - 40), Math.Max(10, h - dlgY - 16));
        }

        using var font = new Font("Consolas", 14f, FontStyle.Bold);
        using var textBrush = new SolidBrush(Color.White);
        g.DrawString(
            $"Frame #{_frameCounter} | Clicks:{_clicks.Count} Keys:{_keysDown.Count} Wheel:{_wheelDeltas.Count}",
            font,
            textBrush,
            28,
            dlgY + 12);

        using var markerPen = new Pen(Color.LimeGreen, 2f);
        foreach (var pt in _markers)
        {
            g.DrawEllipse(markerPen, pt.X - 6, pt.Y - 6, 12, 12);
        }
    }

    private void PersistSnapshot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var snap = new DummyLogSnapshot(
                Clicks: [.. _clicks],
                KeysDown: [.. _keysDown],
                WheelDeltas: [.. _wheelDeltas],
                Hwnd: Handle.ToInt64(),
                Pid: Environment.ProcessId,
                ClassName: ReadClassName(Handle),
                ClientWidth: ClientSize.Width,
                ClientHeight: ClientSize.Height,
                AudioSessionCreated: _audioCreated,
                AudioError: _audioError);

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
        }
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

/// <summary>
/// Creates a genuine Windows WASAPI audio session for this Dummy PID by streaming pure digital silence
/// (AUDCLNT_BUFFERFLAGS_SILENT), producing zero audible noise on speakers.
/// </summary>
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
                if (enumType is null)
                {
                    localErr = "MMDeviceEnumerator CLSID unavailable.";
                    ready.Set();
                    return;
                }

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
                        // Give each Dummy instance a distinct AudioSessionGuid so two Dummy instances
                        // behave like two independent executables in Windows Volume Mixer (instead of
                        // sharing persisted exe-level mute state from prior tests).
                        Guid sessionGuid = Guid.NewGuid();
                        audioClient.Initialize(
                            AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
                            0,
                            10_000_000, // 1 second buffer
                            0,
                            mixFmt,
                            &sessionGuid);
                    }
                    finally
                    {
                        PInvoke.CoTaskMemFree(mixFmt);
                    }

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
                    renderClient.GetBuffer(bufferFrames, out byte* dataPtr);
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
                            renderClient.GetBuffer(avail, out byte* nextPtr);
                            renderClient.ReleaseBuffer(avail, (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT);
                        }
                    }

                    audioClient.Stop();
                }
            }
            catch (Exception ex)
            {
                localErr = ex.Message;
                ready.Set();
            }
            finally
            {
                ReleaseCom(simpleVol);
                ReleaseCom(renderClient);
                ReleaseCom(audioClient);
                ReleaseCom(device);
                ReleaseCom(enumerator);
                if (uninit)
                {
                    PInvoke.CoUninitialize();
                }
            }
        })
        {
            IsBackground = true,
            Name = "DummySilentWasapi",
        };

        _worker.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
        error = localErr;
        return created;
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _worker?.Join(1500);
        }
        catch
        {
        }
        finally
        {
            _cts?.Dispose();
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.ReleaseComObject(obj);
        }
    }
}
