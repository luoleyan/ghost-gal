namespace GhostGal.Core.Overlay;

/// <summary>
/// Keyed active-warning aggregator so independent non-fatal warnings (e.g. hotkey conflict, WDA failure,
/// borderless degradation, topmost occlusion) never overwrite one another and clear independently.
/// </summary>
public sealed class WarningAggregator
{
    private readonly object _sync = new();
    private readonly List<(string Key, string Message)> _entries = [];

    public void Set(string key, string? message)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_sync)
        {
            int idx = _entries.FindIndex(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(message))
            {
                if (idx >= 0) _entries.RemoveAt(idx);
                return;
            }

            string trimmed = message.Trim();
            if (idx >= 0)
            {
                _entries[idx] = (_entries[idx].Key, trimmed);
            }
            else
            {
                _entries.Add((key, trimmed));
            }
        }
    }

    public void Clear(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_sync)
        {
            int idx = _entries.FindIndex(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _entries.RemoveAt(idx);
        }
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    public string? FormatCombined()
    {
        lock (_sync)
        {
            return _entries.Count == 0
                ? null
                : string.Join(" | ", _entries.Select(e => e.Message));
        }
    }
}
