using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GhostGal.Core.Translation;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace GhostGal.Platform.Win32;

/// <summary>
/// Zero-NuGet Windows DPAPI (CurrentUser) encrypted secret store backed by native CryptProtectData/CryptUnprotectData.
/// Plaintext API keys never touch settings.json or unencrypted disk files.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private const uint CryptProtectUiForbidden = 0x01;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("GhostGal.DPAPI.CurrentUser.v1");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record SecretFileDocument(int SchemaVersion, Dictionary<string, string> CipherBlobs);

    private readonly string _filePath;
    private readonly object _lock = new();

    public DpapiSecretStore(string filePath)
    {
        _filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }

    public bool HasSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        lock (_lock)
        {
            var map = LoadMapLocked();
            return map.TryGetValue(key.Trim().ToLowerInvariant(), out string? blob) && !string.IsNullOrWhiteSpace(blob);
        }
    }

    public string? GetSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        lock (_lock)
        {
            var map = LoadMapLocked();
            if (!map.TryGetValue(key.Trim().ToLowerInvariant(), out string? base64) || string.IsNullOrWhiteSpace(base64))
            {
                return null;
            }

            try
            {
                byte[] cipher = Convert.FromBase64String(base64);
                byte[]? plain = UnprotectBytes(cipher);
                if (plain is null) return null;
                try
                {
                    return Encoding.UTF8.GetString(plain);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plain);
                }
            }
            catch
            {
                return null;
            }
        }
    }

    public void SetSecret(string key, string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Secret key cannot be empty.", nameof(key));
        string normalizedKey = key.Trim().ToLowerInvariant();

        lock (_lock)
        {
            var map = LoadMapLocked();
            if (string.IsNullOrEmpty(plaintext))
            {
                if (!map.Remove(normalizedKey)) return;
            }
            else
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
                try
                {
                    byte[] cipher = ProtectBytes(plainBytes);
                    map[normalizedKey] = Convert.ToBase64String(cipher);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plainBytes);
                }
            }

            SaveMapAtomicLocked(map);
        }
    }

    private Dictionary<string, string> LoadMapLocked()
    {
        if (!File.Exists(_filePath))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            string json = File.ReadAllText(_filePath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<SecretFileDocument>(json, JsonOptions);
            if (doc is null || doc.SchemaVersion != 1 || doc.CipherBlobs is null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            return new Dictionary<string, string>(doc.CipherBlobs, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveMapAtomicLocked(Dictionary<string, string> map)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

        string tmp = _filePath + ".tmp";
        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(new SecretFileDocument(1, map), JsonOptions);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(utf8, 0, utf8.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, _filePath, overwrite: true);
    }

    private static byte[] ProtectBytes(byte[] plainBytes)
    {
        unsafe
        {
            fixed (byte* pPlain = plainBytes)
            fixed (byte* pEntropy = Entropy)
            {
                var dataIn = new CRYPT_INTEGER_BLOB { cbData = (uint)plainBytes.Length, pbData = pPlain };
                var entropyBlob = new CRYPT_INTEGER_BLOB { cbData = (uint)Entropy.Length, pbData = pEntropy };
                CRYPT_INTEGER_BLOB dataOut = default;

                if (!PInvoke.CryptProtectData(&dataIn, (PCWSTR)null, &entropyBlob, null, null, CryptProtectUiForbidden, &dataOut))
                {
                    throw new InvalidOperationException($"CryptProtectData failed: Win32 err {Marshal.GetLastWin32Error()}");
                }

                try
                {
                    byte[] result = new byte[dataOut.cbData];
                    Marshal.Copy((nint)dataOut.pbData, result, 0, (int)dataOut.cbData);
                    return result;
                }
                finally
                {
                    if (dataOut.pbData != null)
                    {
                        PInvoke.LocalFree((HLOCAL)(nint)dataOut.pbData);
                    }
                }
            }
        }
    }

    private static byte[]? UnprotectBytes(byte[] cipherBytes)
    {
        unsafe
        {
            fixed (byte* pCipher = cipherBytes)
            fixed (byte* pEntropy = Entropy)
            {
                var dataIn = new CRYPT_INTEGER_BLOB { cbData = (uint)cipherBytes.Length, pbData = pCipher };
                var entropyBlob = new CRYPT_INTEGER_BLOB { cbData = (uint)Entropy.Length, pbData = pEntropy };
                CRYPT_INTEGER_BLOB dataOut = default;

                if (!PInvoke.CryptUnprotectData(&dataIn, null, &entropyBlob, null, null, CryptProtectUiForbidden, &dataOut))
                {
                    return null;
                }

                try
                {
                    byte[] result = new byte[dataOut.cbData];
                    Marshal.Copy((nint)dataOut.pbData, result, 0, (int)dataOut.cbData);
                    return result;
                }
                finally
                {
                    if (dataOut.pbData != null)
                    {
                        CryptographicOperations.ZeroMemory(new Span<byte>(dataOut.pbData, (int)dataOut.cbData));
                        PInvoke.LocalFree((HLOCAL)(nint)dataOut.pbData);
                    }
                }
            }
        }
    }
}
