using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Translation;

public interface ITranslationProvider
{
    string Name { get; }
    Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default);

    Task<TranslationResult> TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        => Task.FromResult(TranslationResult.Failed(string.Empty, Name, "Bu sağlayıcı görsel çevirisini desteklememektedir."));
}
