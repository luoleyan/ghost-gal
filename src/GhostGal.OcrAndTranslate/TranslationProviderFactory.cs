using GhostGal.Core.Ocr;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate.Providers;

namespace GhostGal.OcrAndTranslate;

public static class TranslationSecretKeys
{
    public const string OpenAiApiKey = "translation.openai.apikey";
    public const string DeepLApiKey = "translation.deepl.apikey";

    public static string? KeyForProvider(TranslationProviderId provider) =>
        provider switch
        {
            TranslationProviderId.OpenAiCompatible => OpenAiApiKey,
            TranslationProviderId.DeepL => DeepLApiKey,
            _ => null,
        };
}

public sealed class TranslationProviderException(string message) : Exception(message);

public sealed class TranslationProviderFactory : IDisposable
{
    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public TranslationProviderFactory(ISecretStore secretStore, HttpClient? sharedHttpClient = null)
    {
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        if (sharedHttpClient is not null)
        {
            _httpClient = sharedHttpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            _ownsHttpClient = true;
        }
    }

    public ISecretStore SecretStore => _secretStore;

    public TranslationProviderFactory CreateWithSecretStore(ISecretStore overrideStore) =>
        new(overrideStore, _httpClient);

    public ITranslationBackend Create(TranslationProviderConfig config) =>
        CreateByProvider(config.Provider);

    public ITranslationBackend? CreateFallback(TranslationProviderConfig config)
    {
        var norm = config.Normalize();
        return norm.FallbackProvider == TranslationProviderId.None
            ? null
            : CreateByProvider(norm.FallbackProvider);
    }

    private ITranslationBackend CreateByProvider(TranslationProviderId provider) =>
        provider switch
        {
            TranslationProviderId.OpenAiCompatible => new OpenAiCompatibleProvider(_httpClient, _secretStore),
            TranslationProviderId.DeepL => new DeepLProvider(_httpClient, _secretStore),
            TranslationProviderId.Ollama => new OllamaProvider(_httpClient),
            _ => new OriginalOnlyProvider(),
        };

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
