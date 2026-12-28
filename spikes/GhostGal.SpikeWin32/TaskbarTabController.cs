using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace GhostGal.SpikeWin32;

public sealed record TaskbarOperationResult(
    bool Succeeded,
    bool HostUnavailable,
    int HResult,
    string? ErrorMessage)
{
    public static TaskbarOperationResult Ok { get; } = new(true, false, 0, null);
}

public interface ITaskbarTabController
{
    TaskbarOperationResult ProbeHost();
    TaskbarOperationResult ModifyTab(long hwndValue, bool deleteTab);
}

public sealed class ShellTaskbarTabController : ITaskbarTabController
{
    private static readonly Guid ClsidTaskbarList = new("56FDF344-FD6D-11d0-958A-006097C9A090");
    private const int HResultTimeout = unchecked((int)0x800705B4); // ERROR_TIMEOUT

    public static ShellTaskbarTabController Instance { get; } = new();

    public TaskbarOperationResult ProbeHost() =>
        RunOnStaThread(() => InvokeSta(default, probeOnly: true, deleteTab: false));

    public TaskbarOperationResult ModifyTab(long hwndValue, bool deleteTab) =>
        RunOnStaThread(() => InvokeSta(new HWND((nint)hwndValue), probeOnly: false, deleteTab: deleteTab));

    private static TaskbarOperationResult RunOnStaThread(Func<TaskbarOperationResult> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return action();
        }

        TaskbarOperationResult result = new(false, false, HResultTimeout, "ITaskbarList STA worker did not complete.");
        var t = new Thread(() => result = action())
        {
            IsBackground = true,
            Name = "TaskbarListSta",
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(TimeSpan.FromSeconds(5)))
        {
            return new TaskbarOperationResult(
                Succeeded: false,
                HostUnavailable: false,
                HResult: HResultTimeout,
                ErrorMessage: "ITaskbarList STA call timed out after 5000ms (0x800705B4).");
        }
        return result;
    }

    private static TaskbarOperationResult InvokeSta(HWND hwnd, bool probeOnly, bool deleteTab)
    {
        ITaskbarList? taskbar = null;
        bool hrInitSucceeded = false;
        try
        {
            Type? type = Type.GetTypeFromCLSID(ClsidTaskbarList);
            if (type is null)
            {
                return new TaskbarOperationResult(
                    Succeeded: false,
                    HostUnavailable: true,
                    HResult: unchecked((int)0x80040154),
                    ErrorMessage: "CLSID_TaskbarList is not registered (0x80040154).");
            }

            taskbar = (ITaskbarList)Activator.CreateInstance(type)!;
            taskbar.HrInit();
            hrInitSucceeded = true;

            if (probeOnly)
            {
                return TaskbarOperationResult.Ok;
            }

            if (deleteTab)
            {
                taskbar.DeleteTab(hwnd);
            }
            else
            {
                taskbar.AddTab(hwnd);
            }
            return TaskbarOperationResult.Ok;
        }
        catch (Exception ex)
        {
            string op = !hrInitSucceeded ? "HrInit" : (deleteTab ? "DeleteTab" : "AddTab");
            return new TaskbarOperationResult(
                Succeeded: false,
                HostUnavailable: !hrInitSucceeded,
                HResult: ex.HResult,
                ErrorMessage: $"ITaskbarList::{op} failed ({ex.GetType().Name}, 0x{ex.HResult:X8}): {ex.Message}");
        }
        finally
        {
            if (taskbar is not null && Marshal.IsComObject(taskbar))
            {
                Marshal.ReleaseComObject(taskbar);
            }
        }
    }
}
