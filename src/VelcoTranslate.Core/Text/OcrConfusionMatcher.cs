using System;
using System.Collections.Generic;
using System.Linq;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Görsel OCR karışıklıklarını değerlendirerek iki OCR sonucunun aynı cümle için
/// güvenli bir eşleşme olup olmadığını belirler. OOV (sözlük dışı) kapısı ile
/// gerçek kelimelerin yanlışça "karışık" olarak işaretlenmesini engeller.
/// </summary>
public static class OcrConfusionMatcher
{
    // Bilinen görsel OCR karışıklık çiftleri (tek karakter ve iki karakterli ligaturalar).
    private static readonly (string a, string b)[] ConfusionPairs =
    {
        ("c", "e"), ("e", "c"),
        ("l", "I"), ("I", "l"),
        ("0", "O"), ("O", "0"),
        ("rn", "m"), ("m", "rn"),
        ("vv", "w"), ("w", "vv"),
        ("ri", "n"), ("n", "ri"),
        ("cl", "d"), ("d", "cl")
    };

    /// <summary>
    /// İki metnin güvenli OCR eşleşmesi olup olmadığını döndürür.
    /// </summary>
    public static bool IsSafeOcrMatch(
        string a,
        string b,
        string sourceLang = "en",
        IReadOnlyDictionary<string, string>? glossary = null)
    {
        if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b)) return true;
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;

        // sourceLang "en" değilse yalnızca exact match.
        if (!string.Equals(sourceLang, "en", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        // Rakam dizileri kesinlikle birebir eşit olmalıdır (l↔1 kuralından ÖNCE kontrol).
        if (HasDigits(a) || HasDigits(b))
        {
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        // Token sayısı eşit olmalı.
        string[] tokensA = a.Split(' ');
        string[] tokensB = b.Split(' ');
        if (tokensA.Length != tokensB.Length) return false;

        for (int i = 0; i < tokensA.Length; i++)
        {
            string ta = tokensA[i];
            string tb = tokensB[i];

            if (string.Equals(ta, tb, StringComparison.Ordinal)) continue;

            // Toplam karakter edit mesafesi <= 2
            if (LevenshteinDistance.Compute(ta, tb) > 2) return false;

            // Yalnızca bilinen görsel OCR karışıklık çiftlerinden oluşmalı.
            if (!AreTokensConfusionRelated(ta, tb)) return false;

            // OOV Kapısı: farklı olan token çiftinde en az biri sözlük dışı olmalı.
            bool aKnown = EnglishWordDictionary.IsKnownWord(ta, glossary);
            bool bKnown = EnglishWordDictionary.IsKnownWord(tb, glossary);
            if (aKnown && bKnown) return false; // İkisi de bilinen kelime → karışık değildir.
        }

        return true;
    }

    private static bool HasDigits(string s)
    {
        foreach (char c in s)
        {
            if (char.IsDigit(c)) return true;
        }
        return false;
    }

    /// <summary>
    /// İki farklı tokenın yalnızca bilinen görsel OCR karışıklık çiftlerinden
    /// (tekli: c↔e, l↔I, 0↔O; iki karakterli: rn↔m, vv↔w, ri↔n, cl↔d)
    /// oluştuğunu kontrol eder. Karakter bazlı hizalama yapar; uzunluk farkı
    /// en fazla 1 olabilir (iki karakterli ligature için).
    /// </summary>
    private static bool AreTokensConfusionRelated(string a, string b)
    {
        int la = a.Length, lb = b.Length;
        if (Math.Abs(la - lb) > 1) return false;

        string x = a.ToLowerInvariant();
        string y = b.ToLowerInvariant();

        if (la == lb)
        {
            // Aynı uzunluk: her pozisyon ya aynı karakter olmalı ya da tekli bir karışıklık çifti.
            bool anyDiff = false;
            for (int i = 0; i < la; i++)
            {
                if (x[i] == y[i]) continue;
                if (!IsSingleConfusion(x[i], y[i])) return false;
                anyDiff = true;
            }
            return anyDiff; // a != b zaten garantili, en az bir fark olmalı
        }

        // Uzunluk farkı 1: uzun tarafın bir yerinde iki karakterli ligature,
        // kısa tarafın karşılığı tek karakter olmalı (rn↔m, vv↔w, ri↔n, cl↔d).
        string longer = la > lb ? x : y;
        string shorter = la > lb ? y : x;
        int li = 0, si = 0;
        while (si < shorter.Length && li < longer.Length)
        {
            if (longer[li] == shorter[si]) { li++; si++; continue; }
            if (li + 1 < longer.Length)
            {
                string digraph = longer.Substring(li, 2);
                if (IsDigraphConfusion(digraph, shorter[si].ToString()))
                { li += 2; si++; continue; }
            }
            return false;
        }
        return li == longer.Length && si == shorter.Length;
    }

    private static bool IsSingleConfusion(char x, char y)
    {
        if (x == y) return false;
        foreach (var (p, q) in ConfusionPairs)
        {
            if (p.Length == 1 && q.Length == 1)
            {
                if ((x == char.ToLowerInvariant(p[0]) && y == char.ToLowerInvariant(q[0])) ||
                    (x == char.ToLowerInvariant(q[0]) && y == char.ToLowerInvariant(p[0])))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsDigraphConfusion(string x, string y)
    {
        foreach (var (p, q) in ConfusionPairs)
        {
            if (p.Length == 2 && q.Length == 1)
            {
                if ((string.Equals(x, p, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(y, q, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(x, q, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(y, p, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
