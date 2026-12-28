using System.Text.Json;
using System.Text.Json.Serialization;

namespace GhostGal.Core.Recovery;

public static class RecoveryJournalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteAtomic(string journalPath, RecoveryJournal journal)
    {
        string? dir = Path.GetDirectoryName(journalPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = journalPath + ".tmp";
        string json = JsonSerializer.Serialize(journal, JsonOptions);

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        File.Move(tempPath, journalPath, overwrite: true);
    }

    public static RecoveryJournal? TryLoad(string journalPath)
    {
        if (!File.Exists(journalPath))
        {
            return null;
        }

        string json = File.ReadAllText(journalPath);
        var journal = JsonSerializer.Deserialize<RecoveryJournal>(json, JsonOptions);
        if (journal is null ||
            journal.Identity is null ||
            journal.OriginalSnapshot is null ||
            journal.Stages is null ||
            journal.Identity.Pid <= 0 ||
            journal.Identity.Hwnd == 0 ||
            string.IsNullOrWhiteSpace(journal.Identity.NormalizedExePath))
        {
            throw new InvalidDataException(
                "Recovery journal JSON is missing required schema fields (Identity, OriginalSnapshot, or Stages).");
        }

        return journal;
    }

    public static bool HasJournalFile(string journalPath) => File.Exists(journalPath);

    /// <summary>
    /// Fail-closed guard: refuses starting a new attach/stow if any unresolved or corrupt journal exists.
    /// </summary>
    public static void EnsureNoUnresolvedJournal(string journalPath)
    {
        if (!File.Exists(journalPath))
        {
            return;
        }

        RecoveryJournal? existing;
        try
        {
            existing = TryLoad(journalPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            throw new InvalidOperationException(
                "An unreadable, corrupt, or incomplete recovery journal exists on disk. Resolve or inspect it before attaching a new target.",
                ex);
        }

        if (existing is null || !RecoveryStateMachine.CanDeleteJournal(existing, IdentityVerificationStatus.IdentityMatched))
        {
            throw new InvalidOperationException(
                "An unresolved recovery journal already exists on disk. Recover or resolve it before starting a new attach.");
        }
    }

    public static bool TryDeleteIfSafe(
        string journalPath,
        RecoveryJournal journal,
        IdentityVerificationStatus identityStatus)
    {
        if (!RecoveryStateMachine.CanDeleteJournal(journal, identityStatus))
        {
            return false;
        }

        if (File.Exists(journalPath))
        {
            File.Delete(journalPath);
        }

        return true;
    }
}
