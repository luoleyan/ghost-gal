using System.Text;

namespace GhostGal.Core.Ocr;

public sealed record StabilizedDialogue(
    string NormalizedText,
    string? Speaker,
    bool IsTypewriterUpdate,
    long TimestampMs);

public sealed record DialogueHistoryEntry(
    long SequenceId,
    DateTimeOffset TimestampUtc,
    string? Speaker,
    string OriginalText,
    string? TranslatedText,
    bool FromCache,
    long OcrMs,
    long TranslateMs,
    string? ErrorNote);

/// <summary>
/// Horizontal ADV dialogue stabilizer: normalizes WinRT/ONNX CJK whitespace artifacts,
/// deduplicates adjacent identical frames, and detects in-flight typewriter prefix growth.
/// </summary>
public sealed class DialogueStabilizer
{
    private const long TypewriterWindowMs = 1500;
    private const string BuiltInControlSymbols = "▼▽▲△◆◇■□♪♫★☆▶▷◀◁●○◎►◄";

    private string _lastText = string.Empty;
    private string? _lastSpeaker;
    private long _lastEmitMs = long.MinValue;

    public static string ApplyNoiseFilter(
        string? raw,
        bool stripControlSymbols,
        IReadOnlyList<string>? customNoiseTerms)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string text = raw;
        if (customNoiseTerms is not null && customNoiseTerms.Count > 0)
        {
            int limit = Math.Min(customNoiseTerms.Count, 50);
            for (int i = 0; i < limit; i++)
            {
                string term = customNoiseTerms[i];
                if (!string.IsNullOrWhiteSpace(term))
                {
                    text = text.Replace(term, " ", StringComparison.Ordinal);
                }
            }
        }

        if (stripControlSymbols)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if (BuiltInControlSymbols.IndexOf(ch) < 0)
                {
                    sb.Append(ch);
                }
            }
            text = sb.ToString();
        }

        return NormalizeText(text);
    }

    public static string NormalizeText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var collapsed = new StringBuilder(raw.Length);
        bool prevSpace = false;
        foreach (char ch in raw)
        {
            if (ch is '\r' or '\n' or '\t' or ' ' or '\u3000')
            {
                if (!prevSpace && collapsed.Length > 0)
                {
                    collapsed.Append(' ');
                    prevSpace = true;
                }
            }
            else if (!char.IsControl(ch))
            {
                collapsed.Append(ch);
                prevSpace = false;
            }
        }

        string trimmed = collapsed.ToString().Trim();
        if (trimmed.Length < 3)
        {
            return trimmed;
        }

        // Remove spurious spaces that Windows OCR inserts between adjacent CJK glyphs/punctuation.
        var cjkClean = new StringBuilder(trimmed.Length);
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == ' ' && i > 0 && i + 1 < trimmed.Length &&
                IsCjkOrFullwidth(trimmed[i - 1]) && IsCjkOrFullwidth(trimmed[i + 1]))
            {
                continue;
            }
            cjkClean.Append(c);
        }

        return cjkClean.ToString();
    }

    public StabilizedDialogue? Process(
        string? rawText,
        string? rawSpeaker,
        long nowMs,
        bool stripControlSymbols = false,
        IReadOnlyList<string>? customNoiseTerms = null)
    {
        bool applyFilter = stripControlSymbols || (customNoiseTerms is not null && customNoiseTerms.Count > 0);
        string normalized = applyFilter
            ? ApplyNoiseFilter(rawText, stripControlSymbols, customNoiseTerms)
            : NormalizeText(rawText);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        string? speaker = string.IsNullOrWhiteSpace(rawSpeaker)
            ? null
            : (applyFilter ? ApplyNoiseFilter(rawSpeaker, stripControlSymbols, customNoiseTerms) : NormalizeText(rawSpeaker));
        if (string.IsNullOrWhiteSpace(speaker))
        {
            speaker = null;
        }
        if (string.Equals(normalized, _lastText, StringComparison.Ordinal) &&
            string.Equals(speaker, _lastSpeaker, StringComparison.Ordinal))
        {
            return null;
        }

        bool isTypewriter =
            !string.IsNullOrEmpty(_lastText) &&
            (nowMs - _lastEmitMs) <= TypewriterWindowMs &&
            string.Equals(speaker, _lastSpeaker, StringComparison.Ordinal) &&
            normalized.Length > _lastText.Length &&
            normalized.StartsWith(_lastText, StringComparison.Ordinal);

        _lastText = normalized;
        _lastSpeaker = speaker;
        _lastEmitMs = nowMs;
        return new StabilizedDialogue(normalized, speaker, isTypewriter, nowMs);
    }

    public void Reset()
    {
        _lastText = string.Empty;
        _lastSpeaker = null;
        _lastEmitMs = long.MinValue;
    }

    private static bool IsCjkOrFullwidth(char ch) =>
        (ch >= '\u3000' && ch <= '\u30FF') || // CJK punctuation, Hiragana, Katakana
        (ch >= '\u4E00' && ch <= '\u9FFF') || // CJK Unified Ideographs
        (ch >= '\uFF00' && ch <= '\uFFEF');   // Fullwidth forms
}

