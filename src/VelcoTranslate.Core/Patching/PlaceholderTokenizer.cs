using System.Globalization;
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

    [GeneratedRegex(@"<v(\d+)/>", RegexOptions.CultureInvariant)]
    private static partial Regex TokenTagRegex();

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

        int[] counts = new int[tokens.Count];
        string? errorReason = null;

        string result = TokenTagRegex().Replace(translated, match =>
        {
            if (!int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                || index >= tokens.Count)
            {
                errorReason ??= $"Unexpected token {match.Value}";
                return match.Value;
            }

            counts[index]++;
            if (counts[index] > 1)
            {
                errorReason ??= $"Duplicate token {match.Value}";
                return match.Value;
            }

            return tokens[index];
        });

        if (errorReason is not null)
        {
            return new UnmaskResult(translated, false, errorReason);
        }

        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0)
            {
                return new UnmaskResult(translated, false, $"Missing token <v{i}/>");
            }
        }

        return new UnmaskResult(result, true, null);
    }
}
