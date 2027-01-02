using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Recovery;
using GhostGal.Platform.Win32;

namespace GhostGal.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private NativeOverlayWindowHost? _overlayHost;
    private AppLifecycleCoordinator? _coordinator;
    private TrayIconService? _tray;
    private TargetPickerWindow? _picker;
    private ControlCenterWindow? _controlCenter;
    private RoiCropEditorWindow? _roiEditor;
    private bool _roiEditorDismissedByLifecycle;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? benchmarkTargetHwndArg = GetArg(e.Args, "--benchmark-hwnd");
        string? benchmarkOutPath = GetArg(e.Args, "--benchmark-out");
        if (!string.IsNullOrWhiteSpace(benchmarkTargetHwndArg) && !string.IsNullOrWhiteSpace(benchmarkOutPath))
        {
            if (!long.TryParse(benchmarkTargetHwndArg, out long parsedHwnd) || parsedHwnd == 0)
            {
                Shutdown(1);
                return;
            }
            int code = await RunBenchmarkModeAsync(parsedHwnd, benchmarkOutPath);
            Shutdown(code);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\GhostGal_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            System.Windows.MessageBox.Show("GhostGal 已在运行（请查看系统托盘图标）。", "GhostGal", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        ThemeManager.Instance.Initialize();
        _coordinator = new AppLifecycleCoordinator();
        ThemeManager.Instance.SetMode(_coordinator.CurrentSettings.ThemeMode);
        _overlayHost = new NativeOverlayWindowHost();
        _overlayHost.SetVisible(false);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            TryEmergencyRestoreOnExit(allowUiTeardown: true);
            exArgs.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) =>
            TryEmergencyRestoreOnExit(allowUiTeardown: Dispatcher.CheckAccess());
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            TryEmergencyRestoreOnExit(allowUiTeardown: false);

        _tray = new TrayIconService();
        _tray.MenuOpening += RefreshTrayQuickReconnect;
        _tray.QuickReconnectRequested += () =>
        {
            if (_overlayHost is null) return;
            var res = _coordinator.QuickReconnectLastGame(_overlayHost);
            if (!res.Succeeded)
            {
                _tray.ShowBalloon("GhostGal 一键重连", res.ErrorMessage ?? "未找到可重连的目标窗口", System.Windows.Forms.ToolTipIcon.Warning);
            }
            else
            {
                _picker?.Hide();
                _controlCenter?.RefreshAll();
            }
        };
        _tray.OpenPickerRequested += ShowPickerWindow;
        _tray.ControlCenterRequested += ShowControlCenterWindow;
        _tray.NextCornerRequested += () => _coordinator.TeleportToNextCorner();
        _tray.ToggleDisguiseRequested += () => _coordinator.ToggleTextDisguiseViewMode();
        _tray.SwitchViewModeRequested += mode => _coordinator.TrySwitchViewMode(mode);
        _tray.CycleSkinRequested += () => _coordinator.CycleDisguiseSkin();
        _tray.ForceRescanRequested += () => _coordinator.ForceOcrRescan();
        _tray.ToggleMuteRequested += () => _coordinator.ToggleTargetMute();
        _tray.SetTargetVolumeRequested += vol => _coordinator.SetTargetVolume(vol);
        _tray.PeekVisualRequested += () => _coordinator.TogglePeekVisual();
        _tray.HideBossRequested += () => _coordinator.EnterBossHidden();
        _tray.ShowFromBossRequested += () => _ = _coordinator.ExitBossHiddenSafeAsync();
        _tray.ToggleClickThroughRequested += () => _coordinator.ToggleClickThrough();
        _tray.EmergencyRestoreRequested += () =>
        {
            var report = _coordinator.DetachAndRestore();
            _tray.ShowBalloon("GhostGal 应急恢复", report.Summary);
            _picker?.RefreshAll();
            _controlCenter?.RefreshAll();
        };
        _tray.ExitRequested += ShutdownCleanly;

        _coordinator.RoiCropRequested += ShowRoiCropEditor;
        _coordinator.ControlCenterRequested += ShowControlCenterWindow;
        _coordinator.QuickGlossaryAddRequested += (src, suggested) =>
        {
            ShowControlCenterWindow();
            _controlCenter?.PrefillGlossaryEntry(src, suggested);
        };
        _coordinator.RunStateChanged += OnCoordinatorRunStateChanged;
        _coordinator.ViewModeChanged += _ => SyncTrayVisualState();
        _coordinator.ClickThroughChanged += _ => SyncTrayVisualState();
        _coordinator.MuteChanged += _ => SyncTrayVisualState();
        _coordinator.TargetVolumeChanged += _ => SyncTrayVisualState();

        _overlayHost.Chrome.PickerRequested += ShowPickerWindow;
        _overlayHost.CloseRequested += () => _coordinator.DetachAndRestore();

        SyncTrayVisualState();
        ShowPickerWindow();
    }

    private void SyncTrayVisualState()
    {
        if (_tray is null || _coordinator is null) return;
        var state = GhostGal.Core.Theming.TrayVisualStateResolver.Resolve(
            _coordinator.SessionState.RunState,
            _coordinator.CurrentViewMode);
        _tray.UpdateVisualState(state, _coordinator.AttachedTarget?.ProcessName);
        _tray.UpdateMenuStates(
            runState: _coordinator.SessionState.RunState,
            clickThrough: _coordinator.SessionState.ClickThroughEnabled,
            muted: _coordinator.IsTargetMuted,
            viewMode: _coordinator.CurrentViewMode,
            targetVolume: _coordinator.CurrentTargetVolume);
    }

    private void RefreshTrayQuickReconnect()
    {
        if (_tray is null || _coordinator is null || _overlayHost is null) return;
        string? lastExe = _coordinator.CurrentSettings.SanitizedLastAttachedExeName;
        if (_coordinator.SessionState.RunState != GhostGal.Core.Overlay.OverlayRunState.Detached || string.IsNullOrWhiteSpace(lastExe))
        {
            _tray.UpdateQuickReconnectState(null, available: false, blockedByJournal: false);
            return;
        }

        if (_coordinator.HasUnresolvedJournal())
        {
            _tray.UpdateQuickReconnectState(lastExe, available: false, blockedByJournal: true);
            return;
        }

        var candidates = TargetWindowInspector.EnumerateCandidateWindows(_overlayHost.TopHwnd);
        var match = _coordinator.FindReconnectableLastCandidate(candidates);
        _tray.UpdateQuickReconnectState(lastExe, available: match is not null, blockedByJournal: false);
    }

    private void ShowPickerWindow()
    {
        if (_coordinator is null || _overlayHost is null) return;
        if (_picker is null || !_picker.IsLoaded)
        {
            _picker = new TargetPickerWindow(_coordinator, _overlayHost);
        }
        _picker.RefreshAll();
        _picker.Show();
        _picker.Activate();
    }

    private void ShowControlCenterWindow()
    {
        if (_coordinator is null) return;
        if (_controlCenter is null || !_controlCenter.IsLoaded)
        {
            _controlCenter = new ControlCenterWindow(_coordinator);
        }
        _controlCenter.RefreshAll();
        _controlCenter.Show();
        _controlCenter.Activate();
    }

    private void OnCoordinatorRunStateChanged(GhostGal.Core.Overlay.OverlayRunState state)
    {
        SyncTrayVisualState();
        if (state != GhostGal.Core.Overlay.OverlayRunState.AttachedActive && _roiEditor is not null)
        {
            _roiEditorDismissedByLifecycle = true;
            try { _roiEditor.Close(); } catch { }
            _roiEditor = null;
        }
    }

    private void ShowRoiCropEditor()
    {
        if (_coordinator is null || _overlayHost is null || _coordinator.ActiveProfile is null) return;
        if (_roiEditor is not null && _roiEditor.IsLoaded)
        {
            _roiEditor.Activate();
            return;
        }

        var editSnap = _coordinator.BeginRoiEditOverlayExpansion();
        if (editSnap is null) return;

        var stageScreen = _overlayHost.GetStageScreenRect();
        if (!stageScreen.HasValue)
        {
            _coordinator.EndRoiEditOverlay(editSnap, restorePriorBoundsAndCrop: true);
            return;
        }

        _roiEditorDismissedByLifecycle = false;
        _roiEditor = new RoiCropEditorWindow(
            stageScreen.Value,
            _overlayHost.StageSize,
            _overlayHost.Renderer.LastSourceSize,
            _coordinator.ActiveProfile.DialogueRoi,
            _coordinator.ActiveProfile.SpeakerRoi);

        _roiEditor.Completed += result =>
        {
            _roiEditor = null;
            if (_roiEditorDismissedByLifecycle)
            {
                _roiEditorDismissedByLifecycle = false;
                return;
            }

            if (result is null)
            {
                _coordinator?.EndRoiEditOverlay(editSnap, restorePriorBoundsAndCrop: true);
                return;
            }

            // Persist both ROIs BEFORE EndRoiEditOverlay so TextDisguise resumes RoiDiffSampler on the updated ROIs!
            _coordinator?.ApplyDualRoi(result.DialogueRoi, result.SpeakerRoi, switchToCroppedStrip: false);
            _coordinator?.EndRoiEditOverlay(editSnap, restorePriorBoundsAndCrop: false);

            if (editSnap.PriorMode == GhostGal.Core.Profiles.OverlayViewMode.FullVisual &&
                result.DialogueRoi.HasValue &&
                _coordinator?.CurrentViewMode == GhostGal.Core.Profiles.OverlayViewMode.FullVisual)
            {
                _coordinator.TrySwitchViewMode(GhostGal.Core.Profiles.OverlayViewMode.CroppedStrip);
            }

            _controlCenter?.RefreshAll();
        };

        _roiEditor.Show();
        _roiEditor.Activate();
    }

    private async Task<int> RunBenchmarkModeAsync(long targetHwnd, string outPath)
    {
        string runId = Guid.NewGuid().ToString("N");
        string tempJournal = Path.Combine(Path.GetTempPath(), $"GhostGal_Bench_{runId}.json");
        string tempProfiles = Path.Combine(Path.GetTempPath(), $"GhostGal_Bench_Profiles_{runId}.json");
        string tempSettings = Path.Combine(Path.GetTempPath(), $"GhostGal_Bench_Settings_{runId}.json");
        using var host = new NativeOverlayWindowHost(x: 180, y: 180, width: 640, height: 420);
        using var coordinator = new AppLifecycleCoordinator(
            tempJournal,
            profileStorePath: tempProfiles,
            settingsStorePath: tempSettings);
        try
        {
            var identity = TargetWindowInspector.TryCaptureIdentity(targetHwnd)
                ?? throw new InvalidOperationException("Unable to inspect benchmark target HWND.");
            var candidate = new CandidateWindowInfo(
                targetHwnd, identity.Pid, Path.GetFileName(identity.NormalizedExePath),
                "BenchmarkTarget", identity.WindowClassName, identity.NormalizedExePath,
                TargetWindowInspector.GetWindowDpi(targetHwnd), false);

            var attach = coordinator.Attach(candidate, StowStrategy.ZBottomAndHideTaskbar, host);
            if (!attach.Succeeded) return 2;

            await Task.Delay(1000); // Warm-up

            using var proc = Process.GetCurrentProcess();
            var cpuStart = proc.TotalProcessorTime;
            var sw = Stopwatch.StartNew();

            var totalWsSamples = new List<double>();
            var privateBytesSamples = new List<double>();
            var privateWsSamples = new List<double>();
            var gcHeapSamples = new List<double>();

            for (int i = 0; i < 15; i++)
            {
                await Task.Delay(200);
                proc.Refresh();
                totalWsSamples.Add(proc.WorkingSet64 / (1024.0 * 1024.0));
                privateBytesSamples.Add(proc.PrivateMemorySize64 / (1024.0 * 1024.0));
                gcHeapSamples.Add(GC.GetTotalMemory(false) / (1024.0 * 1024.0));
                double? pws = TrySamplePrivateWorkingSetMb(proc.Id);
                if (pws.HasValue) privateWsSamples.Add(pws.Value);
            }

            sw.Stop();
            double cpuMultiCorePct = Math.Round(
                ((proc.TotalProcessorTime - cpuStart).TotalSeconds / (Math.Max(0.1, sw.Elapsed.TotalSeconds) * Environment.ProcessorCount)) * 100.0, 2);

            long presents = host.Renderer.PresentCount;
            long presentErrors = host.Renderer.PresentErrorCount;
            string backend = host.Renderer.ActiveBackend.ToString();

            var restore = coordinator.DetachAndRestore();

            var payload = new
            {
                Configuration =
#if DEBUG
                    "Debug",
#else
                    "Release",
#endif
                DotNetRuntime = RuntimeInformation.FrameworkDescription,
                OsBuild = Environment.OSVersion.Version.Build.ToString(),
                RenderBackend = backend,
                PresentCount = presents,
                PresentErrorCount = presentErrors,
                SteadyMultiCoreCpuPercent = cpuMultiCorePct,
                MeanTotalWorkingSetMb = Math.Round(totalWsSamples.Average(), 2),
                MeanPrivateWorkingSetMb = privateWsSamples.Count > 0 ? Math.Round(privateWsSamples.Average(), 2) : (double?)null,
                MeanPrivateBytesMb = Math.Round(privateBytesSamples.Average(), 2),
                MeanManagedGcHeapMb = Math.Round(gcHeapSamples.Average(), 2),
                JournalDeletedOnDetach = restore.JournalDeleted,
            };

            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            return (presentErrors == 0 && presents > 0 && restore.JournalDeleted) ? 0 : 3;
        }
        finally
        {
            try { coordinator.DetachAndRestore(); } catch { }
            if (File.Exists(tempJournal)) { try { File.Delete(tempJournal); } catch { } }
            if (File.Exists(tempProfiles)) { try { File.Delete(tempProfiles); } catch { } }
            if (File.Exists(tempSettings)) { try { File.Delete(tempSettings); } catch { } }
        }
    }

    private static double? TrySamplePrivateWorkingSetMb(int pid)
    {
        try
        {
            var ex2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            if (GetProcessMemoryInfoEx2(Process.GetCurrentProcess().Handle, ref ex2, ex2.cb))
            {
                return ex2.PrivateWorkingSetSize / (1024.0 * 1024.0);
            }
        }
        catch { }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX2
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("psapi.dll", EntryPoint = "GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfoEx2(nint hProcess, ref PROCESS_MEMORY_COUNTERS_EX2 ppsmemCounters, uint cb);

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) return args[i + 1];
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) return args[i][(name.Length + 1)..];
        }
        return null;
    }

    private void TryEmergencyRestoreOnExit(bool allowUiTeardown)
    {
        try
        {
            if (allowUiTeardown)
            {
                _coordinator?.DetachAndRestore();
            }
            else
            {
                // Off-dispatcher thread crash or ProcessExit: execute journal-only recovery with zero UI calls.
                _coordinator?.RecoverFromJournal();
            }
        }
        catch { }
    }

    private void ShutdownCleanly()
    {
        TryEmergencyRestoreOnExit(allowUiTeardown: true);
        try { _roiEditor?.Close(); } catch { }
        try { _controlCenter?.Close(); } catch { }
        try { _picker?.Close(); } catch { }
        _tray?.Dispose();
        _coordinator?.Dispose();
        _overlayHost?.Dispose();
        ThemeManager.Instance.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }
}
