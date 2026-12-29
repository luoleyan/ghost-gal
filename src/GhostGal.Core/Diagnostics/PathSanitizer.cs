using System.Text.RegularExpressions;

namespace GhostGal.Core.Diagnostics;

public static partial class PathSanitizer
{
    [GeneratedRegex(@"\\\\[^\\\s/:*?""<>|\r\n]+\\[^\\/:*?""<>|\r\n]+(?:\\[^\\/:*?""<>|\r\n]+)*(?:\.[A-Za-z0-9]{1,8})?", RegexOptions.Compiled)]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)*", RegexOptions.Compiled)]
    private static partial Regex WindowsDirRegex();

    public static string SanitizeExecutablePath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return "<UNKNOWN>";
        }

        string fileName = Path.GetFileName(fullPath.Trim());
        return string.IsNullOrWhiteSpace(fileName) ? "<REDACTED>" : $@"<REDACTED>\{fileName}";
    }

    public static string SanitizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        string withoutUnc = UncPathRegex().Replace(text, "<REDACTED_UNC>");
        return WindowsDirRegex().Replace(withoutUnc, @"<REDACTED>\");
    }

    public static string ScrubSecret(string text, string? secret)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        string cleaned = text;
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
        {
            cleaned = cleaned.Replace(secret, "<REDACTED_SECRET>", StringComparison.Ordinal);
        }
        return SanitizeText(cleaned);
    }
}

public sealed record DiagnosticLogEntry(DateTimeOffset TimestampUtc, string Level, string Message);

public sealed class DiagnosticLogRing
{
    private readonly object _lock = new();
    private readonly Queue<DiagnosticLogEntry> _entries;
    private readonly int _capacity;

    public DiagnosticLogRing(int capacity = 200)
    {
        _capacity = Math.Max(1, capacity);
        _entries = new Queue<DiagnosticLogEntry>(_capacity);
    }

    public void Add(string level, string message)
    {
        string sanitized = PathSanitizer.SanitizeText(message);
        lock (_lock)
        {
            if (_entries.Count >= _capacity)
            {
                _entries.Dequeue();
            }
            _entries.Enqueue(new DiagnosticLogEntry(DateTimeOffset.UtcNow, level, sanitized));
        }
    }

    public IReadOnlyList<DiagnosticLogEntry> Snapshot()
    {
        lock (_lock)
        {
            return _entries.ToArray();
        }
    }
}
