using System.Text;

namespace GhostGal.Core.Ocr;

/// <summary>
/// Pure multi-token search filter and plain-text transcript formatter for the 200-entry dialogue history drawer.
/// </summary>
public static class DialogueHistorySearchFilter
{
    public static IReadOnlyList<DialogueHistoryEntry> Filter(
        IReadOnlyList<DialogueHistoryEntry> entries,
        string? query)
    {
        if (entries is null || entries.Count == 0)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return entries;
        }

        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return entries;
        }

        var matched = new List<DialogueHistoryEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (MatchesAllTokens(entry, tokens))
            {
                matched.Add(entry);
            }
        }

        return matched;
    }

    public static string FormatTranscript(
        IReadOnlyList<DialogueHistoryEntry> entries,
        TranslationMode mode,
        bool includeTimestamps = true)
    {
        if (entries is null || entries.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(entries.Count * 64);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (i > 0)
            {
                sb.AppendLine();
            }

            if (includeTimestamps)
            {
                sb.Append('[').Append(e.TimestampUtc.ToLocalTime().ToString("HH:mm:ss")).Append("] ");
            }

            if (!string.IsNullOrWhiteSpace(e.Speaker))
            {
                sb.Append('[').Append(e.Speaker).Append("] ");
            }

            switch (mode)
            {
                case TranslationMode.TranslatedOnly:
                    sb.Append(!string.IsNullOrWhiteSpace(e.TranslatedText) ? e.TranslatedText : e.OriginalText);
                    break;

                case TranslationMode.Bilingual:
                    if (!string.IsNullOrWhiteSpace(e.TranslatedText))
                    {
                        sb.AppendLine(e.TranslatedText);
                        sb.Append("  ").Append(e.OriginalText);
                    }
                    else
                    {
                        sb.Append(e.OriginalText);
                    }
                    break;

                default:
                    sb.Append(e.OriginalText);
                    break;
            }
        }

        return sb.ToString();
    }

    private static bool MatchesAllTokens(DialogueHistoryEntry entry, string[] tokens)
    {
        foreach (string token in tokens)
        {
            bool hit =
                (!string.IsNullOrWhiteSpace(entry.Speaker) &&
                 entry.Speaker.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(entry.OriginalText) &&
                 entry.OriginalText.Contains(token, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(entry.TranslatedText) &&
                 entry.TranslatedText.Contains(token, StringComparison.OrdinalIgnoreCase));

            if (!hit)
            {
                return false;
            }
        }

        return true;
    }
}
