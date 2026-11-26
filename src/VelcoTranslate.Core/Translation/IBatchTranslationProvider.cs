using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

/// <summary>
/// Optional extension for translation providers that natively translate string arrays
/// without wrapping items in numbered prompt markers.
/// </summary>
public interface IBatchTranslationProvider : ITranslationProvider
{
    Task<IReadOnlyList<TranslationResult>> TranslateBatchAsync(
        IReadOnlyList<string> texts,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken ct = default);
}
