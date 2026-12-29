using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

public sealed class OriginalOnlyProvider : ITranslationBackend
{
    public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(request.SourceText);
    }
}
