using System.Security.Cryptography;
using System.Text;
using GhostGal.Core.Ocr;

namespace GhostGal.Core.Translation;

public interface ISecretStore
{
    void SetSecret(string key, string? plaintext);
    string? GetSecret(string key);
    bool HasSecret(string key);
}

public sealed record TranslationProviderConfig(
    TranslationProviderId Provider,
    string EndpointUrl,
    string ModelId,
    string PromptVersion,
    string SourceLang,
    string TargetLang,
    int ContextWindowSize,
    bool UseContext,
    int TimeoutMs,
    string? CustomSystemPrompt = null,
    TranslationProviderId FallbackProvider = TranslationProviderId.None,
    string? FallbackEndpointUrl = null,
    string? FallbackModelId = null)
{
    public const int MaxCustomPromptLength = 600;

    public static TranslationProviderConfig CreateDefault() =>
        new(
            Provider: TranslationProviderId.None,
            EndpointUrl: "https://api.openai.com/v1/chat/completions",
            ModelId: "gpt-4o-mini",
            PromptVersion: "adv-v1",
            SourceLang: "ja",
            TargetLang: "zh-CN",
            ContextWindowSize: 3,
            UseContext: true,
            TimeoutMs: 8000,
            CustomSystemPrompt: null,
            FallbackProvider: TranslationProviderId.None,
            FallbackEndpointUrl: null,
            FallbackModelId: null);

    public TranslationProviderConfig Normalize()
    {
        var (defaultEndpoint, defaultModel) = GetDefaultsForProvider(Provider);
        var effectiveFallback = FallbackProvider == Provider
            ? TranslationProviderId.None
            : FallbackProvider;

        string? fallbackEndpoint = null;
        string? fallbackModel = null;
        if (effectiveFallback != TranslationProviderId.None)
        {
            var (fbDefaultEndpoint, fbDefaultModel) = GetDefaultsForProvider(effectiveFallback);
            fallbackEndpoint = string.IsNullOrWhiteSpace(FallbackEndpointUrl)
                ? fbDefaultEndpoint
                : FallbackEndpointUrl.Trim();
            fallbackModel = string.IsNullOrWhiteSpace(FallbackModelId)
                ? fbDefaultModel
                : FallbackModelId.Trim();
        }

        return this with
        {
            EndpointUrl = string.IsNullOrWhiteSpace(EndpointUrl) ? defaultEndpoint : EndpointUrl.Trim(),
            ModelId = string.IsNullOrWhiteSpace(ModelId) ? defaultModel : ModelId.Trim(),
            PromptVersion = string.IsNullOrWhiteSpace(PromptVersion) ? "adv-v1" : PromptVersion.Trim(),
            SourceLang = string.IsNullOrWhiteSpace(SourceLang) ? "ja" : SourceLang.Trim(),
            TargetLang = string.IsNullOrWhiteSpace(TargetLang) ? "zh-CN" : TargetLang.Trim(),
            ContextWindowSize = Math.Clamp(ContextWindowSize, 0, 8),
            TimeoutMs = Math.Clamp(TimeoutMs, 1500, 60000),
            CustomSystemPrompt = SanitizeMultilinePrompt(CustomSystemPrompt, MaxCustomPromptLength),
            FallbackProvider = effectiveFallback,
            FallbackEndpointUrl = fallbackEndpoint,
            FallbackModelId = fallbackModel,
        };
    }

    public TranslationProviderConfig BuildFallbackConfig()
    {
        var norm = Normalize();
        return (norm with
        {
            Provider = norm.FallbackProvider,
            EndpointUrl = norm.FallbackEndpointUrl ?? string.Empty,
            ModelId = norm.FallbackModelId ?? string.Empty,
            FallbackProvider = TranslationProviderId.None,
            FallbackEndpointUrl = null,
            FallbackModelId = null,
        }).Normalize();
    }

    public static (string Endpoint, string Model) GetDefaultsForProvider(TranslationProviderId provider) =>
        provider switch
        {
            TranslationProviderId.DeepL => (string.Empty, "deepl-v2"),
            TranslationProviderId.Ollama => ("http://127.0.0.1:11434/api/chat", "qwen2.5:7b"),
            _ => ("https://api.openai.com/v1/chat/completions", "gpt-4o-mini"),
        };

    private static string? SanitizeMultilinePrompt(string? prompt, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return null;
        string normalized = prompt.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new StringBuilder(Math.Min(normalized.Length, maxLength));
        foreach (char ch in normalized)
        {
            if (ch == '\n' || ch == '\t' || !char.IsControl(ch))
            {
                sb.Append(ch);
                if (sb.Length >= maxLength) break;
            }
        }
        string trimmed = sb.ToString().Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}

public sealed record TranslationRequest(
    long SequenceId,
    string SourceText,
    string? Speaker,
    IReadOnlyList<string> RecentContext,
    TranslationProviderConfig Config,
    IReadOnlyDictionary<string, string>? Glossary = null);

public sealed record TranslationOutcome(
    long SequenceId,
    string SourceText,
    string? TranslatedText,
    bool Succeeded,
    bool FromCache,
    long ElapsedMs,
    string? ErrorMessage,
    bool UsedFallback = false,
    string? FallbackNote = null);

public interface ITranslationBackend
{
    Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct);
}

