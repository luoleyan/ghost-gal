using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Hotkeys;

namespace GhostGal.Core.Profiles;

public sealed class ProfileStore
{
    private const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record ProfileStoreDocument(int SchemaVersion, List<GameProfile> Profiles);

    private readonly string _filePath;
    private readonly object _lock = new();

    public string FilePath => _filePath;

    public ProfileStore(string filePath)
    {
        _filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }

    public IReadOnlyList<GameProfile> LoadAll(out string? warning)
    {
        lock (_lock)
        {
            return LoadAllLocked(out warning);
        }
    }

    public GameProfile? FindMatch(string? exePath, string exeFileName)
    {
        lock (_lock)
        {
            var profiles = LoadAllLocked(out _);
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                string key = ProfileKeyHelper.ComputeExeHash(exePath);
                var exact = profiles.FirstOrDefault(p => string.Equals(p.ProfileKey, key, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    return exact;
                }
            }

            if (!string.IsNullOrWhiteSpace(exeFileName))
            {
                return profiles.FirstOrDefault(p => string.Equals(p.ExeFileName, exeFileName.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            return null;
        }
    }

    public void UpsertAndSave(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var normalized = profile.Normalize();

        lock (_lock)
        {
            var profiles = LoadAllLocked(out _);
            int idx = profiles.FindIndex(p => string.Equals(p.ProfileKey, normalized.ProfileKey, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                profiles[idx] = normalized;
            }
            else
            {
                profiles.Add(normalized);
            }

            AtomicJsonFileHelper.WriteAtomic(_filePath, new ProfileStoreDocument(CurrentSchemaVersion, profiles), JsonOptions);
        }
    }

    public bool Delete(string profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return false;
        }

        lock (_lock)
        {
            var profiles = LoadAllLocked(out _);
            int removed = profiles.RemoveAll(p => string.Equals(p.ProfileKey, profileKey.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed <= 0)
            {
                return false;
            }

            AtomicJsonFileHelper.WriteAtomic(_filePath, new ProfileStoreDocument(CurrentSchemaVersion, profiles), JsonOptions);
            return true;
        }
    }

    private List<GameProfile> LoadAllLocked(out string? warning)
    {
        warning = null;
        if (!File.Exists(_filePath))
        {
            return new List<GameProfile>();
        }

        try
        {
            string json = File.ReadAllText(_filePath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<ProfileStoreDocument>(json, JsonOptions);
            if (doc is null || doc.SchemaVersion <= 0 || doc.SchemaVersion > CurrentSchemaVersion || doc.Profiles is null)
            {
                throw new InvalidDataException($"Profile store schema version unsupported or invalid (schema={doc?.SchemaVersion}).");
            }

            var result = new List<GameProfile>(doc.Profiles.Count);
            foreach (var item in doc.Profiles)
            {
                if (item is not null)
                {
                    result.Add(item.Normalize());
                }
            }
            return result;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentOutOfRangeException)
        {
            string backupNote = AtomicJsonFileHelper.BackupCorruptFile(_filePath);
            warning = PathSanitizer.SanitizeText($"游戏配置文件损坏，已备份并回退为空配置 ({ex.GetType().Name})。{backupNote}");
            return new List<GameProfile>();
        }
    }
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _filePath;
    private readonly object _lock = new();

    public string FilePath => _filePath;

    public AppSettingsStore(string filePath)
    {
        _filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }

    public AppSettings Load(out string? warning)
    {
        lock (_lock)
        {
            warning = null;
            if (!File.Exists(_filePath))
            {
                return AppSettings.CreateDefault();
            }

            try
            {
                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is null || loaded.SchemaVersion <= 0 || loaded.SchemaVersion > AppSettings.CurrentSchemaVersion)
                {
                    throw new InvalidDataException($"App settings schema version unsupported or invalid (schema={loaded?.SchemaVersion}).");
                }

                var custom = loaded.CustomHotkeys is null
                    ? new List<HotkeyBinding>()
                    : loaded.CustomHotkeys.Where(b => b is not null).ToList();

                return loaded with
                {
                    SchemaVersion = AppSettings.CurrentSchemaVersion,
                    CustomHotkeys = custom,
                };
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentOutOfRangeException)
            {
                string backupNote = AtomicJsonFileHelper.BackupCorruptFile(_filePath);
                warning = PathSanitizer.SanitizeText($"应用设置文件损坏，已备份并恢复默认设置 ({ex.GetType().Name})。{backupNote}");
                return AppSettings.CreateDefault();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            var normalized = settings with
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                CustomHotkeys = settings.CustomHotkeys is null
                    ? new List<HotkeyBinding>()
                    : new List<HotkeyBinding>(settings.CustomHotkeys),
            };
            AtomicJsonFileHelper.WriteAtomic(_filePath, normalized, JsonOptions);
        }
    }
}

public static class CorruptFileBackupHelper
{
    public static (bool Succeeded, bool MovedAside, string Note) TryBackupCorruptFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return (true, true, string.Empty);
            }

            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            string backupPath = $"{filePath}.corrupt.{stamp}";
            for (int suffix = 1; File.Exists(backupPath) && suffix < 100; suffix++)
            {
                backupPath = $"{filePath}.corrupt.{stamp}_{suffix}";
            }

            try
            {
                File.Move(filePath, backupPath, overwrite: false);
                return (true, true, $"备份文件: {Path.GetFileName(backupPath)}");
            }
            catch
            {
                File.Copy(filePath, backupPath, overwrite: false);
                return (true, false, $"备份文件: {Path.GetFileName(backupPath)}");
            }
        }
        catch
        {
            return (false, false, string.Empty);
        }
    }
}

internal static class AtomicJsonFileHelper
{
    public static void WriteAtomic<T>(string filePath, T payload, JsonSerializerOptions options)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = filePath + ".tmp";
        byte[] utf8Bytes = JsonSerializer.SerializeToUtf8Bytes(payload, options);

        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(utf8Bytes, 0, utf8Bytes.Length);
            fs.Flush(flushToDisk: true);
        }

        File.Move(tempPath, filePath, overwrite: true);
    }

    public static string BackupCorruptFile(string filePath) =>
        CorruptFileBackupHelper.TryBackupCorruptFile(filePath).Note;
}
