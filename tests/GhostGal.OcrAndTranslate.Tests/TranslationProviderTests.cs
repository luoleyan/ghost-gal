using System.Net;
using System.Text;
using GhostGal.Core.Ocr;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.OcrAndTranslate.Tests;

public sealed class TranslationProviderTests
{
    [Fact]
    public async Task OriginalOnlyProvider_ReturnsSourceTextWithZeroNetworkCalls()
    {
        int httpCalls = 0;
        using var http = new HttpClient(new StubHttpHandler((_, _) =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        var factory = new TranslationProviderFactory(new InMemorySecretStore(), http);
        var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.None };
        var provider = factory.Create(cfg);

        string res = await provider.TranslateAsync(new TranslationRequest(1, "汉化原文直出测试", "主角", [], cfg), CancellationToken.None);
        Assert.Equal("汉化原文直出测试", res);
        Assert.Equal(0, httpCalls);
    }

    [Fact]
    public async Task OpenAiCompatibleProvider_SendsBearerAuthContextWindow_AndScrubsSecretOnHttp401()
    {
        const string secret = "sk-live-secret-openai-99999";
        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, secret);

        string? capturedAuth = null;
        string? capturedBody = null;
        using var okHttp = new HttpClient(new StubHttpHandler(async (req, ct) =>
        {
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"content":"早上好，今天也要加油。"}}]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            EndpointUrl = "https://api.example.test/v1/chat/completions",
            ModelId = "gpt-4o-mini",
            SourceLang = "ja",
            TargetLang = "zh-CN",
            UseContext = true,
            ContextWindowSize = 3,
        };

        var provider = new TranslationProviderFactory(secrets, okHttp).Create(cfg);
        string translated = await provider.TranslateAsync(
            new TranslationRequest(1, "おはよう、今日も頑張ろう。", "银花", ["昨日のこと覚えてる？"], cfg),
            CancellationToken.None);

        Assert.Equal("早上好，今天也要加油。", translated);
        Assert.Equal($"Bearer {secret}", capturedAuth);
        Assert.NotNull(capturedBody);
        Assert.Contains("昨日のこと覚えてる？", capturedBody!);
        Assert.Contains("gpt-4o-mini", capturedBody!);

