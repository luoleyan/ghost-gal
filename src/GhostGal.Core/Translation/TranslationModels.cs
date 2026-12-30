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
    int TimeoutMs)
{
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
            TimeoutMs: 8000);

    public TranslationProviderConfig Normalize()
    {
        string defaultEndpoint = Provider switch
        {
            TranslationProviderId.DeepL => string.Empty,
            TranslationProviderId.Ollama => "http://127.0.0.1:11434/api/chat",
            _ => "https://api.openai.com/v1/chat/completions",
        };
        string defaultModel = Provider switch
        {
            TranslationProviderId.DeepL => "deepl-v2",
            TranslationProviderId.Ollama => "qwen2.5:7b",
            _ => "gpt-4o-mini",
        };

        return this with
        {
            EndpointUrl = string.IsNullOrWhiteSpace(EndpointUrl) ? defaultEndpoint : EndpointUrl.Trim(),
            ModelId = string.IsNullOrWhiteSpace(ModelId) ? defaultModel : ModelId.Trim(),
            PromptVersion = string.IsNullOrWhiteSpace(PromptVersion) ? "adv-v1" : PromptVersion.Trim(),
            SourceLang = string.IsNullOrWhiteSpace(SourceLang) ? "ja" : SourceLang.Trim(),
            TargetLang = string.IsNullOrWhiteSpace(TargetLang) ? "zh-CN" : TargetLang.Trim(),
            ContextWindowSize = Math.Clamp(ContextWindowSize, 0, 8),
            TimeoutMs = Math.Clamp(TimeoutMs, 1500, 60000),
        };
    }
}

public sealed record TranslationRequest(
    long SequenceId,
    string SourceText,
    string? Speaker,
    IReadOnlyList<string> RecentContext,
    TranslationProviderConfig Config);

public sealed record TranslationOutcome(
    long SequenceId,
    string SourceText,
    string? TranslatedText,
    bool Succeeded,
    bool FromCache,
    long ElapsedMs,
    string? ErrorMessage);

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
        bool useContext)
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

        string composite = string.Join('\u001F',
            providerId.Trim().ToLowerInvariant(),
            modelId.Trim(),
            promptVersion.Trim(),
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
                value = node.Value.Value;
                return true;
            }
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

    public void Clear()
    {
        lock (_lock)
        {
            _map.Clear();
            _lru.Clear();
        }
    }
}
