using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public interface ITranslationProvider
{
    string Name { get; }
    Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default);
}
