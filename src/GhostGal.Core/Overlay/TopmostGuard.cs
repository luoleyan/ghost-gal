namespace GhostGal.Core.Overlay;

public readonly record struct TopmostDecision(
    bool ShouldAssertTopmost,
    long NextCheckDelayMs,
    bool IsBackedOff,
    string? Warning);

/// <summary>
/// Port of ghost-tv's TopmostGuard:
/// - Ignores transient system windows (context menus, taskbar, IME, desktop).
/// - On real foreground change: immediate SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE) + 450ms follow-up recheck.
/// - Normal heartbeat: 750ms; after 3 consecutive occluded ticks, backs off to 2500ms with UIPI/exclusive-fullscreen warning.
/// </summary>
public sealed class TopmostGuard
{
    private static readonly HashSet<string> TransientClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "#32768",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "XamlExplorerHostIslandWindow",
        "tooltips_class32",
        "IME",
        "Default IME",
        "MSCTFIME UI",
        "Progman",
        "WorkerW",
    };

    private readonly long _recheckDelayMs;
    private readonly long _heartbeatMs;
    private readonly long _backoffHeartbeatMs;
    private readonly int _occlusionThreshold;

    private long? _pendingRecheckAtMs;
    private int _consecutiveOcclusions;
    private bool _backedOff;

    public TopmostGuard(
        long recheckDelayMs = 450,
        long heartbeatMs = 750,
        long backoffHeartbeatMs = 2500,
        int occlusionThreshold = 3)
    {
        _recheckDelayMs = recheckDelayMs;
        _heartbeatMs = heartbeatMs;
        _backoffHeartbeatMs = backoffHeartbeatMs;
        _occlusionThreshold = Math.Max(1, occlusionThreshold);
    }

    public static bool IsIgnoredTransientClass(string? className) =>
        string.IsNullOrWhiteSpace(className) || TransientClasses.Contains(className);

    public TopmostDecision OnForegroundChanged(long fgHwnd, string? fgClass, long selfHwnd, long nowMs)
    {
        if (fgHwnd == 0 || fgHwnd == selfHwnd || IsIgnoredTransientClass(fgClass))
        {
            return new TopmostDecision(false, CurrentIntervalMs(), _backedOff, null);
        }

        _pendingRecheckAtMs = nowMs + _recheckDelayMs;
        return new TopmostDecision(true, _recheckDelayMs, _backedOff, null);
    }

    public TopmostDecision OnTick(bool isOccluded, long nowMs)
    {
        if (_pendingRecheckAtMs is { } dueMs && nowMs >= dueMs)
        {
            _pendingRecheckAtMs = null;
            if (!isOccluded)
            {
                _consecutiveOcclusions = 0;
                _backedOff = false;
            }
            return new TopmostDecision(true, CurrentIntervalMs(), _backedOff, null);
        }

        if (!isOccluded)
        {
            _consecutiveOcclusions = 0;
            _backedOff = false;
            return new TopmostDecision(false, _heartbeatMs, false, null);
        }

        _consecutiveOcclusions++;
        if (_consecutiveOcclusions >= _occlusionThreshold)
        {
            _backedOff = true;
            return new TopmostDecision(
                ShouldAssertTopmost: true,
                NextCheckDelayMs: _backoffHeartbeatMs,
                IsBackedOff: true,
                Warning: "Topmost occluded repeatedly (possible exclusive fullscreen or elevated UIPI foreground window); backed off to 2500ms.");
        }

        return new TopmostDecision(true, _heartbeatMs, false, null);
    }

    public void ResetBackoff()
    {
        _consecutiveOcclusions = 0;
        _backedOff = false;
        _pendingRecheckAtMs = null;
    }

    private long CurrentIntervalMs() => _backedOff ? _backoffHeartbeatMs : _heartbeatMs;
}
