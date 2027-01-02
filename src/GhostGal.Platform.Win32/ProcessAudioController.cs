using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace GhostGal.Platform.Win32;

public readonly record struct ProcessAudioState(
    bool SessionFound,
    int MatchedSessionCount,
    bool IsMuted,
    float Volume,
    string? Error);

public interface IProcessAudioController
{
    ProcessAudioState TryGetProcessAudioState(int targetPid);
    bool TrySetProcessMute(int targetPid, bool muted);
    bool TrySetProcessVolume(int targetPid, float volume01);
}

/// <summary>
/// WASAPI per-process audio session controller targeting the default eRender/eMultimedia endpoint.
/// Touches ONLY sessions matching the exact target PID; unrelated process sessions remain untouched.
/// </summary>
public sealed class WasapiProcessAudioController : IProcessAudioController
{
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidIAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;

    public ProcessAudioState TryGetProcessAudioState(int targetPid)
    {
        if (targetPid <= 0) return new ProcessAudioState(false, 0, false, 1.0f, null);

        return ExecuteOnComContext(() =>
        {
            int matched = 0;
            bool allMuted = true;
            float volume = 1.0f;

            WithMatchingSessions(targetPid, simpleVolume =>
            {
                matched++;
                simpleVolume.GetMute(out BOOL isMuted);
                simpleVolume.GetMasterVolume(out float vol);
                if (!isMuted) allMuted = false;
                volume = vol;
            });

            return matched > 0
                ? new ProcessAudioState(true, matched, allMuted, volume, null)
                : new ProcessAudioState(false, 0, false, 1.0f, null);
        }, ex => new ProcessAudioState(false, 0, false, 1.0f, ex.Message));
    }

    public bool TrySetProcessMute(int targetPid, bool muted)
    {
        if (targetPid <= 0) return false;

        return ExecuteOnComContext(() =>
        {
            int matched = 0;
            bool anyFailed = false;
            Guid eventCtx = Guid.Empty;
            WithMatchingSessions(targetPid, simpleVolume =>
            {
                matched++;
                try
                {
                    simpleVolume.SetMute(muted, in eventCtx);
                }
                catch
                {
                    anyFailed = true;
                }
            });
            return matched > 0 && !anyFailed;
        }, _ => false);
    }

    public bool TrySetProcessVolume(int targetPid, float volume01)
    {
        if (targetPid <= 0 || !float.IsFinite(volume01)) return false;
        float clamped = Math.Clamp(volume01, 0.0f, 1.0f);

        return ExecuteOnComContext(() =>
        {
            int matched = 0;
            bool anyFailed = false;
            Guid eventCtx = Guid.Empty;
            WithMatchingSessions(targetPid, simpleVolume =>
            {
                matched++;
                try
                {
                    simpleVolume.SetMasterVolume(clamped, in eventCtx);
                }
                catch
                {
                    anyFailed = true;
                }
            });
            return matched > 0 && !anyFailed;
        }, _ => false);
    }

    private static void WithMatchingSessions(int targetPid, Action<ISimpleAudioVolume> onMatch)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? sessionMgr = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            Type? enumType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumType is null) return;

            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType)!;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);

            Guid iid = IidIAudioSessionManager2;
            unsafe
            {
                device.Activate(in iid, CLSCTX.CLSCTX_ALL, null, out object mgrObj);
                sessionMgr = (IAudioSessionManager2)mgrObj;
            }

            sessionEnum = sessionMgr.GetSessionEnumerator();
            sessionEnum.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? control = null;
                try
                {
                    sessionEnum.GetSession(i, out control);
                    if (control is IAudioSessionControl2 control2)
                    {
                        control2.GetProcessId(out uint pid);
                        if (pid == (uint)targetPid && control is ISimpleAudioVolume vol)
                        {
                            onMatch(vol);
                        }
                    }
                }
                finally
                {
                    ReleaseCom(control);
                }
            }
        }
        finally
        {
            ReleaseCom(sessionEnum);
            ReleaseCom(sessionMgr);
            ReleaseCom(device);
            ReleaseCom(enumerator);
        }
    }

    private static T ExecuteOnComContext<T>(Func<T> action, Func<Exception, T> onError)
    {
        var hr = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
        bool needUninit = hr.Succeeded;
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            return onError(ex);
        }
        finally
        {
            if (needUninit) PInvoke.CoUninitialize();
        }
    }

    private static void ReleaseCom(object? comObj)
    {
        if (comObj is not null && Marshal.IsComObject(comObj))
        {
            Marshal.ReleaseComObject(comObj);
        }
    }
}
