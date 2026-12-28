using System.Runtime.InteropServices;
using GhostGal.SpikeCommon.Telemetry;
using GhostGal.SpikeWin32;
using Vortice.DXGI;

namespace GhostGal.Spike3.InputDpi;

public static class DpiContextProbe
{
    public static EnvironmentSnapshot Capture(long referenceHwnd = 0)
    {
        string gpu = "Unknown";
        var monitors = new List<MonitorSnapshot>();

        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            if (factory.EnumAdapters1(0, out var adapter).Success && adapter is not null)
            {
                using (adapter)
                {
                    gpu = adapter.Description1.Description;
                    uint idx = 0;
                    while (adapter.EnumOutputs(idx, out var output).Success && output is not null)
                    {
                        using (output)
                        {
                            var desc = output.Description;
                            var rc = desc.DesktopCoordinates;
                            int w = rc.Right - rc.Left;
                            int h = rc.Bottom - rc.Top;
                            bool isPrimary = rc.Left == 0 && rc.Top == 0;
                            uint dpi = referenceHwnd != 0 ? TargetWindowInspector.GetWindowDpi(referenceHwnd) : 96u;
                            monitors.Add(new MonitorSnapshot(
                                DeviceLabel: $"DISPLAY{idx + 1}",
                                IsPrimary: isPrimary,
                                Width: w,
                                Height: h,
                                DpiX: dpi,
                                DpiY: dpi));
                        }
                        idx++;
                    }
                }
            }
        }
        catch
        {
        }

        uint primaryDpi = referenceHwnd != 0 ? TargetWindowInspector.GetWindowDpi(referenceHwnd) : 96u;
        return new EnvironmentSnapshot(
            OsVersion: Environment.OSVersion.VersionString,
            OsBuild: Environment.OSVersion.Version.Build.ToString(),
            DotNetRuntime: RuntimeInformation.FrameworkDescription,
            CompileTargetFramework: "net10.0-windows10.0.26100.0",
            SupportedOsPlatformVersion: "10.0.19041.0",
            CpuDescription: $"{Environment.ProcessorCount} logical cores ({RuntimeInformation.ProcessArchitecture})",
            GpuDescription: gpu,
            MonitorCount: Math.Max(1, monitors.Count),
            Monitors: monitors,
            ProcessDpiAwareness: "PerMonitorV2",
            PrimaryWindowDpi: primaryDpi);
    }
}
