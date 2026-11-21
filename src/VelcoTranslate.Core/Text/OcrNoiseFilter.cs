using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Filters out non-dialogue HUD noise, controller button prompts, pure numeric stats,
/// and OCR single-character artifacts so they never overwrite real game subtitles.
/// </summary>
public static partial class OcrNoiseFilter
{
    [GeneratedRegex(@"\b(?:R1|R2|R3|L1|L2|L3|OPTIONS|TOUCHPAD|SHARE|START|SELECT|RB|LB|RT|LT|RI|LI|Rl|Ll|RZ|LZ)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ControllerButtonRegex();

    [GeneratedRegex(@"\((?:[A-Z]{1,4}|[0-9]{1,2})\)", RegexOptions.None)]
    private static partial Regex InterfaceBarPromptRegex();

    [GeneratedRegex(@"(?<![\w.])\d+\.\d+(?![\w.])", RegexOptions.None)]
    private static partial Regex DecimalHudStatRegex();

    [GeneratedRegex(@"\b(?:press|hold|tap|push|mash|release)\s+(?:\[?\w{1,8}\]?|to\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ActionPromptVerbRegex();

    private static readonly char[] PlayStationSymbols = { '✕', '○', '□', '△', '✖', '◯' };

    public static bool IsHudNoise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;

        string trimmed = text.Trim();

        // Single-char or symbol-only junk
        if (trimmed.Length < 2) return true;

        int letterCount = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (char.IsLetter(trimmed[i])) letterCount++;
        }

        if (letterCount < 2) return true;

        // PlayStation/controller symbol prompts
        if (trimmed.IndexOfAny(PlayStationSymbols) >= 0 && trimmed.Length <= 40)
        {
            return true;
        }

        // Pure or mostly numeric / decimal HUD stats (e.g., "12.5m", "HP 99.4", "60.0 FPS")
        if (DecimalHudStatRegex().IsMatch(trimmed) && trimmed.Length <= 24)
        {
            return true;
        }

        // Controller button tokens (short HUD prompt lines, not long dialogue sentences)
        if (trimmed.Length <= 48 && ControllerButtonRegex().IsMatch(trimmed))
        {
            return true;
        }

        // Interface bar prompts like "(E) Open", "(ESC) Back", "(TAB) Map"
        if (trimmed.Length <= 40 && InterfaceBarPromptRegex().IsMatch(trimmed))
        {
            return true;
        }

        // Short action prompt verbs like "Press E to interact", "Hold R to reload", "Tap X"
        if (trimmed.Length <= 42 && ActionPromptVerbRegex().IsMatch(trimmed))
        {
            return true;
        }

        // Isolated-char hardening: in a multi-word line, if half or more tokens are
        // single stray characters (e.g. "a b c d", "x y z"), treat as OCR confetti.
        var isolatedTokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (isolatedTokens.Length >= 3)
        {
            int singleCharTokens = 0;
            foreach (var t in isolatedTokens)
            {
                if (t.Length == 1 && char.IsLetter(t[0])) singleCharTokens++;
            }
            if ((double)singleCharTokens / isolatedTokens.Length >= 0.5) return true;
        }

        return false;
    }

    /// <summary>
    /// Filters multi-line OCR output line-by-line, stripping out individual HUD/controller prompt lines
    /// while preserving real subtitle dialogue lines.
    /// </summary>
    public static string CleanDialogueLines(string? rawOcrText)
    {
        if (string.IsNullOrWhiteSpace(rawOcrText))
        {
            return string.Empty;
        }

        var lines = rawOcrText.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(lines.Length);

        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            if (!IsHudNoise(trimmed))
            {
                kept.Add(trimmed);
            }
        }

        return string.Join(" ", kept).Trim();
    }
}
