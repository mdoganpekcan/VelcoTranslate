using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Vision;
using System.Reflection;
using System.Text;

namespace VelcoTranslate.Core.Translation;

public class TranslationManager
{
    private readonly LruMemoryCache<string, string> _memoryCache;
    private readonly DiskCacheService _diskCache;
    private readonly GamePatchDatabase _patchDatabase = new();
    private readonly LocalDictionaryTranslationProvider _localDictionary = new();
    private readonly GeminiTranslationProvider _gemini = new();
    private readonly DeepLTranslationProvider _deepL = new();
    private readonly GoogleWebTranslationProvider _google = new();
    private readonly MyMemoryTranslationProvider _myMemory = new();
    private readonly OpenAiCompatibleTranslationProvider _openAi = new();
    private readonly LocalSidecarTranslationProvider _sidecar = new();

    private readonly List<ITranslationProvider> _providers = new();

    public GameGlossary Glossary { get; } = new();
    public DialogueContextBuffer DialogueContext { get; } = new();
    public ProviderHealthTracker HealthTracker { get; } = new();
    public DiskCacheService DiskCache => _diskCache;
    public bool EnableDialogueContext { get; set; } = true;
    public bool SmartAutoRoutingEnabled { get; set; } = true;
    public GamePatchDatabase PatchDatabase => _patchDatabase;

    /// <summary>
    /// When true, enables a bounded secondary OOV cache lookup over the last 64 OCR inputs,
    /// gated by OcrConfusionMatcher.IsSafeOcrMatch. Default: false.
    /// </summary>
    public bool EnableSecondaryOcrCacheLookup { get; set; }

    private readonly LinkedList<string> _recentOcrInputs = new();
    private const int MaxRecentOcrInputs = 64;

    private const int MaxRecentVisualHashes = 64;
    private const int VisualHashHammingThreshold = 4;
    private readonly (ulong Hash, string SourceLanguage, string TargetLanguage, string Translation)[] _recentVisualHashes =
        new (ulong, string, string, string)[MaxRecentVisualHashes];
    private int _recentVisualHashCount;
    private int _recentVisualHashNextIndex;

    public event Action<TranslationResult>? TranslationCompleted;

    public IReadOnlyList<ITranslationProvider> AvailableProviders => _providers.AsReadOnly();
    public ITranslationProvider PrimaryProvider { get; set; }
    public ITranslationProvider FallbackProvider { get; set; }

    public GeminiTranslationProvider GeminiProvider => _gemini;
    public DeepLTranslationProvider DeepLProvider => _deepL;
    public LocalDictionaryTranslationProvider LocalDictionary => _localDictionary;
    public OpenAiCompatibleTranslationProvider OpenAiProvider => _openAi;
    public LocalSidecarTranslationProvider SidecarProvider => _sidecar;

    public TranslationManager(DiskCacheService? diskCache = null, int memoryCacheCapacity = 1000)
    {
        _memoryCache = new LruMemoryCache<string, string>(memoryCacheCapacity);
        _diskCache = diskCache ?? new DiskCacheService();

        _providers.Add(_gemini);
        _providers.Add(_deepL);
        _providers.Add(_google);
        _providers.Add(_localDictionary);
        _providers.Add(_openAi);
        _providers.Add(_sidecar);
        _providers.Add(_myMemory);

        PrimaryProvider = _gemini;
        FallbackProvider = _google;
    }

