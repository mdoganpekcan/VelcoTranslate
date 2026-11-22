using System;
using System.Diagnostics;
using System.Threading;
using System.Text.RegularExpressions;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Piksel-sessir (pixel-quiet) metin kararlılık debouncer'ı.
/// TimeProvider'ı enjekte eder (%100 deterministik test için sahte TimeProvider desteklenir).
///
/// Durum makinesi:
//   - OnEmptyFrame(): anchor ve best candidate'ı sıfırlar ("Yes." → boş → "Yes." tekrar emit edilebilir).
//   - OnPixelChanged(): son piksel değişim zamanını işaretler.
//   - OnOcrResult(): OCR metnini anchor ile karşılaştırır, OCR karışıklık masası ve OOV kapısıyla
//     best candidate'ı günceller; erken emit (fade-in koruması) destekler.
//   - TryEmitIfQuietOrMaxWait(): 45 ms piksel sessizliği VEYA 300 ms mutlak tavan ile emit eder.
/// </summary>
public class TextStabilityDebouncer
{
    private readonly TimeProvider _timeProvider;
    private readonly object _lock = new();

    private string _anchorText = string.Empty;
    private string _bestCandidate = string.Empty;
    private string _lastEmittedText = string.Empty;
    private DateTimeOffset _firstSeenTs;
    private DateTimeOffset _lastPixelChangeTs;
    private int _equivalentCount;

    private const int PixelQuietMs = 45;
    private const int MaxWaitMs = 300;
    private const double MinReadabilityForEarlyEmit = 0.75;

    public TextStabilityDebouncer(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        var now = _timeProvider.GetUtcNow();
        _firstSeenTs = now;
        _lastPixelChangeTs = now;
    }

    /// <summary>
    /// Boş kare: anchor, best candidate, last emitted ve first seen'ı sıfırlar.
    /// Böylece "Yes." → boşluk → "Yes." tekrar emit edilebilir.
    /// </summary>
    public void OnEmptyFrame()
    {
        lock (_lock)
        {
            _anchorText = string.Empty;
            _bestCandidate = string.Empty;
            _lastEmittedText = string.Empty;
            _firstSeenTs = _timeProvider.GetUtcNow();
            _equivalentCount = 0;
        }
    }

    /// <summary>
    /// Piksel değişimi: son piksel değişim zamanını günceller.
    /// </summary>
    public void OnPixelChanged(DateTimeOffset? now = null)
    {
        lock (_lock)
        {
            _lastPixelChangeTs = now ?? _timeProvider.GetUtcNow();
        }
    }

