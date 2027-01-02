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

    public static string FormatMarkdownTranscript(
        IReadOnlyList<DialogueHistoryEntry> entries,
        TranslationMode mode,
        bool includeTimestamps = true)
    {
        if (entries is null || entries.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(entries.Count * 96);
        sb.AppendLine("# GhostGal Dialogue Transcript");
        sb.AppendLine();

        if (mode == TranslationMode.Bilingual)
        {
            sb.AppendLine(includeTimestamps
                ? "| Time | Speaker | Translation | Original |"
                : "| Speaker | Translation | Original |");
            sb.AppendLine(includeTimestamps
                ? "|---|---|---|---|"
                : "|---|---|---|");
        }
        else
        {
            sb.AppendLine(includeTimestamps
                ? "| Time | Speaker | Dialogue |"
                : "| Speaker | Dialogue |");
            sb.AppendLine(includeTimestamps
                ? "|---|---|---|"
                : "|---|---|");
        }

        foreach (var e in entries)
        {
            string speaker = EscapeMarkdownCell(string.IsNullOrWhiteSpace(e.Speaker) ? "—" : e.Speaker);
            string original = EscapeMarkdownCell(e.OriginalText);
            string translated = EscapeMarkdownCell(!string.IsNullOrWhiteSpace(e.TranslatedText) ? e.TranslatedText : e.OriginalText);
            string timeCol = includeTimestamps ? $"| {e.TimestampUtc.ToLocalTime():HH:mm:ss} " : string.Empty;

            if (mode == TranslationMode.Bilingual)
            {
                string transCell = EscapeMarkdownCell(string.IsNullOrWhiteSpace(e.TranslatedText) ? "—" : e.TranslatedText);
                sb.Append(timeCol).Append("| ").Append(speaker).Append(" | ").Append(transCell).Append(" | ").Append(original).AppendLine(" |");
            }
            else
            {
                string line = mode == TranslationMode.TranslatedOnly ? translated : original;
                sb.Append(timeCol).Append("| ").Append(speaker).Append(" | ").Append(line).AppendLine(" |");
            }
        }

        return sb.ToString();
    }

    private static string EscapeMarkdownCell(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text
            .Replace(@"\", @"\\", StringComparison.Ordinal)
            .Replace("\r\n", "<br/>", StringComparison.Ordinal)
            .Replace("\n", "<br/>", StringComparison.Ordinal)
            .Replace("\r", "<br/>", StringComparison.Ordinal)
            .Replace("|", @"\|", StringComparison.Ordinal);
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
