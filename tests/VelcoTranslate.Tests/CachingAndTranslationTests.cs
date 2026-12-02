using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class CachingAndTranslationTests
{
    [Fact]
    public void LruMemoryCache_EvictsOldestWhenFull()
    {
        var cache = new LruMemoryCache<string, string>(capacity: 2);

        cache.Set("k1", "v1");
        cache.Set("k2", "v2");
        Assert.True(cache.TryGet("k1", out _));

        // Add 3rd item, k2 should be evicted because k1 was recently accessed
        cache.Set("k3", "v3");

        Assert.True(cache.TryGet("k1", out _));
        Assert.True(cache.TryGet("k3", out _));
        Assert.False(cache.TryGet("k2", out _));
    }

    private sealed class StubTranslationProvider(string resultText) : ITranslationProvider
    {
        public string Name => "Stub";
        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
            => Task.FromResult(new TranslationResult(text, resultText, Name, 12, false, true));
    }

    [Fact]
    public async Task TranslationManager_ReturnsCachedItemInstantly()
    {
        string tempCachePath = Path.Combine(Path.GetTempPath(), $"vt_cache_test_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempCachePath, TimeSpan.FromSeconds(10));
            var manager = new TranslationManager(diskCache);
            var stub = new StubTranslationProvider("Merhaba dünya");
            manager.PrimaryProvider = stub;
            manager.FallbackProvider = stub;

            // Prime the cache with a phrase not in LocalDictionary
            var r1 = await manager.TranslateAsync("Hello world from test", "en", "tr");

            // Second lookup must come from cache with 0 ms latency
            var r2 = await manager.TranslateAsync("Hello world from test", "en", "tr");

            Assert.True(r1.IsSuccess);
            Assert.False(r1.IsFromCache);
            Assert.True(r2.IsFromCache);
            Assert.Equal(0, r2.LatencyMs);
            Assert.Equal(r1.TranslatedText, r2.TranslatedText);
        }
        finally
        {
            if (File.Exists(tempCachePath))
            {
                try { File.Delete(tempCachePath); } catch { }
            }
        }
    }

    [Fact]
    public void TranslationManager_CacheKeyNormalization_RemovesDuplicateSpacesAndQuotes()
    {
        var manager = new TranslationManager();
        var normalizeMethod = typeof(TranslationManager).GetMethod("NormalizeCacheKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(normalizeMethod);

        Assert.Equal("hello world", normalizeMethod.Invoke(null, ["hello  world"]));
        Assert.Equal("hello world", normalizeMethod.Invoke(null, ["\"hello world\""]));
        Assert.Equal("hello world", normalizeMethod.Invoke(null, ["'hello world'"]));
        Assert.Equal("hello world", normalizeMethod.Invoke(null, ["\"  hello   world  \""]));
    }

    [Fact]
    public void TranslationEngine_TurkishOverlayLeakRejected_BlocksTurkishCharsWhenSourceIsEnglish()
    {
        using var engine = new TranslationEngine();
        var leakMethod = typeof(TranslationEngine).GetMethod("IsTurkishOverlayLeak", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(leakMethod);

        // Türkçe karakterli metinler leak olarak algılanmalı
        Assert.True((bool)leakMethod.Invoke(null, ["Kapanan bir kapı"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Işık"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Üç"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Ç"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Ğ"]));
        Assert.True((bool)leakMethod.Invoke(null, ["İ"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Ö"]));
        Assert.True((bool)leakMethod.Invoke(null, ["Ş"]));
        Assert.True((bool)leakMethod.Invoke(null, ["ü"]));

        // Sade İngilizce metinler leak değil
        Assert.False((bool)leakMethod.Invoke(null, ["Hello world"]));
        Assert.False((bool)leakMethod.Invoke(null, ["Wait for me."]));
        Assert.False((bool)leakMethod.Invoke(null, [""]));

        // Retro OCR single hallucinated diacritic inside English ALL-CAPS must NOT trigger Turkish leak
        Assert.False((bool)leakMethod.Invoke(null, ["fac:illtv MISSION OBüECTIVE Fac:illty'"]));
        Assert.False((bool)leakMethod.Invoke(null, ["MISSION OBüECTIVE Faclllty'Nala"]));

        // Single misread diacritic ('trappeö') inside a long English sentence must NOT be rejected as Turkish overlay leak
        Assert.False((bool)leakMethod.Invoke(null, ["Corporal Jane Rnwyn is trappeö in tine Waten Treatment Facility."]));

        // Genuine Turkish sentence with 2+ Turkish-specific characters MUST still be rejected
        Assert.True((bool)leakMethod.Invoke(null, ["Onbaşı Jane Su Arıtma Tesisinde mahsur kaldı ve yardıma ihtiyacı var."]));
    }

    private sealed class FakeImageHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Handler { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            CallCount++;
            return Handler!(request, ct);
        }
    }

    [Fact]
    public async Task TranslateImageAsync_SecondCall_ReturnsFromCache()
    {
        var manager = new TranslationManager();
        var gemini = manager.GeminiProvider;
        gemini.ApiKey = "test-api-key";

        var settingsField = typeof(GeminiTranslationProvider).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Instance);
        var settings = (AppSettings)settingsField!.GetValue(gemini)!;
        settings.VisionPrivacyConsentAccepted = true;
        settings.DailyVisionRequestLimit = 10;

        var fake = new FakeImageHandler();
        fake.Handler = async (req, ct) =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Görsel çeviri metni\"}]}}]}",
                    Encoding.UTF8, "application/json")
            };

        var httpClientField = typeof(GeminiTranslationProvider).GetField("_injectedHttpClient", BindingFlags.NonPublic | BindingFlags.Instance);
        httpClientField!.SetValue(gemini, new HttpClient(fake));

        string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("fake-image-" + Guid.NewGuid()));

        var r1 = await manager.TranslateImageAsync(base64, "en", "tr");
        Assert.True(r1.IsSuccess, r1.ErrorMessage);
        Assert.Equal("Görsel çeviri metni", r1.TranslatedText);
        Assert.Equal(1, fake.CallCount);

        var r2 = await manager.TranslateImageAsync(base64, "en", "tr");
        Assert.True(r2.IsFromCache);
        Assert.Equal(1, fake.CallCount); // ikinci çağrıda yeni HTTP isteği yapılmaz
    }

    [Fact]
    public async Task TranslateImageAsync_WithVisualHash_HitsExactAndNearShimmerWithinHamming4()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"velco_vhash_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempPath, TimeSpan.FromSeconds(3));
            var manager = new TranslationManager(diskCache);
            var gemini = manager.GeminiProvider;
            gemini.ApiKey = "test-api-key";

            var settingsField = typeof(GeminiTranslationProvider).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Instance);
            var settings = (AppSettings)settingsField!.GetValue(gemini)!;
            settings.VisionPrivacyConsentAccepted = true;
            settings.DailyVisionRequestLimit = 10;

            int responseIndex = 0;
            var fake = new FakeImageHandler();
            fake.Handler = (req, ct) =>
            {
                int idx = Interlocked.Increment(ref responseIndex);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":\"Görsel çeviri #{idx}\"}}]}}}}]}}",
                        Encoding.UTF8, "application/json")
                });
            };

            var httpClientField = typeof(GeminiTranslationProvider).GetField("_injectedHttpClient", BindingFlags.NonPublic | BindingFlags.Instance);
            httpClientField!.SetValue(gemini, new HttpClient(fake));

            ulong baseHash = 0x123456789ABCDEF0UL;
            ulong shimmerHash3Bits = baseHash ^ 0b0111UL; // Hamming distance 3 (<= 4)
            ulong distinctHash6Bits = baseHash ^ 0b11_1111UL; // Hamming distance 6 (> 4)

            string img1 = Convert.ToBase64String(Encoding.UTF8.GetBytes("frame-1"));
            string img2 = Convert.ToBase64String(Encoding.UTF8.GetBytes("frame-2-shimmer"));
            string img3 = Convert.ToBase64String(Encoding.UTF8.GetBytes("frame-3-new-subtitle"));

            // 1. Initial call populates cache & ring buffer
            var r1 = await manager.TranslateImageAsync(img1, "en", "tr", baseHash);
            Assert.True(r1.IsSuccess, r1.ErrorMessage);
            Assert.Equal("Görsel çeviri #1", r1.TranslatedText);
            Assert.Equal(1, fake.CallCount);

            // 2. Exact visualHash hit (different base64 bytes, same perceptual hash)
            var rExact = await manager.TranslateImageAsync(img2, "en", "tr", baseHash);
            Assert.True(rExact.IsFromCache);
            Assert.Equal(0, rExact.LatencyMs);
            Assert.Equal("Görsel çeviri #1", rExact.TranslatedText);
            Assert.Equal(1, fake.CallCount);

            // 3. Shimmer hit within HammingDistance <= 4 via ring buffer
            var rShimmer = await manager.TranslateImageAsync(img2, "en", "tr", shimmerHash3Bits);
            Assert.True(rShimmer.IsFromCache);
            Assert.Equal(0, rShimmer.LatencyMs);
            Assert.Equal("Görsel çeviri #1", rShimmer.TranslatedText);
            Assert.Equal(1, fake.CallCount);

            // 4. Distinct hash (HammingDistance > 4) must miss and call Gemini
            var rDistinct = await manager.TranslateImageAsync(img3, "en", "tr", distinctHash6Bits);
            Assert.False(rDistinct.IsFromCache);
            Assert.Equal("Görsel çeviri #2", rDistinct.TranslatedText);
            Assert.Equal(2, fake.CallCount);

            // 5. FlushCache() persists img_dhash_<src>_<tgt>_<16-hex> to disk atomically
            manager.FlushCache();
            Assert.True(File.Exists(tempPath));
            Assert.False(File.Exists(tempPath + ".tmp"));

            using var reloadedDiskCache = new DiskCacheService(tempPath, TimeSpan.FromSeconds(3));
            Assert.True(reloadedDiskCache.TryGet($"img_dhash_en_tr_{baseHash:X16}", out var persisted));
            Assert.Equal("Görsel çeviri #1", persisted);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp");
        }
    }

    [Fact]
    public async Task TranslateImageAsync_VisualCache_IsolatesLanguagePairsAndFallsBackToSha256WhenHashIsZero()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"velco_vhash_lang_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempPath, TimeSpan.FromSeconds(3));
            var manager = new TranslationManager(diskCache);
            var gemini = manager.GeminiProvider;
            gemini.ApiKey = "test-api-key";

            var settingsField = typeof(GeminiTranslationProvider).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Instance);
            var settings = (AppSettings)settingsField!.GetValue(gemini)!;
            settings.VisionPrivacyConsentAccepted = true;
            settings.DailyVisionRequestLimit = 20;

            int responseIndex = 0;
            var fake = new FakeImageHandler();
            fake.Handler = (req, ct) =>
            {
                int idx = Interlocked.Increment(ref responseIndex);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $"{{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":\"VisionResult #{idx}\"}}]}}}}]}}",
                        Encoding.UTF8, "application/json")
                });
            };

            var httpClientField = typeof(GeminiTranslationProvider).GetField("_injectedHttpClient", BindingFlags.NonPublic | BindingFlags.Instance);
            httpClientField!.SetValue(gemini, new HttpClient(fake));

            ulong hash = 0xAABBCCDDEEFF0011UL;
            ulong nearHash = hash ^ 0b0011UL; // Hamming distance 2
            string imgA = Convert.ToBase64String(Encoding.UTF8.GetBytes("frame-lang-A"));
            string imgB = Convert.ToBase64String(Encoding.UTF8.GetBytes("frame-lang-B"));

            // 1. Same visualHash for different target languages must NOT collide (memory, ring buffer, or disk)
            var enTr = await manager.TranslateImageAsync(imgA, "en", "tr", hash);
            Assert.False(enTr.IsFromCache);
            Assert.Equal("VisionResult #1", enTr.TranslatedText);

            var enDe = await manager.TranslateImageAsync(imgA, "en", "de", hash);
            Assert.False(enDe.IsFromCache);
            Assert.Equal("VisionResult #2", enDe.TranslatedText);

            // Near-shimmer hash for en->tr hits #1; for en->de hits #2
            var enTrNear = await manager.TranslateImageAsync(imgB, "en", "tr", nearHash);
            Assert.True(enTrNear.IsFromCache);
            Assert.Equal("VisionResult #1", enTrNear.TranslatedText);

            var enDeNear = await manager.TranslateImageAsync(imgB, "en", "de", nearHash);
            Assert.True(enDeNear.IsFromCache);
            Assert.Equal("VisionResult #2", enDeNear.TranslatedText);
            Assert.Equal(2, fake.CallCount);

            // 2. visualHash == 0UL must fall back to SHA-256 (distinct images must NOT collide even with 0UL)
            var zeroA = await manager.TranslateImageAsync(imgA, "en", "tr", 0UL);
            Assert.False(zeroA.IsFromCache);
            Assert.Equal("VisionResult #3", zeroA.TranslatedText);

            var zeroB = await manager.TranslateImageAsync(imgB, "en", "tr", 0UL);
            Assert.False(zeroB.IsFromCache);
            Assert.Equal("VisionResult #4", zeroB.TranslatedText);

            // Same image with visualHash == 0UL hits SHA-256 cache for same language pair
            var zeroACached = await manager.TranslateImageAsync(imgA, "en", "tr", 0UL);
            Assert.True(zeroACached.IsFromCache);
            Assert.Equal("VisionResult #3", zeroACached.TranslatedText);

            // Same image with visualHash == 0UL but different language pair misses
            var zeroAOtherLang = await manager.TranslateImageAsync(imgA, "en", "fr", 0UL);
            Assert.False(zeroAOtherLang.IsFromCache);
            Assert.Equal("VisionResult #5", zeroAOtherLang.TranslatedText);
            Assert.Equal(5, fake.CallCount);

            manager.FlushCache();
            using var reloaded = new DiskCacheService(tempPath, TimeSpan.FromSeconds(3));
            Assert.True(reloaded.TryGet($"img_dhash_en_tr_{hash:X16}", out var persistedTr));
            Assert.Equal("VisionResult #1", persistedTr);
            Assert.True(reloaded.TryGet($"img_dhash_en_de_{hash:X16}", out var persistedDe));
            Assert.Equal("VisionResult #2", persistedDe);
            Assert.False(reloaded.TryGet($"img_dhash_en_tr_{0UL:X16}", out _));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp");
        }
    }

    [Fact]
    public async Task DiskCacheService_DebouncedFlush_CoalescesAndWritesAtomically()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"velco_debounce_{Guid.NewGuid():N}.json");
        try
        {
            using (var cache = new DiskCacheService(tempPath, TimeSpan.FromMilliseconds(150)))
            {
                cache.Set("k1", "v1");
                cache.Flush();
                cache.Set("k2", "v2");
                cache.Flush();

                // Debounced: should not have written synchronously yet
                Assert.False(File.Exists(tempPath));

                // Wait for debounce timer to fire
                var deadline = DateTime.UtcNow.AddSeconds(2);
                while (!File.Exists(tempPath) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(30);
                }

                Assert.True(File.Exists(tempPath));
                Assert.False(File.Exists(tempPath + ".tmp"));
            }

            using var reloaded = new DiskCacheService(tempPath);
            Assert.True(reloaded.TryGet("k1", out var v1));
            Assert.True(reloaded.TryGet("k2", out var v2));
            Assert.Equal("v1", v1);
            Assert.Equal("v2", v2);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp");
        }
    }

    [Fact]
    public void DiskCacheService_Dispose_FlushesPendingDirtyWritesSynchronously()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"velco_dispose_{Guid.NewGuid():N}.json");
        try
        {
            using (var cache = new DiskCacheService(tempPath, TimeSpan.FromSeconds(30)))
            {
                cache.Set("shutdown_key", "shutdown_value");
                cache.Flush();
                Assert.False(File.Exists(tempPath));
            }

            // Dispose must have flushed synchronously
            Assert.True(File.Exists(tempPath));
            Assert.False(File.Exists(tempPath + ".tmp"));

            using var reloaded = new DiskCacheService(tempPath);
            Assert.True(reloaded.TryGet("shutdown_key", out var val));
            Assert.Equal("shutdown_value", val);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(tempPath + ".tmp")) File.Delete(tempPath + ".tmp");
        }
    }
}
