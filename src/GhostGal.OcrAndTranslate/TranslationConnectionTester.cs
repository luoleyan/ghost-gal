using System.Diagnostics;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Ocr;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate;

public sealed record TranslationTestResult(
    bool Succeeded,
    long ElapsedMs,
    string? TranslatedPreview,
    string? ErrorMessage,
    bool UsedFallback = false,
    string? FallbackNote = null);

/// <summary>
/// One-shot connectivity probe using draft provider settings and an optional transient API key
/// (never persists transient keys to DPAPI storage).
/// </summary>
public static class TranslationConnectionTester
{
    public static async Task<TranslationTestResult> TestAsync(
        TranslationProviderFactory factory,
        TranslationProviderConfig config,
        string? transientApiKey,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var cfg = config.Normalize();
        if (cfg.Provider == TranslationProviderId.None)
        {
            return new TranslationTestResult(true, 0, "OriginalOnly 模式无需外部连接。", null);
        }

        string sample = cfg.SourceLang.StartsWith("en", StringComparison.OrdinalIgnoreCase)
            ? "Hello, good morning!"
            : "こんにちは";

        string? trimmedKey = string.IsNullOrWhiteSpace(transientApiKey) ? null : transientApiKey.Trim();
        string? secretKeyName = TranslationSecretKeys.KeyForProvider(cfg.Provider);
        var overlayStore = new ReadThroughTransientSecretStore(factory.SecretStore, secretKeyName, trimmedKey);
        using var scopedFactory = factory.CreateWithSecretStore(overlayStore);

        var primary = scopedFactory.Create(cfg);
        var req = new TranslationRequest(0, sample, null, [], cfg);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Clamp(cfg.TimeoutMs, 2000, 12000));

        var sw = Stopwatch.StartNew();
        try
        {
            string preview = await primary.TranslateAsync(req, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return new TranslationTestResult(true, sw.ElapsedMilliseconds, ScrubAllSecrets(Truncate(preview, 80), trimmedKey, factory.SecretStore), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception primaryEx)
        {
            string safePrimaryErr = ScrubAllSecrets(primaryEx.Message, trimmedKey, factory.SecretStore);
            var fallback = scopedFactory.CreateFallback(cfg);
            if (fallback is not null && cfg.FallbackProvider != TranslationProviderId.None)
            {
                using var fbCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                fbCts.CancelAfter(Math.Clamp(cfg.TimeoutMs, 2000, 12000));
                try
                {
                    var fbReq = req with { Config = cfg.BuildFallbackConfig() };
                    string fbPreview = await fallback.TranslateAsync(fbReq, fbCts.Token).ConfigureAwait(false);
                    sw.Stop();
                    return new TranslationTestResult(
                        Succeeded: true,
                        ElapsedMs: sw.ElapsedMilliseconds,
                        TranslatedPreview: ScrubAllSecrets(Truncate(fbPreview, 80), trimmedKey, factory.SecretStore),
                        ErrorMessage: null,
                        UsedFallback: true,
                        FallbackNote: $"主源失败，已回退 {cfg.FallbackProvider}: {safePrimaryErr}");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception fbEx)
                {
                    sw.Stop();
                    string safeFbErr = ScrubAllSecrets(fbEx.Message, trimmedKey, factory.SecretStore);
                    return new TranslationTestResult(
                        false,
                        sw.ElapsedMilliseconds,
                        null,
                        $"主源失败: {safePrimaryErr} | 备源({cfg.FallbackProvider})失败: {safeFbErr}");
                }
            }

            sw.Stop();
            return new TranslationTestResult(false, sw.ElapsedMilliseconds, null, safePrimaryErr);
        }
    }

    private static string ScrubAllSecrets(string text, string? transientKey, ISecretStore store)
    {
        string cleaned = PathSanitizer.ScrubSecret(text, transientKey);
        string? openAiKey = store.GetSecret(TranslationSecretKeys.OpenAiApiKey)?.Trim();
        string? deepLKey = store.GetSecret(TranslationSecretKeys.DeepLApiKey)?.Trim();
        cleaned = PathSanitizer.ScrubSecret(cleaned, openAiKey);
        cleaned = PathSanitizer.ScrubSecret(cleaned, deepLKey);
        return cleaned;
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string trimmed = text.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen] + "...";
    }

    private sealed class ReadThroughTransientSecretStore(
        ISecretStore fallback,
        string? overrideKeyName,
        string? overrideValue) : ISecretStore
    {
        private readonly string? _trimmedOverride = string.IsNullOrWhiteSpace(overrideValue) ? null : overrideValue.Trim();

        public void SetSecret(string key, string? plaintext)
            => throw new NotSupportedException("Connection test secret overlay is read-only.");

        public string? GetSecret(string key)
        {
            if (_trimmedOverride is not null &&
                overrideKeyName is not null &&
                string.Equals(key, overrideKeyName, StringComparison.Ordinal))
            {
                return _trimmedOverride;
            }
            return fallback.GetSecret(key);
        }

        public bool HasSecret(string key) => !string.IsNullOrWhiteSpace(GetSecret(key));
    }
}