/// <summary>
/// Full 7-part deterministic translation cache key per Spec Section 6.2.1:
/// Hash(ProviderId, ModelId, PromptVersion, SourceLang, TargetLang, NormalizedText, ContextHash).
/// </summary>
public static class TranslationCacheKey
{
    public static string Compute(
        string providerId,
        string modelId,
        string promptVersion,
        string sourceLang,
        string targetLang,
        string normalizedText,
        IReadOnlyList<string> recentContext,
        bool useContext,
        string? customSystemPrompt = null,
        IReadOnlyDictionary<string, string>? glossary = null)
    {
        string contextHash = "none";
        if (useContext && recentContext.Count > 0)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < recentContext.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(DialogueStabilizer.NormalizeText(recentContext[i]));
            }
            contextHash = Sha256Hex(sb.ToString());
        }

        string promptHash = string.IsNullOrWhiteSpace(customSystemPrompt)
            ? "default"
            : Sha256Hex(customSystemPrompt.Trim());

        string glossaryHash = "none";
        if (glossary is not null && glossary.Count > 0)
        {
            var gsb = new StringBuilder();
            foreach (var kvp in glossary.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string gk = kvp.Key.Trim();
                string gv = kvp.Value.Trim();
                gsb.Append(gk.Length).Append(':').Append(gk).Append('\u001E')
                   .Append(gv.Length).Append(':').Append(gv).Append('\u001D');
            }
            glossaryHash = Sha256Hex(gsb.ToString());
        }

        string composite = string.Join('\u001F',
            providerId.Trim().ToLowerInvariant(),
            modelId.Trim(),
            promptVersion.Trim(),
            promptHash,
            glossaryHash,
            sourceLang.Trim().ToLowerInvariant(),
            targetLang.Trim().ToLowerInvariant(),
            DialogueStabilizer.NormalizeText(normalizedText),
            contextHash);

        return Sha256Hex(composite);
    }

    private static string Sha256Hex(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

public sealed class LruTranslationCache
{
    private readonly object _lock = new();
    private readonly int _capacity;
    private readonly Dictionary<string, LinkedListNode<(string Key, string Value)>> _map;
    private readonly LinkedList<(string Key, string Value)> _lru = new();
    private long _hitCount;
    private long _missCount;

    public int Count { get { lock (_lock) return _map.Count; } }
    public long HitCount => Volatile.Read(ref _hitCount);
    public long MissCount => Volatile.Read(ref _missCount);

    public LruTranslationCache(int capacity = 512)
    {
        _capacity = Math.Max(16, capacity);
        _map = new Dictionary<string, LinkedListNode<(string, string)>>(_capacity, StringComparer.Ordinal);
    }

    public bool TryGet(string key, out string value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                Interlocked.Increment(ref _hitCount);
                value = node.Value.Value;
                return true;
            }
            Interlocked.Increment(ref _missCount);
            value = string.Empty;
            return false;
        }
    }

    public void Put(string key, string value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                var replacement = new LinkedListNode<(string, string)>((key, value));
                _lru.AddFirst(replacement);
                _map[key] = replacement;
                return;
            }

            if (_map.Count >= _capacity && _lru.Last is { } oldest)
            {
                _map.Remove(oldest.Value.Key);
                _lru.RemoveLast();
            }

            var node = new LinkedListNode<(string, string)>((key, value));
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>> ExportSnapshot()
    {
        lock (_lock)
        {
            var list = new List<KeyValuePair<string, string>>(_lru.Count);
            foreach (var item in _lru)
            {
                list.Add(new KeyValuePair<string, string>(item.Key, item.Value));
            }
            return list;
        }
    }

    public void ImportSnapshot(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_lock)
        {
            foreach (var kvp in entries)
            {
                if (_map.Count >= _capacity) break;
                if (string.IsNullOrWhiteSpace(kvp.Key) || string.IsNullOrWhiteSpace(kvp.Value)) continue;
                if (_map.ContainsKey(kvp.Key)) continue;
                var node = new LinkedListNode<(string, string)>((kvp.Key, kvp.Value));
                _lru.AddLast(node);
                _map[kvp.Key] = node;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _map.Clear();
            _lru.Clear();
            Interlocked.Exchange(ref _hitCount, 0);
            Interlocked.Exchange(ref _missCount, 0);
        }
    }
}
