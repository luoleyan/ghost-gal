namespace GhostGal.Core.Ocr;

public enum OcrEnginePreference
{
    WinRtBuiltIn = 0,
    OnnxPpOcr = 1,
}

public enum OcrLanguage
{
    Auto = 0,
    ZhHans = 1,
    Japanese = 2,
    English = 3,
}

public enum TranslationMode
{
    OriginalOnly = 0,
    TranslatedOnly = 1,
    Bilingual = 2,
}

public enum TranslationProviderId
{
    None = 0,
    OpenAiCompatible = 1,
    DeepL = 2,
    Ollama = 3,
}

public enum DisguiseSkinKind
{
    Terminal = 0,
    IdeComment = 1,
    MinimalReader = 2,
    SpreadsheetLog = 3,
}

public enum OcrPreprocessMode
{
    None = 0,
    HighContrast = 1,
    AutoInvert = 2,
    Binarize = 3,
}

public sealed record RoiFrameBitmap(
    byte[] BgraPixels,
    int Width,
    int Height,
    int Stride);

public sealed record OcrRecognitionResult(
    bool Succeeded,
    string Text,
    long ElapsedMs,
    string EngineName,
    string? Warning = null,
    string? ResolvedLanguageTag = null);

public interface IOcrEngine
{
    string Name { get; }
    Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct);
}