    public void SetPrimaryProviderByName(string name)
    {
        var found = _providers.FirstOrDefault(p =>
            p.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (found != null)
        {
            PrimaryProvider = found;
        }
    }

    public async Task<TranslationResult> TranslateAsync(
        string text,
        string sourceLang = "en",
        string targetLang = "tr",
        CancellationToken ct = default)
    {
        string cleaned = text.Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return TranslationResult.Failed(text, "None", "Empty text");
        }

        // Kural 5: Önbellek anahtarını normalize et — çift boşlukları teke indir,
        // baştaki/sondaki tırnak işaretlerini temizle ki aynı replik her zaman aynı anahtarla eşleşsin.
        cleaned = NormalizeCacheKey(cleaned);

        // Tam eşleşme önbellek anahtarı: sourceLang | targetLang | providerId | modelId | glossaryHash | contextHash
        // (<= 2 kelimelik kısa yanıtlarda contextHash atılır → farklı bağlamlarda 0 ms HIT)
        string cacheKey = BuildCacheKey(sourceLang, targetLang, cleaned);

        // Önbellek sorgusunu logla (hit / miss).
        Log.Debug("CACHE", $"Cache MISS: '{cleaned}'");

        // 1. Check Game Patch & Community Subtitle Database (0 ms Human Translation)
        if (_patchDatabase.TryFindDialogue(cleaned, out var patchTranslation))
        {
            var res = TranslationResult.Cached(cleaned, patchTranslation, "Oyun Yaması / Replik Veritabanı (0 ms)");
            _memoryCache.Set(cacheKey, patchTranslation);
            RecordContextIfEnabled(cleaned, patchTranslation);
            TranslationCompleted?.Invoke(res);
            Log.Debug("CACHE", $"Cache HIT [Oyun Yaması]: '{cleaned}'");
            return res;
        }

        // 2. Check Memory Cache (0 ms)
        if (_memoryCache.TryGet(cacheKey, out var memCached) && !string.IsNullOrEmpty(memCached))
        {
            var res = TranslationResult.Cached(cleaned, memCached, "Bellek Önbelleği (0 ms)");
            RecordContextIfEnabled(cleaned, memCached);
            TranslationCompleted?.Invoke(res);
            Log.Debug("CACHE", $"Cache HIT [Bellek]: '{cleaned}'");
            return res;
        }

        // 3. Check Fast Local Offline Gaming Dictionary (< 0.2 ms)
        var dictResult = await _localDictionary.TranslateAsync(cleaned, sourceLang, targetLang, ct);
        if (dictResult.IsSuccess && !string.IsNullOrEmpty(dictResult.TranslatedText))
        {
            _memoryCache.Set(cacheKey, dictResult.TranslatedText);
            RecordContextIfEnabled(cleaned, dictResult.TranslatedText);
            TranslationCompleted?.Invoke(dictResult);
            Log.Debug("CACHE", $"Cache HIT [Sözlük]: '{cleaned}'");
            return dictResult;
        }

        // 4. Check Disk Cache (0 ms)
        if (_diskCache.TryGet(cacheKey, out var diskCached) && !string.IsNullOrEmpty(diskCached))
        {
            _memoryCache.Set(cacheKey, diskCached);
            var res = TranslationResult.Cached(cleaned, diskCached, "Disk Önbelleği (0 ms)");
            RecordContextIfEnabled(cleaned, diskCached);
            TranslationCompleted?.Invoke(res);
            Log.Debug("CACHE", $"Cache HIT [Disk]: '{cleaned}'");
            return res;
        }

        // 4b. Secondary OOV cache lookup (bounded, gated by OcrConfusionMatcher.IsSafeOcrMatch)
        if (EnableSecondaryOcrCacheLookup)
        {
            var secondary = TrySecondaryOcrLookup(sourceLang, targetLang, cleaned);
            if (secondary != null)
            {
                var res = TranslationResult.Cached(cleaned, secondary, "Önbellek [İkincil OOV]");
                RecordContextIfEnabled(cleaned, secondary);
                TranslationCompleted?.Invoke(res);
                Log.Debug("CACHE", $"Cache HIT [İkincil OOV]: '{cleaned}'");
                return res;
            }
        }

        // 5. Apply Game Glossary (Protect character names and game terms)
        string textToTranslate = Glossary.ProtectTerms(cleaned, out var glossaryReplacements);
        IReadOnlyList<DialogueContextEntry>? recentContext = EnableDialogueContext ? DialogueContext.GetRecentContext() : null;

        // 6 & 7. Query Primary Provider with bounded budget and smart health-based routing when a FallbackProvider exists
        TranslationResult result;
        if (FallbackProvider != null && FallbackProvider != PrimaryProvider)
        {
            if (SmartAutoRoutingEnabled && HealthTracker.ShouldSkipProvider(PrimaryProvider.Name))
            {
                Log.Warn("TRANSLATE", $"Smart-routing around cooling-down primary [{PrimaryProvider.Name}] -> [{FallbackProvider.Name}].");
                using var fallbackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                fallbackCts.CancelAfter(TimeSpan.FromMilliseconds(1800));
                result = await TranslateWithTrackedHealthAsync(FallbackProvider, textToTranslate, recentContext, sourceLang, targetLang, fallbackCts.Token);
            }
            else
            {
                using var primaryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                primaryCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
                result = await TranslateWithTrackedHealthAsync(PrimaryProvider, textToTranslate, recentContext, sourceLang, targetLang, primaryCts.Token);

                if (!result.IsSuccess)
                {
                    Log.Warn("TRANSLATE", $"Primary provider [{PrimaryProvider.Name}] failed ({result.ErrorMessage}); trying fallback [{FallbackProvider.Name}].");
                    if (!ct.IsCancellationRequested)
                    {
                        using var fallbackCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        fallbackCts.CancelAfter(TimeSpan.FromMilliseconds(1800));
                        result = await TranslateWithTrackedHealthAsync(FallbackProvider, textToTranslate, recentContext, sourceLang, targetLang, fallbackCts.Token);
                    }
                }
            }

            // 7b. Secondary free fallback (MyMemory) if both primary and fallback failed
            if (!result.IsSuccess && !ct.IsCancellationRequested && _myMemory != PrimaryProvider && _myMemory != FallbackProvider)
            {
                Log.Warn("TRANSLATE", $"Fallback provider [{FallbackProvider.Name}] failed ({result.ErrorMessage}); trying [{_myMemory.Name}].");
                result = await TranslateWithTrackedHealthAsync(_myMemory, textToTranslate, recentContext, sourceLang, targetLang, ct);
            }
        }
        else
        {
            result = await TranslateWithTrackedHealthAsync(PrimaryProvider, textToTranslate, recentContext, sourceLang, targetLang, ct);

            // 7b. Secondary free fallback (MyMemory) if primary failed
            if (!result.IsSuccess && !ct.IsCancellationRequested && _myMemory != PrimaryProvider)
            {
                Log.Warn("TRANSLATE", $"Primary provider [{PrimaryProvider.Name}] failed ({result.ErrorMessage}); trying [{_myMemory.Name}].");
                result = await TranslateWithTrackedHealthAsync(_myMemory, textToTranslate, recentContext, sourceLang, targetLang, ct);
            }
        }

        // 8. Restore Protected Terms
        if (result.IsSuccess && glossaryReplacements.Count > 0)
        {
            string restored = Glossary.RestoreTerms(result.TranslatedText, glossaryReplacements);
            result = new TranslationResult(cleaned, restored, result.ProviderName, result.LatencyMs, false, true);
        }

        // 9. Store in caches if successful
        if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            _memoryCache.Set(cacheKey, result.TranslatedText);
            _diskCache.Set(cacheKey, result.TranslatedText);
            _diskCache.Flush();

            TrackRecentOcrInput(cleaned);
            RecordContextIfEnabled(cleaned, result.TranslatedText);
        }

