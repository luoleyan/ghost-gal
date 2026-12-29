using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

public sealed class OllamaProvider(HttpClient httpClient) : ITranslationBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public async Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
    {
        var cfg = request.Config;
        string endpoint = !string.IsNullOrWhiteSpace(cfg.EndpointUrl)
            ? cfg.EndpointUrl.Trim()
            : "http://127.0.0.1:11434/api/chat";
        string model = string.IsNullOrWhiteSpace(cfg.ModelId) ? "qwen2.5:7b" : cfg.ModelId.Trim();

        string systemPrompt = $"Translate visual novel dialogue ({cfg.PromptVersion}) naturally from {cfg.SourceLang} to {cfg.TargetLang}. Output ONLY the translated line.";
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        if (cfg.UseContext && request.RecentContext.Count > 0)
        {
            string ctxBlock = string.Join('\n', request.RecentContext.TakeLast(Math.Max(1, cfg.ContextWindowSize)));
            messages.Add(new { role = "user", content = $"Context:\n{ctxBlock}" });
        }
        messages.Add(new { role = "user", content = request.SourceText });

        string json = JsonSerializer.Serialize(new
        {
            model,
            stream = false,
            messages,
        }, JsonOptions);

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        try
        {
            using var resp = await httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            string respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string snippet = PathSanitizer.SanitizeText(respText.Length <= 140 ? respText : respText[..140]);
                throw new TranslationProviderException($"Ollama 返回 HTTP {(int)resp.StatusCode}：{snippet}");
            }

            using var doc = JsonDocument.Parse(respText);
            if (doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content))
            {
                return (content.GetString() ?? string.Empty).Trim();
            }

            throw new TranslationProviderException("Ollama 响应格式缺少 message.content。");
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
            throw new TranslationProviderException(PathSanitizer.SanitizeText($"Ollama 本地连接失败: {ex.Message}"));
        }
    }
}
