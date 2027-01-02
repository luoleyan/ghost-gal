using System.Text;

namespace GhostGal.Core.Diagnostics;

/// <summary>
/// Produces a self-contained, path- and secret-sanitized diagnostic bundle suitable for issue reporting.
/// </summary>
public static class DiagnosticBundleBuilder
{
    public static string Build(
        string appVersion,
        string osDescription,
        string dotnetDescription,
        string renderBackend,
        string borderlessStatus,
        string stowStrategy,
        string viewMode,
        string? activeWarnings,
        IReadOnlyList<string> hotkeysSummary,
        IReadOnlyList<DiagnosticLogEntry> entries,
        IReadOnlyList<string?>? secretsToScrub = null,
        string? targetVolumeSummary = null,
        string? cacheStatsSummary = null)
    {
        var sb = new StringBuilder(2048);
        sb.AppendLine($"=== GhostGal Diagnostic Bundle (v{appVersion}) ===");
        sb.AppendLine($"GeneratedAtUtc: {DateTimeOffset.UtcNow:O}");
        sb.AppendLine($"OS: {osDescription}");
        sb.AppendLine($"Runtime: {dotnetDescription}");
        sb.AppendLine($"RenderBackend: {renderBackend}");
        sb.AppendLine($"WgcBorderlessStatus: {borderlessStatus}");
        sb.AppendLine($"StowStrategy: {stowStrategy}");
        sb.AppendLine($"ViewMode: {viewMode}");
        if (!string.IsNullOrWhiteSpace(targetVolumeSummary))
        {
            sb.AppendLine($"TargetVolume: {targetVolumeSummary}");
        }
        if (!string.IsNullOrWhiteSpace(cacheStatsSummary))
        {
            sb.AppendLine($"TranslationCache: {cacheStatsSummary}");
        }
        sb.AppendLine($"ActiveWarnings: {(string.IsNullOrWhiteSpace(activeWarnings) ? "None" : activeWarnings)}");
        sb.AppendLine();

        sb.AppendLine("--- Global Hotkeys ---");
        if (hotkeysSummary.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (string line in hotkeysSummary)
            {
                sb.AppendLine(line);
            }
        }
        sb.AppendLine();

        sb.AppendLine($"--- Recent Logs ({entries.Count}) ---");
        foreach (var entry in entries)
        {
            sb.AppendLine($"[{entry.TimestampUtc:HH:mm:ss.fff}] [{entry.Level}] {entry.Message}");
        }

        string text = PathSanitizer.SanitizeText(sb.ToString());
        if (secretsToScrub is not null)
        {
            foreach (string? secret in secretsToScrub)
            {
                if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 4)
                {
                    text = PathSanitizer.ScrubSecret(text, secret);
                }
            }
        }

        return text;
    }
}
