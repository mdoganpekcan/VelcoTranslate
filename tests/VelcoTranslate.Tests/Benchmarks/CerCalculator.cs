using System;
using System.Linq;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Tests.Benchmarks;

/// <summary>
/// Character Error Rate (CER) and Word Error Rate (WER) utilities for OCR benchmarking.
/// Pure Levenshtein on normalized text; no external dependencies.
/// </summary>
public static class CerCalculator
{
    /// <summary>
    /// Normalizes text for metric comparison: trims and collapses consecutive whitespace into a single space.
    /// </summary>
    public static string NormalizeForMetric(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Computes Character Error Rate = Levenshtein(reference, hypothesis) / Max(1, reference.Length).
    /// Returns 0.0 when strings are identical after normalization.
    /// </summary>
    public static double ComputeCer(string reference, string hypothesis)
    {
        string normRef = NormalizeForMetric(reference);
        string normHyp = NormalizeForMetric(hypothesis);
        int distance = LevenshteinDistance.Compute(normRef, normHyp);
        return (double)distance / Math.Max(1, normRef.Length);
    }

    /// <summary>
    /// Computes Word Error Rate = Levenshtein(refWords, hypWords) / Max(1, refWords.Length).
    /// </summary>
    public static double ComputeWer(string reference, string hypothesis)
    {
        string normRef = NormalizeForMetric(reference);
        string normHyp = NormalizeForMetric(hypothesis);
        string[] refWords = normRef.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] hypWords = normHyp.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int distance = LevenshteinDistanceWords(refWords, hypWords);
        return (double)distance / Math.Max(1, refWords.Length);
    }

    private static int LevenshteinDistanceWords(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;
        int[] prev = new int[m + 1];
        int[] curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;
        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1].Equals(b[j - 1], StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }
}
