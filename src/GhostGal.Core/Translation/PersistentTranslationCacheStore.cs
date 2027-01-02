using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GhostGal.Core.Diagnostics;

namespace GhostGal.Core.Translation;

/// <summary>
/// Atomic, path-traversal-proof per-game persistent LRU translation cache store.
/// Stores strictly SHA-256 cache keys -> translated strings (zero API keys, zero local paths).
/// Corrupt cache files are backed up once as .corrupt.* and treated non-fatally as empty.
/// </summary>
public sealed class PersistentTranslationCacheStore
{
    private sealed record PersistedCacheEnvelope(
        int SchemaVersion,
        DateTimeOffset UpdatedAtUtc,
        List<PersistedCacheItem> Entries);

    private sealed record PersistedCacheItem(string Key, string Value);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _cacheDir;
    private readonly int _maxEntries;

    public string CacheDirectory => _cacheDir;
    public int MaxEntries => _maxEntries;

    public PersistentTranslationCacheStore(string cacheDirectory, int maxEntries = 2000)
    {
        if (string.IsNullOrWhiteSpace(cacheDirectory))
        {
            throw new ArgumentException("Cache directory cannot be empty.", nameof(cacheDirectory));
        }

        _cacheDir = Path.GetFullPath(cacheDirectory);
        _maxEntries = Math.Clamp(maxEntries, 16, 10000);
    }

    public string ResolveSafeCacheFilePath(string? profileKey)
    {
        string safeName = SanitizeProfileKeyForFileName(profileKey);
        string full = Path.GetFullPath(Path.Combine(_cacheDir, $"{safeName}.json"));
        string rootWithSep = _cacheDir.EndsWith(Path.DirectorySeparatorChar)
            ? _cacheDir
            : _cacheDir + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            string fallback = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileKey ?? "default"))).ToLowerInvariant();
            full = Path.Combine(_cacheDir, $"{fallback}.json");
        }
        return full;
    }

    public IReadOnlyList<KeyValuePair<string, string>> Load(string profileKey, out string? warning)
    {
        warning = null;
        string filePath = ResolveSafeCacheFilePath(profileKey);
        if (!File.Exists(filePath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            var env = JsonSerializer.Deserialize<PersistedCacheEnvelope>(json, JsonOptions);
            if (env?.Entries is null)
            {
                return [];
            }

            var list = new List<KeyValuePair<string, string>>(Math.Min(env.Entries.Count, _maxEntries));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in env.Entries)
            {
                if (list.Count >= _maxEntries) break;
                if (item is null || string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Value)) continue;
                if (seen.Add(item.Key))
                {
                    list.Add(new KeyValuePair<string, string>(item.Key, item.Value));
                }
            }
            return list;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            TryBackupCorruptFile(filePath);
            warning = $"译文缓存文件损坏已自动备份并重置: {PathSanitizer.SanitizeText(ex.Message)}";
            return [];
        }
        catch (Exception ex)
        {
            warning = $"读取译文缓存失败（已回退空缓存）: {PathSanitizer.SanitizeText(ex.Message)}";
            return [];
        }
    }

    public void Save(string profileKey, IReadOnlyList<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Directory.CreateDirectory(_cacheDir);

        string filePath = ResolveSafeCacheFilePath(profileKey);
        var bounded = new List<PersistedCacheItem>(Math.Min(entries.Count, _maxEntries));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kvp in entries)
        {
            if (bounded.Count >= _maxEntries) break;
            if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value)) continue;
            if (seen.Add(kvp.Key))
            {
                bounded.Add(new PersistedCacheItem(kvp.Key, kvp.Value));
            }
        }

        var envelope = new PersistedCacheEnvelope(1, DateTimeOffset.UtcNow, bounded);
        string json = JsonSerializer.Serialize(envelope, JsonOptions);
        string tmp = filePath + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, filePath, overwrite: true);
    }

    public void Delete(string profileKey)
    {
        string filePath = ResolveSafeCacheFilePath(profileKey);
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
        }
    }

    private static string SanitizeProfileKeyForFileName(string? profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return "default";
        }

        string trimmed = profileKey.Trim().ToLowerInvariant();
        if (trimmed.Length <= 64 && trimmed.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-'))
        {
            return trimmed;
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trimmed))).ToLowerInvariant();
    }

    private static void TryBackupCorruptFile(string filePath)
    {
        try
        {
            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
            string backup = $"{filePath}.corrupt.{stamp}";
            File.Move(filePath, backup, overwrite: true);
        }
        catch
        {
        }
    }
}
