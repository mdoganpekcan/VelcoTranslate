using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Uygulama çapında OCR yazım hatası düzeltme sözlüğü.
/// Kelime sınırı (\b) duyarlı ve büyük/küçük harf koruyan değiştirme yapar.
/// "Ganymedc" -> "Ganymede" fakat "Ganymedcbase" değişmez.
/// </summary>
public static class PostOcrCorrectionDictionary
{
    private static readonly Regex _wordRegex = new(@"\b(?<word>\w+)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// OCR metnindeki yazım hatalarını kurallara göre düzeltir.
    /// null/empty text veya null/empty rules için allocation yapmadan text'i geri döndürür.
    /// </summary>
    public static string Apply(string text, IReadOnlyDictionary<string, string>? rules)
    {
        if (string.IsNullOrEmpty(text) || rules == null || rules.Count == 0)
            return text;

        return _wordRegex.Replace(text, m =>
        {
            var word = m.Groups["word"].Value;
            return rules.TryGetValue(word, out var replacement) ? replacement : word;
        });
    }
}
