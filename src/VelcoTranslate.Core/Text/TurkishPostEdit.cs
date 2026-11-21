using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Post-processes translated Turkish game subtitles: normalizes quotes/spacing and softens
/// overly formal "siz" imperatives into natural spoken "sen" when the English line is informal.
/// </summary>
public static partial class TurkishPostEdit
{
    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"\b(?:sir|madam|ma'am|your majesty|your grace|my lord|my lady|ladies and gentlemen|everyone|everybody|all of you|you all|you guys|folks)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FormalOrPluralMarkerRegex();

    private static readonly (string Formal, string Informal)[] FormalImperativePairs =
    {
        ("dikkat edin", "dikkat et"),
        ("acele edin", "acele et"),
        ("devam edin", "devam et"),
        ("yardım edin", "yardım et"),
        ("merak etmeyin", "merak etme"),
        ("endişelenmeyin", "endişelenme"),
        ("sakin olun", "sakin ol"),
        ("hazır olun", "hazır ol"),
        ("bekleyin", "bekle"),
        ("dinleyin", "dinle"),
        ("izleyin", "izle"),
        ("gelin", "gel"),
        ("gidin", "git"),
        ("durun", "dur"),
        ("bakın", "bak"),
        ("kaçın", "kaç"),
        ("koşun", "koş"),
        ("oturun", "otur"),
        ("kalkın", "kalk"),
        ("bırakın", "bırak"),
        ("tutun", "tut"),
        ("verin", "ver"),
        ("alın", "al"),
        ("açın", "aç"),
        ("kapatın", "kapat"),
        ("söyleyin", "söyle"),
        ("unutmayın", "unutma"),
        ("korkmayın", "korkma")
    };

    public static string Apply(string? original, string? translated)
    {
        if (string.IsNullOrWhiteSpace(translated))
        {
            return string.Empty;
        }

        string text = translated.Trim();

        // Normalize curly quotes and stray outer quotes
        text = text.Replace('“', '"').Replace('”', '"').Replace('’', '\'').Replace('‘', '\'');
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"' && text.IndexOf('"', 1) == text.Length - 1)
        {
            text = text[1..^1].Trim();
        }

        // Collapse duplicate spaces (preserving newlines)
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = MultiSpaceRegex().Replace(lines[i].Trim(), " ");
        }
        text = string.Join("\n", lines);

        // Soften formal "siz" imperatives to informal "sen" unless English source is clearly formal/plural
        bool isFormalOrPlural = !string.IsNullOrWhiteSpace(original) && FormalOrPluralMarkerRegex().IsMatch(original);
        if (!isFormalOrPlural)
        {
            foreach (var (formal, informal) in FormalImperativePairs)
            {
                text = ReplaceWordPreservingCase(text, formal, informal);
            }
        }

        return text;
    }

    private static string ReplaceWordPreservingCase(string input, string formal, string informal)
    {
        return Regex.Replace(
            input,
            $@"(?<!\p{{L}}){Regex.Escape(formal)}(?!\p{{L}})",
            match =>
            {
                string matched = match.Value;
                if (matched.Length > 0 && char.IsUpper(matched[0]))
                {
                    return char.ToUpper(informal[0], System.Globalization.CultureInfo.GetCultureInfo("tr-TR")) + informal[1..];
                }
                return informal;
            },
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }
}
