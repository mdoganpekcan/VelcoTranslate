namespace VelcoTranslate.Core.Text;

public static class LevenshteinDistance
{
    public static int Compute(string? s, string? t)
    {
        if (string.IsNullOrEmpty(s)) return t?.Length ?? 0;
        if (string.IsNullOrEmpty(t)) return s.Length;

        s = s.Trim();
        t = t.Trim();
        if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) return 0;

        int n = s.Length;
        int m = t.Length;

        // Ensure m <= n to optimize space
        if (n < m)
        {
            (s, t) = (t, s);
            (n, m) = (m, n);
        }

        int[] previousRow = new int[m + 1];
        int[] currentRow = new int[m + 1];

        for (int j = 0; j <= m; j++)
        {
            previousRow[j] = j;
        }

        for (int i = 1; i <= n; i++)
        {
            currentRow[0] = i;
            char sChar = char.ToLowerInvariant(s[i - 1]);

            for (int j = 1; j <= m; j++)
            {
                char tChar = char.ToLowerInvariant(t[j - 1]);
                int cost = (sChar == tChar) ? 0 : 1;

                currentRow[j] = Math.Min(
                    Math.Min(currentRow[j - 1] + 1, previousRow[j] + 1),
                    previousRow[j - 1] + cost
                );
            }

            Array.Copy(currentRow, previousRow, m + 1);
        }

        return previousRow[m];
    }

    public static double CalculateSimilarity(string? s, string? t)
    {
        if (string.IsNullOrEmpty(s) && string.IsNullOrEmpty(t)) return 1.0;
        if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(t)) return 0.0;

        int distance = Compute(s, t);
        int maxLen = Math.Max(s.Trim().Length, t.Trim().Length);
        if (maxLen == 0) return 1.0;

        return 1.0 - ((double)distance / maxLen);
    }

    public static bool IsTypewriterExtension(string? previous, string? current)
    {
        if (string.IsNullOrWhiteSpace(previous)) return false;
        if (string.IsNullOrWhiteSpace(current)) return false;

        string prevNorm = previous.Trim().ToLowerInvariant();
        string currNorm = current.Trim().ToLowerInvariant();

        // Exact prefix (e.g. "hello" -> "hello world")
        if (currNorm.StartsWith(prevNorm, StringComparison.Ordinal)) return true;

        // Minor OCR typo during streaming (Levenshtein similarity >= 0.85 on prefix)
        if (currNorm.Length >= prevNorm.Length)
        {
            string currPrefix = currNorm[..prevNorm.Length];
            if (CalculateSimilarity(prevNorm, currPrefix) >= 0.85) return true;
        }

        return false;
    }
}