        // HTTP 401 echoing secret in body MUST scrub API key before surfacing error!
        using var errHttp = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent($"Invalid API key provided: {secret}", Encoding.UTF8, "text/plain"),
            })));

        var errProvider = new TranslationProviderFactory(secrets, errHttp).Create(cfg);
        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() =>
            errProvider.TranslateAsync(new TranslationRequest(2, "テスト", null, [], cfg), CancellationToken.None));
        Assert.DoesNotContain(secret, ex.Message, StringComparison.Ordinal);
        Assert.Contains("401", ex.Message);
    }

    [Fact]
    public async Task DeepLProvider_AutoSelectsFreeEndpointForFxKey_AndSendsContextField()
    {
        const string fxKey = "deepl-free-key-12345:fx";
        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, fxKey);

        Uri? capturedUri = null;
        string? capturedAuthHeader = null;
        string? capturedBody = null;
        using var http = new HttpClient(new StubHttpHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedAuthHeader = req.Headers.TryGetValues("Authorization", out var vals) ? string.Join(",", vals) : null;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"translations":[{"text":"晚安，明天见。"}]}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "",
            SourceLang = "ja",
            TargetLang = "zh-CN",
            UseContext = true,
        };

        var provider = new TranslationProviderFactory(secrets, http).Create(cfg);
        string translated = await provider.TranslateAsync(
            new TranslationRequest(1, "おやすみ、また明日。", null, ["もう遅いね。"], cfg),
            CancellationToken.None);

        Assert.Equal("晚安，明天见。", translated);
        Assert.NotNull(capturedUri);
        Assert.Contains("api-free.deepl.com", capturedUri!.Host);
        Assert.Equal($"DeepL-Auth-Key {fxKey}", capturedAuthHeader);
        Assert.Contains("もう遅いね。", capturedBody!);
    }

    [Fact]
    public async Task OllamaProvider_PostsLocalApiChat_AndRespectsCancellationToken()
    {
        Uri? capturedUri = null;
        using var okHttp = new HttpClient(new StubHttpHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"message":{"role":"assistant","content":"这里就是夏天的海边。"}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.Ollama,
            EndpointUrl = "http://127.0.0.1:11434/api/chat",
            ModelId = "qwen2.5:7b",
        };

        var provider = new TranslationProviderFactory(new InMemorySecretStore(), okHttp).Create(cfg);
        string res = await provider.TranslateAsync(new TranslationRequest(1, "ここが夏の海辺だ。", null, [], cfg), CancellationToken.None);
        Assert.Equal("这里就是夏天的海边。", res);
        Assert.Equal("http://127.0.0.1:11434/api/chat", capturedUri?.ToString());

        // Respects cancellation immediately!
        using var slowHttp = new HttpClient(new StubHttpHandler(async (_, ct) =>
        {
            await Task.Delay(5000, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var cts = new CancellationTokenSource(50);
        var slowProvider = new TranslationProviderFactory(new InMemorySecretStore(), slowHttp).Create(cfg);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            slowProvider.TranslateAsync(new TranslationRequest(2, "遅いテスト", null, [], cfg), cts.Token));
    }

    [Fact]
    public async Task DeepLProvider_HonorsCustomDeepLxEndpointWithoutApiKey_AndParsesDataField()
    {
        Uri? capturedUri = null;
        string? capturedBody = null;
        bool hadAuthHeader = false;
        using var http = new HttpClient(new StubHttpHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            hadAuthHeader = req.Headers.Contains("Authorization");
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"code":200,"data":"早上好，前辈。"}""", Encoding.UTF8, "application/json"),
            };
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "http://127.0.0.1:1188/translate",
            SourceLang = "ja",
            TargetLang = "zh-CN",
        };

        var provider = new TranslationProviderFactory(new InMemorySecretStore(), http).Create(cfg);
        string res = await provider.TranslateAsync(new TranslationRequest(1, "おはよう、先輩。", null, [], cfg), CancellationToken.None);
        Assert.Equal("早上好，前辈。", res);
        Assert.Equal("http://127.0.0.1:1188/translate", capturedUri?.ToString());
        Assert.False(hadAuthHeader);
        Assert.Contains("\"text\":\"おはよう、先輩。\"", capturedBody!);
    }

    [Fact]
    public async Task DeepLProvider_HonorsCustomReverseProxyV2WithoutDeepLInHostname_AndTruncatesLongErrorsWithEllipsis()
    {
        const string key = "proxy-secret-98765";
        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, $"  {key}  ");

        Uri? capturedUri = null;
        string? capturedAuth = null;
        string? capturedBody = null;
        using var okHttp = new HttpClient(new StubHttpHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedAuth = req.Headers.TryGetValues("Authorization", out var vals) ? string.Join(",", vals) : null;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"translations":[{"text":"反代译文"}]}""", Encoding.UTF8, "application/json"),
            };
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "https://proxy.example.test/v2/translate",
        };

        Assert.True(GhostGal.OcrAndTranslate.Providers.DeepLProvider.IsCustomEndpoint(cfg.EndpointUrl));
        Assert.False(GhostGal.OcrAndTranslate.Providers.DeepLProvider.IsCustomEndpoint("https://api-free.deepl.com/v2/translate"));
        Assert.False(GhostGal.OcrAndTranslate.Providers.DeepLProvider.IsCustomEndpoint(""));

        var provider = new TranslationProviderFactory(secrets, okHttp).Create(cfg);
        string res = await provider.TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
        Assert.Equal("反代译文", res);
        Assert.Equal("https://proxy.example.test/v2/translate", capturedUri?.ToString());
        Assert.Equal($"DeepL-Auth-Key {key}", capturedAuth);
        Assert.Contains("\"text\":[\"テスト\"]", capturedBody!);

        string longErr = $"Upstream failure for {key}: " + new string('E', 220);
        using var errHttp = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(longErr, Encoding.UTF8, "text/plain"),
            })));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() =>
            new TranslationProviderFactory(secrets, errHttp).Create(cfg)
                .TranslateAsync(new TranslationRequest(2, "テスト", null, [], cfg), CancellationToken.None));
        Assert.DoesNotContain(key, ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("...", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeepLProvider_RejectsNonHttpSchemeCleanly()
    {
        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "file:///C:/Windows/System32/drivers/etc/hosts",
        };

        Assert.False(GhostGal.OcrAndTranslate.Providers.DeepLProvider.IsCustomEndpoint(cfg.EndpointUrl));
        Assert.False(GhostGal.OcrAndTranslate.Providers.DeepLProvider.IsCustomEndpoint("not-a-valid-url"));

        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, "valid-key:fx");
        using var http = new HttpClient(new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var provider = new TranslationProviderFactory(secrets, http).Create(cfg);
        await Assert.ThrowsAsync<TranslationProviderException>(() =>
            provider.TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None));
    }

    [Fact]
    public async Task OpenAiCompatibleProvider_TrimsWhitespaceInStoredApiKey()
    {
        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, "  sk-trimmed-123 \r\n");

        string? capturedAuth = null;
        using var http = new HttpClient(new StubHttpHandler((req, _) =>
        {
            capturedAuth = req.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"已修剪密钥"}}]}""", Encoding.UTF8, "application/json"),
            });
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };
        string res = await new TranslationProviderFactory(secrets, http).Create(cfg)
            .TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
        Assert.Equal("已修剪密钥", res);
        Assert.Equal("Bearer sk-trimmed-123", capturedAuth);
    }

    [Fact]
    public async Task OllamaProvider_NormalizesBlankEndpointAndModelToLocalDefaults()
    {
        Uri? capturedUri = null;
        string? capturedBody = null;
        using var http = new HttpClient(new StubHttpHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"message":{"role":"assistant","content":"默认本地译文"}}""", Encoding.UTF8, "application/json"),
            };
        }));

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.Ollama,
            EndpointUrl = "  ",
            ModelId = "",
        };

        string res = await new TranslationProviderFactory(new InMemorySecretStore(), http).Create(cfg)
            .TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
        Assert.Equal("默认本地译文", res);
        Assert.Equal("http://127.0.0.1:11434/api/chat", capturedUri?.ToString());
        Assert.Contains("\"model\":\"qwen2.5:7b\"", capturedBody!);
    }

    [Fact]
    public async Task Providers_ScrubSecretBeforeTruncatingLongHttpErrorBody_EvenWhenSecretStraddlesChar140()
    {
        const string secret = "sk-boundary-secret-9876543210";
        string bodyWithBoundarySecret = new string('X', 128) + secret + new string('Y', 80);

        var secrets = new InMemorySecretStore();
        secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, secret);
        secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, secret);

        using var errHttp = new HttpClient(new StubHttpHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(bodyWithBoundarySecret, Encoding.UTF8, "text/plain"),
            })));

        var deeplCfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "https://proxy.example.test/v2/translate",
        };
        var deeplEx = await Assert.ThrowsAsync<TranslationProviderException>(() =>
            new TranslationProviderFactory(secrets, errHttp).Create(deeplCfg)
                .TranslateAsync(new TranslationRequest(1, "テスト", null, [], deeplCfg), CancellationToken.None));
        Assert.DoesNotContain("sk-boundary", deeplEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("9876543210", deeplEx.Message, StringComparison.Ordinal);
        Assert.EndsWith("...", deeplEx.Message, StringComparison.Ordinal);

        var openAiCfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            EndpointUrl = "https://api.example.test/v1/chat/completions",
        };
        var openAiEx = await Assert.ThrowsAsync<TranslationProviderException>(() =>
            new TranslationProviderFactory(secrets, errHttp).Create(openAiCfg)
                .TranslateAsync(new TranslationRequest(2, "テスト", null, [], openAiCfg), CancellationToken.None));
        Assert.DoesNotContain("sk-boundary", openAiEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("9876543210", openAiEx.Message, StringComparison.Ordinal);
        Assert.EndsWith("...", openAiEx.Message, StringComparison.Ordinal);
    }

    private sealed class InMemorySecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
        public void SetSecret(string key, string? plaintext) { if (string.IsNullOrEmpty(plaintext)) _map.Remove(key); else _map[key] = plaintext; }
        public string? GetSecret(string key) => _map.TryGetValue(key, out string? v) ? v : null;
        public bool HasSecret(string key) => _map.ContainsKey(key);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }
}
