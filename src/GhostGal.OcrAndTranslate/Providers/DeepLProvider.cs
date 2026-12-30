using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

public sealed class DeepLProvider(HttpClient httpClient, ISecretStore secretStore) : ITranslationBackend
{
    private const string LegacyOpenAiPlaceholder = "https://api.openai.com/v1/chat/completions";
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool IsCustomEndpoint(string? endpointUrl)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl)) return false;
        string trimmed = endpointUrl.Trim();
        if (trimmed.Equals(LegacyOpenAiPlaceholder, StringComparison.OrdinalIgnoreCase)) return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (!(uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
              uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (uri.Host.Equals("api.deepl.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("api-free.deepl.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public async Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
    {
        var cfg = request.Config.Normalize();
        string? rawKey = secretStore.GetSecret(TranslationSecretKeys.DeepLApiKey);
        string? apiKey = string.IsNullOrWhiteSpace(rawKey) ? null : rawKey.Trim();

        bool hasExplicitUrl = !string.IsNullOrWhiteSpace(cfg.EndpointUrl) &&
                              !cfg.EndpointUrl.Equals(LegacyOpenAiPlaceholder, StringComparison.OrdinalIgnoreCase);
        if (hasExplicitUrl &&
            (!Uri.TryCreate(cfg.EndpointUrl, UriKind.Absolute, out var explicitUri) ||
             !(explicitUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
               explicitUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))))
        {
            throw new TranslationProviderException($"无效的 DeepL / DeepLX Endpoint URL（仅支持 http/https）：{PathSanitizer.SanitizeText(cfg.EndpointUrl)}");
        }

        bool isCustom = IsCustomEndpoint(cfg.EndpointUrl);
        if (!isCustom && apiKey is null)
        {
            throw new TranslationProviderException("未配置 DeepL API Key（官方接口需填写密钥；若使用本地 DeepLX 反代，请在 Endpoint URL 填写自定义地址）。");
        }

        string endpoint = isCustom
            ? cfg.EndpointUrl
            : (apiKey!.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
                ? "https://api-free.deepl.com/v2/translate"
                : "https://api.deepl.com/v2/translate");

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var endpointUri) ||
            !(endpointUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
              endpointUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            throw new TranslationProviderException($"无效的 DeepL / DeepLX Endpoint URL（仅支持 http/https）：{PathSanitizer.SanitizeText(endpoint)}");
        }

        string cleanPath = endpointUri.AbsolutePath.TrimEnd('/');
        bool isDeepLxNative = isCustom &&
                              cleanPath.EndsWith("/translate", StringComparison.OrdinalIgnoreCase) &&
                              !cleanPath.EndsWith("/v2/translate", StringComparison.OrdinalIgnoreCase);

        string targetLang = MapDeepLTargetLang(cfg.TargetLang, isDeepLxNative);
        string? sourceLang = MapDeepLSourceLang(cfg.SourceLang);
        string? contextText = cfg.UseContext && request.RecentContext.Count > 0
            ? string.Join('\n', request.RecentContext.TakeLast(Math.Max(1, cfg.ContextWindowSize)))
            : null;

        var payload = new Dictionary<string, object>();
        if (isDeepLxNative)
        {
            payload["text"] = request.SourceText;
            payload["target_lang"] = targetLang;
            if (!string.IsNullOrWhiteSpace(sourceLang)) payload["source_lang"] = sourceLang;
        }
        else
        {
            payload["text"] = new[] { request.SourceText };
            payload["target_lang"] = targetLang;
            if (!string.IsNullOrWhiteSpace(sourceLang)) payload["source_lang"] = sourceLang;
            if (!string.IsNullOrWhiteSpace(contextText)) payload["context"] = contextText;
        }

        string json = JsonSerializer.Serialize(payload, JsonOptions);
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpointUri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (apiKey is not null)
        {
            httpReq.Headers.TryAddWithoutValidation("Authorization", $"DeepL-Auth-Key {apiKey}");
        }

        try
        {
            using var resp = await httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            string respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string safeSnippet = Truncate(PathSanitizer.ScrubSecret(respText, apiKey), 140);
                throw new TranslationProviderException($"DeepL 接口返回 HTTP {(int)resp.StatusCode}：{safeSnippet}");
            }

            using var doc = JsonDocument.Parse(respText);
            if (doc.RootElement.TryGetProperty("translations", out var translations) &&
                translations.ValueKind == JsonValueKind.Array &&
                translations.GetArrayLength() > 0 &&
                translations[0].TryGetProperty("text", out var textProp))
            {
                return (textProp.GetString() ?? string.Empty).Trim();
            }

            if (doc.RootElement.TryGetProperty("data", out var dataProp) &&
                dataProp.ValueKind == JsonValueKind.String)
            {
                return (dataProp.GetString() ?? string.Empty).Trim();
            }

            throw new TranslationProviderException("DeepL / DeepLX 响应格式缺少 translations[0].text 或 data 字段。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TranslationProviderException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranslationProviderException(PathSanitizer.ScrubSecret($"DeepL 翻译请求失败: {ex.Message}", apiKey));
        }
    }

    private static string Truncate(string text, int maxLen) =>
        string.IsNullOrEmpty(text) ? string.Empty : (text.Length <= maxLen ? text : text[..maxLen] + "...");

    private static string MapDeepLTargetLang(string lang, bool isDeepLxNative)
    {
        if (string.IsNullOrWhiteSpace(lang)) return isDeepLxNative ? "ZH" : "ZH-HANS";
        string u = lang.Trim().ToUpperInvariant();
        if (u is "ZH" or "ZH-CN" or "ZH-HANS") return isDeepLxNative ? "ZH" : "ZH-HANS";
        if (u is "ZH-TW" or "ZH-HK" or "ZH-HANT") return isDeepLxNative ? "ZH" : "ZH-HANT";
        if (u.StartsWith("EN", StringComparison.Ordinal)) return isDeepLxNative ? "EN" : "EN-US";
        return u;
    }

    private static string? MapDeepLSourceLang(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang) || lang.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
        string u = lang.Trim().ToUpperInvariant();
        int dash = u.IndexOf('-');
        return dash > 0 ? u[..dash] : u;
    }
}
