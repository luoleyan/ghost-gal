using System.Threading;
using System.Windows;
using GhostGal.App.Hosting;
using GhostGal.App.Services;

namespace GhostGal.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private NativeOverlayWindowHost? _overlayHost;
    private AppLifecycleCoordinator? _coordinator;
    private TrayIconService? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\GhostGal_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show("GhostGal 已在运行（请查看系统托盘图标）。", "GhostGal", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        _coordinator = new AppLifecycleCoordinator();
        _overlayHost = new NativeOverlayWindowHost();
        _overlayHost.SetVisible(false);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            TryEmergencyRestoreOnExit();
            exArgs.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => TryEmergencyRestoreOnExit();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryEmergencyRestoreOnExit();

        _tray = new TrayIconService();
        _tray.HideBossRequested += () => _coordinator.EnterBossHidden();
        _tray.ShowFromBossRequested += () => _ = _coordinator.ExitBossHiddenAsync();
        _tray.ToggleClickThroughRequested += () => _coordinator.ToggleClickThrough();
        _tray.EmergencyRestoreRequested += () =>
        {
            var report = _coordinator.DetachAndRestore();
            _tray.ShowBalloon("GhostGal 应急恢复", report.Summary);
        };
        _tray.ExitRequested += ShutdownCleanly;
        _overlayHost.CloseRequested += () => _coordinator.DetachAndRestore();
    }

    private void TryEmergencyRestoreOnExit()
    {
        try { _coordinator?.DetachAndRestore(); } catch { }
    }

    private void ShutdownCleanly()
    {
        TryEmergencyRestoreOnExit();
        _tray?.Dispose();
        _coordinator?.Dispose();
        _overlayHost?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown(0);
    }
}
