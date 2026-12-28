using System.Text.Json;
using System.Text.Json.Serialization;

namespace GhostGal.SpikeCommon.Recovery;

public static class RecoveryJournalStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void WriteAtomic(string path, RecoveryJournal journal)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmpPath = path + ".tmp";
        string json = JsonSerializer.Serialize(journal, JsonOptions);
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(fs))
        {
            writer.Write(json);
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        File.Move(tmpPath, path, overwrite: true);
    }

    public static RecoveryJournal? TryLoad(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<RecoveryJournal>(json, JsonOptions);
    }

    /// <summary>
    /// Refuses a new attach/stow if an unresolved recovery journal already exists on disk.
    /// </summary>
    public static void EnsureNoUnresolvedJournal(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        RecoveryJournal? existing = TryLoad(path);
        if (existing is null)
        {
            throw new InvalidOperationException(
                $"An unreadable unresolved recovery journal exists at '{Path.GetFileName(path)}'. Recover or clear it before starting a new stow.");
        }

        if (RecoveryStateMachine.GetKeysRequiringRestore(existing).Count > 0)
        {
            throw new InvalidOperationException(
                $"An unresolved recovery journal already exists for PID {existing.Identity.Pid}. Execute recovery before starting a new attach/stow.");
        }
    }

    public static bool TryDeleteIfSafe(
        string path,
        RecoveryJournal journal,
        IdentityVerificationStatus identityStatus)
    {
        if (!RecoveryStateMachine.CanDeleteJournal(journal, identityStatus))
        {
            return false;
        }

        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return true;
    }
}
