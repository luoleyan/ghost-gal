using System.IO;
using System.Windows;

namespace GhostGal.Spike2.WpfD3D11;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        string errPath = Path.Combine(Path.GetTempPath(), "ghostgal-spike2-unhandled.txt");
        if (File.Exists(errPath)) { try { File.Delete(errPath); } catch { } }
        DispatcherUnhandledException += (_, exArgs) =>
        {
            File.WriteAllText(errPath, exArgs.Exception.ToString());
            exArgs.Handled = true;
            Shutdown(99);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            File.WriteAllText(errPath, exArgs.ExceptionObject?.ToString() ?? "Unknown");
        };

        base.OnStartup(e);

        bool useWpfWindowHost = e.Args.Contains("--host=wpf-window", StringComparer.OrdinalIgnoreCase);
        bool autoTest = e.Args.Contains("--auto-test", StringComparer.OrdinalIgnoreCase);

        if (!useWpfWindowHost && autoTest)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await NativeSpike2Runner.RunAsync(e.Args);
            Shutdown(code);
            return;
        }

        var window = new MainWindow(e.Args);
        MainWindow = window;
        window.Show();
    }
}
