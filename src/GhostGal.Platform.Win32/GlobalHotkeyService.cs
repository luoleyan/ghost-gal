using System.Runtime.InteropServices;
using GhostGal.Core.Hotkeys;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace GhostGal.Platform.Win32;

public sealed record HotkeyRegistrationResult(
    int HotkeyId,
    HotkeyBinding Binding,
    bool Succeeded,
    int Win32Error,
    string? ErrorMessage);

/// <summary>
/// Strictly zero-hook global hotkey service backed exclusively by RegisterHotKey / UnregisterHotKey.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<int, HotkeyAction> _registered = new();
    private nint _hostHwnd;
    private int _nextId = 0x5100;

    public IReadOnlyList<HotkeyRegistrationResult> RegisterAll(nint hostHwnd, IReadOnlyList<HotkeyBinding> bindings)
    {
        lock (_lock)
        {
            UnregisterAllLocked();
            _hostHwnd = hostHwnd;
            var results = new List<HotkeyRegistrationResult>(bindings.Count);

            foreach (var binding in bindings)
            {
                if (binding.VirtualKey == 0) continue;

                int id = _nextId++;
                bool ok = PInvoke.RegisterHotKey(
                    new HWND(hostHwnd),
                    id,
                    (HOT_KEY_MODIFIERS)binding.Modifiers,
                    binding.VirtualKey);

                if (ok)
                {
                    _registered[id] = binding.Action;
                    results.Add(new HotkeyRegistrationResult(id, binding, true, 0, null));
                }
                else
                {
                    int err = Marshal.GetLastWin32Error();
                    string msg = err == 1409
                        ? $"Hotkey conflict for {binding.Action} (already registered by another app; Win32 err 1409)."
                        : $"RegisterHotKey failed for {binding.Action} (Win32 err {err}).";
                    results.Add(new HotkeyRegistrationResult(id, binding, false, err, msg));
                }
            }

            return results;
        }
    }

    public bool TryResolveWmHotkey(int hotkeyId, out HotkeyAction action)
    {
        lock (_lock)
        {
            return _registered.TryGetValue(hotkeyId, out action);
        }
    }

    public void UnregisterAll()
    {
        lock (_lock)
        {
            UnregisterAllLocked();
        }
    }

    private void UnregisterAllLocked()
    {
        var hwnd = new HWND(_hostHwnd);
        foreach (int id in _registered.Keys)
        {
            PInvoke.UnregisterHotKey(hwnd, id);
        }
        _registered.Clear();
        _nextId = 0x5100;
    }

    public void Dispose() => UnregisterAll();
}
