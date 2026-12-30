using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

public sealed class OpenAiCompatibleProvider(HttpClient httpClient, ISecretStore secretStore) : ITranslationBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public async Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
    {
        var cfg = request.Config.Normalize();
        string? rawKey = secretStore.GetSecret(TranslationSecretKeys.OpenAiApiKey);
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            throw new TranslationProviderException("未配置 OpenAI 兼容 API Key（请在控制中心 → OCR 与翻译 中填写）。");
        }
        string apiKey = rawKey.Trim();

        string systemPrompt = $"You are a concise Galgame visual novel translator ({cfg.PromptVersion}). " +
                              $"Translate the latest dialogue line naturally from {cfg.SourceLang} to {cfg.TargetLang}. " +
                              "Output ONLY the translated dialogue text with no explanations or quotes.";

        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        if (cfg.UseContext && request.RecentContext.Count > 0)
        {
            string ctxBlock = string.Join('\n', request.RecentContext.TakeLast(Math.Max(1, cfg.ContextWindowSize)));
            messages.Add(new { role = "user", content = $"Previous lines (context only):\n{ctxBlock}" });
        }

        string linePrompt = string.IsNullOrWhiteSpace(request.Speaker)
            ? request.SourceText
            : $"[{request.Speaker}] {request.SourceText}";
        messages.Add(new { role = "user", content = linePrompt });

        string bodyJson = JsonSerializer.Serialize(new
        {
            model = cfg.ModelId,
            temperature = 0.2,
            messages,
        }, JsonOptions);

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, cfg.EndpointUrl)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json"),
        };
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        try
        {
            using var resp = await httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            string respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string safeSnippet = Truncate(PathSanitizer.ScrubSecret(respText, apiKey), 140);
                throw new TranslationProviderException($"OpenAI 接口返回 HTTP {(int)resp.StatusCode}：{safeSnippet}");
            }

            using var doc = JsonDocument.Parse(respText);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                return (content.GetString() ?? string.Empty).Trim();
            }

            throw new TranslationProviderException("OpenAI 响应格式缺少 choices[0].message.content。");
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
            throw new TranslationProviderException(PathSanitizer.ScrubSecret($"OpenAI 翻译请求失败: {ex.Message}", apiKey));
        }
    }

    private static string Truncate(string text, int maxLen) =>
        string.IsNullOrEmpty(text) ? string.Empty : (text.Length <= maxLen ? text : text[..maxLen] + "...");
}