public sealed class DialogueHistoryRing
{
    private readonly object _lock = new();
    private readonly List<DialogueHistoryEntry> _entries;
    private readonly int _capacity;
    private long _nextSeq;

    public DialogueHistoryRing(int capacity = 200)
    {
        _capacity = Math.Max(1, capacity);
        _entries = new List<DialogueHistoryEntry>(_capacity);
    }

    public DialogueHistoryEntry UpsertLatest(
        StabilizedDialogue dialogue,
        string? translatedText,
        bool fromCache,
        long ocrMs,
        long translateMs,
        string? errorNote)
    {
        lock (_lock)
        {
            if (dialogue.IsTypewriterUpdate && _entries.Count > 0)
            {
                var prev = _entries[^1];
                var updated = prev with
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Speaker = dialogue.Speaker ?? prev.Speaker,
                    OriginalText = dialogue.NormalizedText,
                    TranslatedText = translatedText ?? prev.TranslatedText,
                    FromCache = fromCache,
                    OcrMs = ocrMs,
                    TranslateMs = translateMs,
                    ErrorNote = errorNote,
                };
                _entries[^1] = updated;
                return updated;
            }

            long seq = ++_nextSeq;
            var entry = new DialogueHistoryEntry(
                seq,
                DateTimeOffset.UtcNow,
                dialogue.Speaker,
                dialogue.NormalizedText,
                translatedText,
                fromCache,
                ocrMs,
                translateMs,
                errorNote);

            if (_entries.Count >= _capacity)
            {
                _entries.RemoveAt(0);
            }
            _entries.Add(entry);
            return entry;
        }
    }

    public DialogueHistoryEntry? UpdateTranslation(
        long sequenceId,
        string? translatedText,
        bool fromCache,
        long translateMs,
        string? errorNote)
    {
        lock (_lock)
        {
            int idx = _entries.FindLastIndex(e => e.SequenceId == sequenceId);
            if (idx < 0) return null;

            var updated = _entries[idx] with
            {
                TranslatedText = translatedText ?? _entries[idx].TranslatedText,
                FromCache = fromCache,
                TranslateMs = translateMs,
                ErrorNote = errorNote,
            };
            _entries[idx] = updated;
            return updated;
        }
    }

    public IReadOnlyList<string> GetRecentSourceContext(int count, long excludeSequenceId = -1)
    {
        if (count <= 0) return [];
        lock (_lock)
        {
            var list = new List<string>(count);
            for (int i = _entries.Count - 1; i >= 0 && list.Count < count; i--)
            {
                if (_entries[i].SequenceId == excludeSequenceId) continue;
                list.Add(_entries[i].OriginalText);
            }
            list.Reverse();
            return list;
        }
    }

    public IReadOnlyList<DialogueHistoryEntry> Snapshot()
    {
        lock (_lock)
        {
            return _entries.ToArray();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}
