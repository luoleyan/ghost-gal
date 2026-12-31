using System.Net;
using System.Text;
using GhostGal.Core.Ocr;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate;
using GhostGal.OcrAndTranslate.Providers;
using Xunit;

namespace GhostGal.OcrAndTranslate.Tests;

public sealed class M5TranslationQualityTests
{
    [Fact]
    public async Task OpenAiAndOllamaProviders_InjectCustomSystemPromptAndGlossary()
    {
        var capturedBodies = new List<string>();
        using var handler = new CaptureHandler(req =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            capturedBodies.Add(body);
            string url = req.RequestUri!.ToString();
            string resp = url.Contains("11434")
                ? """{"message":{"content":"银花，早上好！"}}"""
                : """{"choices":[{"message":{"content":"银花，早上好！"}}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(resp, Encoding.UTF8, "application/json"),
            };
        });
        using var client = new HttpClient(handler);
        var secrets = new MemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, "sk-test-secret-key-9999");

        var glossary = new Dictionary<string, string> { ["銀花"] = "银花", ["先輩"] = "前辈" };
        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            CustomSystemPrompt = "Keep tone playful and casual.",
        };
        var req = new TranslationRequest(1, "銀花、おはよう！", "銀花", [], cfg, glossary);

        var openAi = new OpenAiCompatibleProvider(client, secrets);
        Assert.Equal("银花，早上好！", await openAi.TranslateAsync(req, CancellationToken.None));
        Assert.Contains("Keep tone playful and casual.", capturedBodies[0]);
        Assert.Contains("銀花 => 银花", capturedBodies[0]);
        Assert.Contains("先輩 => 前辈", capturedBodies[0]);

        var ollamaCfg = cfg with { Provider = TranslationProviderId.Ollama, EndpointUrl = "http://127.0.0.1:11434/api/chat" };
        var ollama = new OllamaProvider(client);
        Assert.Equal("银花，早上好！", await ollama.TranslateAsync(req with { Config = ollamaCfg }, CancellationToken.None));
        Assert.Contains("Keep tone playful and casual.", capturedBodies[1]);
        Assert.Contains("銀花 => 银花", capturedBodies[1]);
    }

    [Fact]
    public async Task TranslationConnectionTester_UsesTransientKeyWithoutWritingStore_AndSupportsFallback()
    {
        int calls = 0;
        using var handler = new CaptureHandler(req =>
        {
            calls++;
            string url = req.RequestUri!.ToString();
            if (url.Contains("primary-fail"))
            {
                string auth = req.Headers.Authorization?.Parameter ?? string.Empty;
                Assert.Equal("sk-transient-only", auth);
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("rate limit sk-transient-only", Encoding.UTF8, "text/plain"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"message":{"content":"你好"}}""", Encoding.UTF8, "application/json"),
            };
        });
        using var client = new HttpClient(handler);
        var secrets = new MemorySecretStore();
        using var factory = new TranslationProviderFactory(secrets, client);

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            EndpointUrl = "https://primary-fail.example/v1/chat/completions",
            ModelId = "test-model",
            FallbackProvider = TranslationProviderId.Ollama,
            FallbackEndpointUrl = "http://127.0.0.1:11434/api/chat",
            FallbackModelId = "qwen2.5:7b",
        };

        var result = await TranslationConnectionTester.TestAsync(factory, cfg, transientApiKey: "sk-transient-only", CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.True(result.UsedFallback);
        Assert.Equal("你好", result.TranslatedPreview);
        Assert.False(string.IsNullOrWhiteSpace(result.FallbackNote));
        Assert.DoesNotContain("sk-transient-only", result.FallbackNote!);
        Assert.Equal(2, calls);

        // Secret store must remain completely untouched by transient connection test!
        Assert.False(secrets.HasSecret(TranslationSecretKeys.OpenAiApiKey));
    }

    [Fact]
    public async Task TranslationConnectionTester_ScrubsSecretOnFailure()
    {
        using var handler = new CaptureHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("bad key sk-leak-check-8888 and sk-stored-deepl-7777", Encoding.UTF8, "text/plain"),
            });
        using var client = new HttpClient(handler);
        var secrets = new MemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, "sk-stored-deepl-7777");
        using var factory = new TranslationProviderFactory(secrets, client);

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            EndpointUrl = "https://fail.example/v1/chat/completions",
        };

        // Pass padded/untrimmed transient key to verify trim-before-scrub regression.
        var result = await TranslationConnectionTester.TestAsync(factory, cfg, transientApiKey: "  sk-leak-check-8888  ", CancellationToken.None);
        Assert.False(result.Succeeded);
        Assert.NotNull(result.ErrorMessage);
        Assert.DoesNotContain("sk-leak-check-8888", result.ErrorMessage!);
        Assert.DoesNotContain("sk-stored-deepl-7777", result.ErrorMessage!);
    }

    private sealed class CaptureHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        public void SetSecret(string key, string? plaintext)
        {
            if (string.IsNullOrEmpty(plaintext)) _map.Remove(key);
            else _map[key] = plaintext;
        }
        public string? GetSecret(string key) => _map.TryGetValue(key, out var v) ? v : null;
        public bool HasSecret(string key) => _map.ContainsKey(key);
    }
}
