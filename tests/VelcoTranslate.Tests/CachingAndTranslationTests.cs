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

    [Fact]
    public async Task TranslationManager_ReturnsCachedItemInstantly()
    {
        var manager = new TranslationManager();

        // Prime the cache
        var r1 = await manager.TranslateAsync("Hello", "en", "tr");

        // Second lookup must come from cache with 0 ms latency
        var r2 = await manager.TranslateAsync("Hello", "en", "tr");

        Assert.True(r2.IsFromCache);
        Assert.Equal(0, r2.LatencyMs);
        Assert.Equal(r1.TranslatedText, r2.TranslatedText);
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
}
