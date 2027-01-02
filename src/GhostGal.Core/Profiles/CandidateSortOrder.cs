namespace GhostGal.Core.Profiles;

/// <summary>
/// Stable priority ordering for target window picker candidates:
/// accessible last-attached game first, then accessible saved-profile games, then ordinary accessible windows,
/// followed by UIPI-elevated windows.
/// </summary>
public static class CandidateSortOrder
{
    public static IReadOnlyList<T> OrderCandidates<T>(
        IEnumerable<T> source,
        Func<T, bool> hasSavedProfile,
        Func<T, bool> isLastAttached,
        Func<T, bool> isElevated)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(hasSavedProfile);
        ArgumentNullException.ThrowIfNull(isLastAttached);
        ArgumentNullException.ThrowIfNull(isElevated);

        return source
            .OrderBy(item =>
            {
                bool elevated = isElevated(item);
                bool last = isLastAttached(item);
                bool saved = hasSavedProfile(item);
                if (!elevated)
                {
                    if (last) return 0;
                    if (saved) return 1;
                    return 2;
                }

                return (last || saved) ? 3 : 4;
            })
            .ToArray();
    }
}
