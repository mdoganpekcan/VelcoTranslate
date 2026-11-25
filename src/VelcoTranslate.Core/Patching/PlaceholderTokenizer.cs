using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Patching;

public sealed record MaskedText(string Text, IReadOnlyList<string> Tokens);

public sealed record UnmaskResult(string Text, bool IsValid, string? ErrorReason);

public sealed partial class PlaceholderTokenizer
{
    [GeneratedRegex(
        @"\{[0-9a-zA-Z_.:-]+\}|%%|%[0-9$+\-#0*.]*[hlL]?[sdfiuxXeEgGcsp]|\\n|\\r|\\t|<[^>]+>|\[/?[a-zA-Z]+(?:=[^\]]+)?\]|\$\([^)]+\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    public MaskedText Mask(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.Length == 0)
        {
            return new MaskedText(string.Empty, Array.Empty<string>());
        }

        var tokens = new List<string>();
        var masked = PlaceholderRegex().Replace(input, match =>
        {
            int index = tokens.Count;
            tokens.Add(match.Value);
            return $"<v{index}/>";
        });

        return new MaskedText(masked, tokens);
    }

    public UnmaskResult Unmask(string translated, IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(translated);
        ArgumentNullException.ThrowIfNull(tokens);

        for (int i = 0; i < tokens.Count; i++)
        {
            string placeholder = $"<v{i}/>";
            if (!translated.Contains(placeholder, StringComparison.Ordinal))
            {
                return new UnmaskResult(translated, false, $"Missing token {placeholder}");
            }
        }

        string result = translated;
        for (int i = 0; i < tokens.Count; i++)
        {
            result = result.Replace($"<v{i}/>", tokens[i], StringComparison.Ordinal);
        }

        return new UnmaskResult(result, true, null);
    }
}