        TranslationCompleted?.Invoke(result);
        return result;
    }

    public virtual Task<TranslationResult> TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        => TranslateImageAsync(base64Image, sourceLanguage, targetLanguage, visualHash: null, ct);

    public virtual async Task<TranslationResult> TranslateImageAsync(
        string base64Image,
        string sourceLanguage,
        string targetLanguage,
        ulong? visualHash,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(base64Image))
            return TranslationResult.Failed(string.Empty, "Manager", "Görüntü verisi boş.");

        bool useVisualHash = visualHash is > 0UL;
        string cacheKey = useVisualHash
            ? $"img_dhash_{sourceLanguage}_{targetLanguage}_{visualHash!.Value:X16}"
            : $"img_{sourceLanguage}_{targetLanguage}_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(base64Image)));

        // 1. Exact memory cache lookup
        if (_memoryCache.TryGet(cacheKey, out var memCached) && !string.IsNullOrEmpty(memCached))
        {
            var res = TranslationResult.Cached(string.Empty, memCached, "Bellek Önbelleği");
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 1b. Bounded perceptual dHash ring buffer lookup (HammingDistance <= 4) for 1-2px shimmer tolerance
        if (useVisualHash && TryLookupVisualHashRingBuffer(visualHash!.Value, sourceLanguage, targetLanguage, out var nearCached) && !string.IsNullOrEmpty(nearCached))
        {
            var res = TranslationResult.Cached(string.Empty, nearCached, "Bellek Önbelleği (dHash)");
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 2. Disk cache lookup
        if (_diskCache.TryGet(cacheKey, out var diskCached) && !string.IsNullOrEmpty(diskCached))
        {
            _memoryCache.Set(cacheKey, diskCached);
            if (useVisualHash)
            {
                TrackRecentVisualHash(visualHash!.Value, sourceLanguage, targetLanguage, diskCached);
            }

            var res = TranslationResult.Cached(string.Empty, diskCached, "Disk Önbelleği");
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 3. Call Gemini vision provider
        var result = await _gemini.TranslateImageAsync(base64Image, sourceLanguage, targetLanguage, ct);

        // 4. Store in caches if successful
        if (result.IsSuccess && !string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            _memoryCache.Set(cacheKey, result.TranslatedText);
            _diskCache.Set(cacheKey, result.TranslatedText);
            _diskCache.Flush();

            if (useVisualHash)
            {
                TrackRecentVisualHash(visualHash!.Value, sourceLanguage, targetLanguage, result.TranslatedText);
            }
        }

        TranslationCompleted?.Invoke(result);
        return result;
    }

    /// <summary>
    /// Builds the full cache key: sourceLang | targetLang | providerId | modelId | glossaryHash | textHash [| contextHash].
    /// Always includes a case-insensitive hash of the normalized source text so short replies never collide;
    /// only omits surrounding context for short replies (<= 2 words matching IsShortReply).
    /// </summary>
    private string BuildCacheKey(string sourceLang, string targetLang, string cleaned)
    {
        string providerId = PrimaryProvider?.Name ?? "None";
        string modelId = PrimaryProvider switch
        {
            GeminiTranslationProvider g => g.ModelName,
            _ => PrimaryProvider?.Name ?? "None"
        };
        string glossaryHash = ComputeGlossaryHash(Glossary);

        int wordCount = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        bool isShortReply = wordCount <= 2 && IsShortReply(cleaned);

        string normalizedSource = isShortReply
            ? cleaned.Trim().TrimEnd('.', '!', '?').ToLowerInvariant()
            : cleaned.Trim().ToLowerInvariant();
        string textHash = ComputeShortHash(normalizedSource);

        return $"{sourceLang}|{targetLang}|{providerId}|{modelId}|{glossaryHash}|{textHash}";
    }

    /// <summary>
    /// Common short replies that skip contextHash so "Yes." / "Okay." / "No." hit 0 ms
    /// regardless of surrounding context.
    /// </summary>
    private static bool IsShortReply(string text)
    {
        var t = text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
        return t == "yes" || t == "y" || t == "okay" || t == "ok" || t == "no" || t == "nope" || t == "yep" || t == "sure";
    }

    private static string ComputeGlossaryHash(GameGlossary glossary)
    {
        var terms = glossary.Terms;
        if (terms.Count == 0) return "0";
        var sb = new StringBuilder();
        foreach (var kvp in terms.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(kvp.Key).Append('=').Append(kvp.Value).Append('|');
        }
        return ComputeShortHash(sb.ToString());
    }

    private static string ComputeShortHash(string input)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).AsSpan(0, 8).ToString();
    }

    /// <summary>
    /// Bounded secondary lookup over the last 64 OCR inputs, gated by OcrConfusionMatcher.IsSafeOcrMatch.
    /// Returns the cached translation if a safe OCR match is found.
    /// </summary>
    private string? TrySecondaryOcrLookup(string sourceLang, string targetLang, string cleaned)
    {
        lock (_lock)
        {
            foreach (var recent in _recentOcrInputs)
            {
                if (OcrConfusionMatcher.IsSafeOcrMatch(recent, cleaned, sourceLang, Glossary.Terms))
                {
                    var key = BuildCacheKey(sourceLang, targetLang, recent);
                    if (_memoryCache.TryGet(key, out var cached) && !string.IsNullOrEmpty(cached))
                        return cached;
                }
            }
        }
        return null;
    }

    private readonly object _lock = new();

    private void TrackRecentOcrInput(string cleaned)
    {
        lock (_lock)
        {
            _recentOcrInputs.AddLast(cleaned);
            while (_recentOcrInputs.Count > MaxRecentOcrInputs)
                _recentOcrInputs.RemoveFirst();
        }
    }

    private void TrackRecentVisualHash(ulong hash, string sourceLanguage, string targetLanguage, string translation)
    {
        lock (_lock)
        {
            _recentVisualHashes[_recentVisualHashNextIndex] = (hash, sourceLanguage, targetLanguage, translation);
            _recentVisualHashNextIndex = (_recentVisualHashNextIndex + 1) % MaxRecentVisualHashes;
            if (_recentVisualHashCount < MaxRecentVisualHashes)
            {
                _recentVisualHashCount++;
            }
        }
    }

    private bool TryLookupVisualHashRingBuffer(ulong hash, string sourceLanguage, string targetLanguage, out string? translation)
    {
        lock (_lock)
        {
            int bestDistance = VisualHashHammingThreshold + 1;
            string? bestTranslation = null;

            for (int i = 0; i < _recentVisualHashCount; i++)
            {
                var entry = _recentVisualHashes[i];
                if (!string.Equals(entry.SourceLanguage, sourceLanguage, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int distance = PerceptualImageHash.HammingDistance(entry.Hash, hash);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestTranslation = entry.Translation;
                    if (distance == 0)
                    {
                        break;
                    }
                }
            }

            if (bestTranslation != null)
            {
                translation = bestTranslation;
                return true;
            }
        }

        translation = null;
        return false;
    }

    /// <summary>
    /// Synchronously flushes any pending disk cache writes. Call on application shutdown or tests.
    /// </summary>
    public void FlushCache()
    {
        _diskCache.FlushNow();
    }

    /// <summary>
    /// Tüm çeviri önbelleğini temizler: bellek (LRU) ve disk önbelleği.
    /// </summary>
    private async Task<TranslationResult> TranslateWithTrackedHealthAsync(
        ITranslationProvider provider,
        string text,
        IReadOnlyList<DialogueContextEntry>? context,
        string sourceLang,
        string targetLang,
        CancellationToken ct)
    {
        TranslationResult res = await TranslateWithProviderAsync(provider, text, context, sourceLang, targetLang, ct);
        if (res.IsSuccess)
        {
            HealthTracker.RecordSuccess(provider.Name, res.LatencyMs);
        }
        else
        {
            HealthTracker.RecordFailure(provider.Name, res.LatencyMs);
        }
        return res;
    }

    private static Task<TranslationResult> TranslateWithProviderAsync(
        ITranslationProvider provider,
        string text,
        IReadOnlyList<DialogueContextEntry>? context,
        string sourceLang,
        string targetLang,
        CancellationToken ct)
    {
        if (context is { Count: > 0 } && provider is IContextAwareTranslationProvider contextProvider)
        {
            return contextProvider.TranslateWithContextAsync(text, context, sourceLang, targetLang, ct);
        }

        return provider.TranslateAsync(text, sourceLang, targetLang, ct);
    }

    private void RecordContextIfEnabled(string sourceText, string translatedText)
    {
        if (EnableDialogueContext)
        {
            DialogueContext.Record(sourceText, translatedText);
        }
    }

    public void ClearCache()
    {
        _memoryCache.Clear();
        _diskCache.Clear();
        DialogueContext.Clear();
        lock (_lock)
        {
            _recentOcrInputs.Clear();
            _recentVisualHashCount = 0;
            _recentVisualHashNextIndex = 0;
            Array.Clear(_recentVisualHashes);
        }
    }

    /// <summary>
    /// Önbellek anahtarını normalize eder: çift boşlukları teke indirir ve
    /// baştaki/sondaki tırnak işaretlerini temizler. Aynı replik her zaman aynı anahtar
    /// üzerinden eşleşir, böylece önbellek miss'leri minimize edilir.
    /// </summary>
    private static string NormalizeCacheKey(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // Çift boşlukları teke indir
        while (text.Contains("  "))
        {
            text = text.Replace("  ", " ");
        }
        // Baştaki/sondaki tırnak işaretlerini temizle
        text = text.Trim('"', '\'').Trim();
        return text;
    }
}