    /// <summary>
    /// OCR sonucunu işler ve emit edilebilen metni döndürür (null = henüz emit yok).
    /// </summary>
    public string? OnOcrResult(string cleaned, IReadOnlyDictionary<string, string>? glossary = null)
    {
        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();

            // 1. Dedup: zaten emit edilmiş olanla aynıysa emit etme.
            if (string.Equals(cleaned, _lastEmittedText, StringComparison.OrdinalIgnoreCase))
                return null;

            // 2. Aktif anchor yoksa: başlat.
            if (string.IsNullOrEmpty(_anchorText))
            {
                _anchorText = cleaned;
                _bestCandidate = cleaned;
                _firstSeenTs = now;
                _equivalentCount = 1;
                return null;
            }

            // 3. Anchor ile birebir veya güvenli OCR karışıklığı eşleşmesi.
            bool isExact = string.Equals(cleaned, _anchorText, StringComparison.Ordinal);
            bool isConfusion = OcrConfusionMatcher.IsSafeOcrMatch(_anchorText, cleaned, "en", glossary);

            if (isExact || isConfusion)
            {
                // ScoreReadability daha yüksek olanı best candidate yap.
                if (ScoreReadability(cleaned, glossary) > ScoreReadability(_bestCandidate, glossary))
                {
                    _bestCandidate = cleaned;
                }

                _equivalentCount++;

                // Fade-in koruması: en az 2 eşdeğer kare ve okunabilirlik >= 0.75 → erken emit.
                if (_equivalentCount >= 2 && ScoreReadability(_bestCandidate, glossary) >= MinReadabilityForEarlyEmit)
                {
                    _lastEmittedText = _bestCandidate;
                    string emitted = _bestCandidate;
                    // Anchor'ı temizle (emit sonrası yeni cümle için sıfır).
                    _anchorText = string.Empty;
                    _bestCandidate = string.Empty;
                    _equivalentCount = 0;
                    return emitted;
                }

                return null;
            }

            // 4. Typewriter uzantısı: cleaned anchor'ı uzatıyorsa.
            if (cleaned.StartsWith(_anchorText, StringComparison.Ordinal) && cleaned.Length > _anchorText.Length)
            {
                _anchorText = cleaned;
                _bestCandidate = cleaned;
                _firstSeenTs = now;
                _equivalentCount = 1;
                return null;
            }

            // 5. Yeni / kısalmış satır: eski anchor'ı at, yeni anchorı başlat.
            _anchorText = cleaned;
            _bestCandidate = cleaned;
            _firstSeenTs = now;
            _equivalentCount = 1;
            return null;
        }
    }

    /// <summary>
    /// Piksel sessizliği (45 ms) veya mutlak tavan (300 ms) dolmuşsa best candidate'ı emit eder.
    /// </summary>
    public string? TryEmitIfQuietOrMaxWait()
    {
        lock (_lock)
        {
            if (string.IsNullOrEmpty(_bestCandidate)) return null;

            var now = _timeProvider.GetUtcNow();
            bool pixelQuiet = (now - _lastPixelChangeTs).TotalMilliseconds >= PixelQuietMs;
            bool maxWait = (now - _firstSeenTs).TotalMilliseconds >= MaxWaitMs;

            if (!pixelQuiet && !maxWait) return null;

            _lastEmittedText = _bestCandidate;
            string emitted = _bestCandidate;
            _anchorText = string.Empty;
            _bestCandidate = string.Empty;
            _firstSeenTs = now;
            _lastPixelChangeTs = now;
            _equivalentCount = 0;
            return emitted;
        }
    }

    /// <summary>
    /// Basit okunabilirlik skoru: bilinmeyen kelime oranının tersi (0..1).
    /// Glossary terimleri de bilindiği sayılır.
    /// </summary>
    private static double ScoreReadability(string text, IReadOnlyDictionary<string, string>? glossary)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0.0;

        string[] tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return 0.0;

        int known = 0;
        foreach (var token in tokens)
        {
            if (EnglishWordDictionary.IsKnownWord(token, glossary)) known++;
        }

        return (double)known / tokens.Length;
    }

    public void Reset()
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            _anchorText = string.Empty;
            _bestCandidate = string.Empty;
            _lastEmittedText = string.Empty;
            _firstSeenTs = now;
            _lastPixelChangeTs = now;
            _equivalentCount = 0;
        }
    }

    /// <summary>
    /// OCR metnini temizler (satır sonlarını boşluğa çevirir, gereksiz karakterleri kırpar).
    /// Eski v4.1 uyumluluğu için korunmuştur.
    /// </summary>
    public static string CleanOcrText(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string[] lines = input.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var cleanedLines = lines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0);

        string joined = string.Join(" ", cleanedLines);
        joined = joined.Trim(' ', '_', '~', '|', '`', '^');

        // Normalize bullets or OCR artifacts often recognized as apostrophes (e.g. "We • re" -> "We're")
        joined = Regex.Replace(joined, @"\s*[•*]\s*", "'");

        // Sci-Fi / Retro font deterministik harf onarımları (heuristic normalizers wired directly into CleanOcrText)
        // These run BEFORE de-spacing so patterns like "or-i t-ier" are matched before spaces collapse letters.
        joined = Regex.Replace(joined, @"\btt[-—\s]*ie\b", "the", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bt[-—\s]*iell\b", "hell", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bt[-—\s]*ier['’e]*(?=\W|$|\b)", "here", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bir[-—\s]*i\b", "in", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\b(?:14|CX|qor[-—\s]*i|c:ir[-—\s]*i)\s+or[-—\s]*i\b", "going on", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bor[-—\s]*i\b", "on", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bOB[.-]+JECTIVE\b", "OBJECTIVE", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bXCV\s*eter\b", "Water", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bTr[-—\s]+[—\-a]*t\s*r[-—\s]*rierit\b", "Treatment", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bf\s*acil['’]?[t|l]y\b", "Facility", RegexOptions.IgnoreCase);

        // De-space isolated single letter prefixes attached to words (e.g. "S tay" -> "Stay", "f ocused" -> "focused")
        joined = Regex.Replace(joined, @"\b([A-Za-z])\s+([A-Za-z]{2,})\b", "$1$2");

        // De-space two isolated letters (e.g. "W e" -> "We", "o n" -> "on")
        joined = Regex.Replace(joined, @"\b([A-Za-z])\s+([A-Za-z])\b", "$1$2");

        // Normalize common OCR Turkish character artifacts in English text
        joined = joined.Replace('İ', 'I').Replace('ı', 'i');

        return joined;
    }

    public static string CleanOcrTextHeuristic(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string joined = CleanOcrText(input);

        // Sci-Fi / Retro font deterministik harf onarımları
        joined = Regex.Replace(joined, @"\btt[-—\s]*ie\b", "the", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bt[-—\s]*iell\b", "hell", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bt[-—\s]*ier['e]*\b", "here", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bir[-—\s]*i\b", "in", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bor[-—\s]*i\b", "on", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bOB[.-]+JECTIVE\b", "OBJECTIVE", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bXCV\s*eter\b", "Water", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bTr[-—\s]+[—\-a]*t\s*r[-—\s]*rierit\b", "Treatment", RegexOptions.IgnoreCase);
        joined = Regex.Replace(joined, @"\bf\s*acil['’]?[t|l]y\b", "Facility", RegexOptions.IgnoreCase);

        return joined;
    }
}
