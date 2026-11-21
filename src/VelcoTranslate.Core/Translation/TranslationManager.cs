using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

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
    public GamePatchDatabase PatchDatabase => _patchDatabase;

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

        string cacheKey = $"{sourceLang}->{targetLang}:{cleaned.ToLowerInvariant()}";

        // 1. Check Game Patch & Community Subtitle Database (0 ms Human Translation)
        if (_patchDatabase.TryFindDialogue(cleaned, out var patchTranslation))
        {
            var res = TranslationResult.Cached(cleaned, patchTranslation, "Oyun Yaması / Replik Veritabanı (0 ms)");
            _memoryCache.Set(cacheKey, patchTranslation);
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 2. Check Memory Cache (0 ms)
        if (_memoryCache.TryGet(cacheKey, out var memCached) && !string.IsNullOrEmpty(memCached))
        {
            var res = TranslationResult.Cached(cleaned, memCached, "Bellek Önbelleği (0 ms)");
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 3. Check Fast Local Offline Gaming Dictionary (< 0.2 ms)
        var dictResult = await _localDictionary.TranslateAsync(cleaned, sourceLang, targetLang, ct);
        if (dictResult.IsSuccess && !string.IsNullOrEmpty(dictResult.TranslatedText))
        {
            _memoryCache.Set(cacheKey, dictResult.TranslatedText);
            TranslationCompleted?.Invoke(dictResult);
            return dictResult;
        }

        // 4. Check Disk Cache (0 ms)
        if (_diskCache.TryGet(cacheKey, out var diskCached) && !string.IsNullOrEmpty(diskCached))
        {
            _memoryCache.Set(cacheKey, diskCached);
            var res = TranslationResult.Cached(cleaned, diskCached, "Disk Önbelleği (0 ms)");
            TranslationCompleted?.Invoke(res);
            return res;
        }

        // 5. Apply Game Glossary (Protect character names and game terms)
        string textToTranslate = Glossary.ProtectTerms(cleaned, out var glossaryReplacements);

        // 6. Query Primary Provider (e.g. Gemini, DeepL, Google, etc.)
        TranslationResult result = await PrimaryProvider.TranslateAsync(textToTranslate, sourceLang, targetLang, ct);

        // 7. Query Fallback if primary failed
        if (!result.IsSuccess && FallbackProvider != null && FallbackProvider != PrimaryProvider)
        {
            result = await FallbackProvider.TranslateAsync(textToTranslate, sourceLang, targetLang, ct);
        }

        // 7b. Secondary free fallback (MyMemory) if both primary and Google fallback failed
        if (!result.IsSuccess && _myMemory != PrimaryProvider && _myMemory != FallbackProvider)
        {
            result = await _myMemory.TranslateAsync(textToTranslate, sourceLang, targetLang, ct);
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
        }

        TranslationCompleted?.Invoke(result);
        return result;
    }

    /// <summary>
    /// Tüm çeviri önbelleğini temizler: bellek (LRU) ve disk önbelleği.
    /// </summary>
    public void ClearCache()
    {
        _memoryCache.Clear();
        _diskCache.Clear();
    }
}
