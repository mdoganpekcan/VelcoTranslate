namespace VelcoTranslate.Core.Models;

public record TranslationResult(
    string OriginalText,
    string TranslatedText,
    string ProviderName,
    long LatencyMs,
    bool IsFromCache,
    bool IsSuccess,
    string? ErrorMessage = null
)
{
    public static TranslationResult Failed(string originalText, string provider, string error, long latency = 0) =>
        new(originalText, originalText, provider, latency, false, false, error);

    public static TranslationResult Cached(string originalText, string translatedText, string provider) =>
        new(originalText, translatedText, provider, 0, true, true);
}
