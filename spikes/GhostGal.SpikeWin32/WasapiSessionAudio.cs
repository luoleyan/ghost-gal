using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace GhostGal.SpikeWin32;

public readonly record struct ProcessAudioState(
    bool SessionFound,
    int MatchingSessionCount,
    bool IsMuted,
    float Volume,
    string? Error);

/// <summary>
/// Phase 0 WASAPI per-PID session audio controller (default eRender / eMultimedia endpoint).
/// Scope limitations documented in Phase 0: covers all sessions matching target PID on the default
/// multimedia render device; non-default output devices and dynamic session recreation mid-boss
/// are tracked as Phase 0 boundaries rather than over-abstracted.
/// </summary>
public sealed class WasapiSessionAudio
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;

    public ProcessAudioState TryGetProcessAudioState(int pid)
    {
        if (pid <= 0)
        {
            return new ProcessAudioState(false, 0, false, 1.0f, "Invalid PID.");
        }

        return RunWithCom(() =>
        {
            int count = 0;
            bool allMuted = true;
            float maxVol = 0f;

            bool enumerated = ForEachMatchingSession(pid, volume =>
            {
                count++;
                volume.GetMute(out var muted);
                volume.GetMasterVolume(out float level);
                if (!muted)
                {
                    allMuted = false;
                }
                if (level > maxVol)
                {
                    maxVol = level;
                }
            }, out string? error);

            if (!enumerated)
            {
                return new ProcessAudioState(false, 0, false, 1.0f, error);
            }

            return count > 0
                ? new ProcessAudioState(true, count, allMuted, maxVol, null)
                : new ProcessAudioState(false, 0, false, 1.0f, null);
        });
    }

    public bool TrySetProcessMute(int pid, bool mute)
    {
        if (pid <= 0)
        {
            return false;
        }

        return RunWithCom(() =>
        {
            int updated = 0;
            Guid emptyCtx = Guid.Empty;
            bool ok = ForEachMatchingSession(pid, volume =>
            {
                volume.SetMute(mute, in emptyCtx);
                updated++;
            }, out _);
            return ok && updated > 0;
        });
    }

    private static bool ForEachMatchingSession(int pid, Action<ISimpleAudioVolume> callback, out string? error)
    {
        error = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? sessionManager = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            Type? enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumType is null)
            {
                error = "MMDeviceEnumerator CLSID unavailable.";
                return false;
            }

            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);
            if (device is null)
            {
                error = "No default audio render endpoint.";
                return false;
            }

            unsafe
            {
                Guid iid = IidIAudioSessionManager2;
                device.Activate(in iid, CLSCTX.CLSCTX_ALL, null, out object managerObj);
                sessionManager = (IAudioSessionManager2)managerObj;
            }

            sessionEnum = sessionManager.GetSessionEnumerator();
            sessionEnum.GetCount(out int sessionCount);

            for (int i = 0; i < sessionCount; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    sessionEnum.GetSession(i, out ctrl);
                    if (ctrl is IAudioSessionControl2 ctrl2)
                    {
                        ctrl2.GetProcessId(out uint sessionPid);
                        if (sessionPid == (uint)pid && ctrl is ISimpleAudioVolume simpleVol)
                        {
                            callback(simpleVol);
                        }
                    }
                }
                finally
                {
                    if (ctrl is not null && Marshal.IsComObject(ctrl))
                    {
                        Marshal.ReleaseComObject(ctrl);
                    }
                }
            }

            return true;
        }
        catch (COMException ex)
        {
            error = $"WASAPI COMException 0x{ex.HResult:X8}: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            ReleaseCom(sessionEnum);
            ReleaseCom(sessionManager);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static T RunWithCom<T>(Func<T> action)
    {
        var hr = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
        bool shouldUninit = hr.Succeeded;
        try
        {
            return action();
        }
        finally
        {
            if (shouldUninit)
            {
                PInvoke.CoUninitialize();
            }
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
