using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

/// <summary>
/// %100 çevrimdışı, Fake HttpMessageHandler ile test edilen Gemini hardening testleri.
/// Hiçbir ağ çağrısı yapılmaz.
/// </summary>
public class GeminiHardeningTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> RequestBodies { get; } = new();
        public int CallCount { get; private set; }
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Handler { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            CallCount++;
            return Handler!(request, ct);
        }
    }

    [Fact]
    public async Task ThinkingBudget_RetriesWithoutFieldOnHttp400_AndCachesCapability()
    {
        var settings = new AppSettings { GeminiApiKey = "test-key" };
        var handler = new FakeHandler();
        handler.Handler = async (req, ct) =>
        {
            string body = await req.Content.ReadAsStringAsync(ct);
            handler.RequestBodies.Add(body);

            if (handler.CallCount == 1)
            {
                // İlk deneme: thinkingBudget 400 desteklenmiyor → HTTP 400
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"thinkingBudget not supported for this model\"}}",
                        Encoding.UTF8, "application/json")
                };
            }

            // İkinci deneme (alan çıkarıldı): başarılı yanıt
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Merhaba\"}]}}]}",
                    Encoding.UTF8, "application/json")
            };
        };

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-2.5-flash",
            ApiKey = "test-key"
        };

        var result = await provider.TranslateAsync("Hello", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Merhaba", result.TranslatedText);
        Assert.Equal(2, handler.CallCount);

        // İkinci istekten thinkingConfig alanı çıkarıldı
        string secondBody = handler.RequestBodies[1];
        using var doc = JsonDocument.Parse(secondBody);
        Assert.False(doc.RootElement.GetProperty("generationConfig").TryGetProperty("thinkingConfig", out _));

        // Model, thinking-config-olmayanlar listesine eklendi
        var field = typeof(GeminiTranslationProvider).GetField(
            "_modelsWithoutThinkingConfig", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var set = Assert.IsType<HashSet<string>>(field.GetValue(provider));
        Assert.Contains("gemini-2.5-flash", set);
    }

    [Fact]
    public async Task VisionLlm_BlockedWithoutPrivacyConsent()
    {
        var settings = new AppSettings
        {
            GeminiApiKey = "key",
            VisionPrivacyConsentAccepted = false
        };
        var provider = new GeminiTranslationProvider(new HttpClient(new FakeHandler()), settings)
        {
            ApiKey = "key"
        };

        var result = await provider.TranslateImageAsync("base64image", "en", "tr");

        Assert.False(result.IsSuccess);
        Assert.Contains("onay", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VisionLlm_EnforcesPersistentDailyCostCap_AcrossReload()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 2,
            VisionUsageDate = today,
            VisionUsageCount = 2 // Kota zaten dolu
        };

        // İlk oturum
        var provider1 = new GeminiTranslationProvider(new HttpClient(new FakeHandler()), settings)
        {
            ApiKey = "key"
        };
        var r1 = await provider1.TranslateImageAsync("img1", "en", "tr");
        Assert.False(r1.IsSuccess);
        Assert.Contains("kota", r1.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Uygulama yeniden yüklendi (yeni provider örneği, aynı kalıcı ayarlar)
        var provider2 = new GeminiTranslationProvider(new HttpClient(new FakeHandler()), settings)
        {
            ApiKey = "key"
        };
        var r2 = await provider2.TranslateImageAsync("img2", "en", "tr");
        Assert.False(r2.IsSuccess);
        Assert.Contains("kota", r2.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RollingContext_CapsAtFiveLines()
    {
        var provider = new GeminiTranslationProvider();
        for (int i = 1; i <= 7; i++)
        {
            provider.AddRecentLine($"Line {i}");
        }

        var field = typeof(GeminiTranslationProvider).GetField(
            "_recentLines", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var queue = Assert.IsType<Queue<string>>(field.GetValue(provider));

        Assert.Equal(5, queue.Count);
        Assert.Equal("Line 3", queue.ElementAt(0)); // En eski 2 satır atıldı
        Assert.Equal("Line 7", queue.Last());      // En yeni satır kalıyor
    }

    [Fact]
    public async Task VisionLlm_SuccessfulCall_SendsInlineDataAndIncrementsQuota()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "test-api-key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 10,
            VisionUsageDate = today,
            VisionUsageCount = 3
        };

        var handler = new FakeHandler();
        handler.Handler = async (req, ct) =>
        {
            string body = await req.Content.ReadAsStringAsync(ct);
            handler.RequestBodies.Add(body);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Su Arıtma Tesisi\"}]}}]}",
                    Encoding.UTF8, "application/json")
            };
        };

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-2.5-flash",
            ApiKey = "test-api-key"
        };

        var result = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Su Arıtma Tesisi", result.TranslatedText);
        Assert.Equal(4, settings.VisionUsageCount); // Kota 3 -> 4 oldu
        Assert.Single(handler.RequestBodies);

        // İstek gövdesinde inline_data olduğunu doğrula
        using var doc = JsonDocument.Parse(handler.RequestBodies[0]);
        var contents = doc.RootElement.GetProperty("contents");
        var parts = contents[0].GetProperty("parts");
        Assert.True(parts[0].TryGetProperty("inline_data", out var inlineData));
        Assert.Equal("image/jpeg", inlineData.GetProperty("mime_type").GetString());
        Assert.Equal("dGVzdA==", inlineData.GetProperty("data").GetString());
    }

    [Fact]
    public async Task VisionLlm_RetriesWithGemini25Flash_WhenConfiguredModelReturns404()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "test-api-key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 10,
            VisionUsageDate = today,
            VisionUsageCount = 0
        };

        var requestedUrls = new List<string>();
        var handler = new FakeHandler();
        handler.Handler = async (req, ct) =>
        {
            requestedUrls.Add(req.RequestUri!.ToString());
            string body = await req.Content!.ReadAsStringAsync(ct);
            handler.RequestBodies.Add(body);

            if (handler.CallCount == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("{\"error\":{\"code\":404,\"message\":\"Model not found\"}}",
                        Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Görev Hedefi: Su Arıtma Tesisi\"}]}}]}",
                    Encoding.UTF8, "application/json")
            };
        };

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-nonexistent-model",
            ApiKey = "test-api-key"
        };

        var result = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Görev Hedefi: Su Arıtma Tesisi", result.TranslatedText);
        Assert.Equal(2, handler.CallCount);
        Assert.Contains("/models/gemini-nonexistent-model:generateContent", requestedUrls[0]);
        Assert.Contains("/models/gemini-2.5-flash:generateContent", requestedUrls[1]);
        Assert.Equal(1, settings.VisionUsageCount);
    }

    [Fact]
    public void StaleModelName_NormalizedToGemini25Flash_InProfileAndSettings()
    {
        var profile = new VelcoTranslate.Core.Models.GameProfile { GeminiModel = "gemini-3.5-flash-lite" };
        var settings = new AppSettings { GeminiModel = "gemini-3.5-flash-lite" };

        Assert.Equal("gemini-2.5-flash", profile.GeminiModel);
        Assert.Equal("gemini-2.5-flash", settings.GeminiModel);
        Assert.Equal("gemini-2.5-flash", GeminiTranslationProvider.NormalizeModelName("gemini-3.5-flash-lite"));
    }

    [Fact]
    public async Task VisionLlm_UnlimitedQuota_WhenDailyLimitIsZero_AllowsCallsAndIncrementsCount()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "test-api-key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 0, // 0 = Sınırsız
            VisionUsageDate = today,
            VisionUsageCount = 750
        };

        var handler = new FakeHandler();
        handler.Handler = (req, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Sınırsız Çeviri Başarılı\"}]}}]}",
                Encoding.UTF8, "application/json")
        });

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-2.5-flash",
            ApiKey = "test-api-key"
        };

        var result = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.Equal("Sınırsız Çeviri Başarılı", result.TranslatedText);
        Assert.Equal(751, settings.VisionUsageCount);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task VisionLlm_FallsBackToFlashLiteLatestAndCaches_WhenGemini25FlashReturns404()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "test-api-key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 10,
            VisionUsageDate = today,
            VisionUsageCount = 0
        };

        var requestedUrls = new List<string>();
        var handler = new FakeHandler();
        handler.Handler = (req, ct) =>
        {
            string url = req.RequestUri!.ToString();
            requestedUrls.Add(url);

            if (url.Contains("/models/gemini-2.5-flash:generateContent", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("{\"error\":{\"code\":404,\"message\":\"Model not found\"}}",
                        Encoding.UTF8, "application/json")
                });
            }

            if (url.Contains("/models/gemini-flash-lite-latest:generateContent", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Su Arıtma Tesisine Git\"}]}}]}",
                        Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-2.5-flash",
            ApiKey = "test-api-key"
        };

        // First call: 404 on gemini-2.5-flash -> falls back and succeeds on gemini-flash-lite-latest
        var result1 = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");
        Assert.True(result1.IsSuccess);
        Assert.Equal("Su Arıtma Tesisine Git", result1.TranslatedText);
        Assert.Equal(2, requestedUrls.Count);
        Assert.Contains("/models/gemini-2.5-flash:generateContent", requestedUrls[0]);
        Assert.Contains("/models/gemini-flash-lite-latest:generateContent", requestedUrls[1]);

        // Second call: uses cached fallback model directly without repeating 404 on gemini-2.5-flash
        var result2 = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");
        Assert.True(result2.IsSuccess);
        Assert.Equal(3, requestedUrls.Count);
        Assert.Contains("/models/gemini-flash-lite-latest:generateContent", requestedUrls[2]);
        Assert.Equal(2, settings.VisionUsageCount);
    }

    [Fact]
    public async Task VisionLlm_QueriesAvailableModels_WhenAllStaticFallbacksReturn404()
    {
        string today = DateTime.UtcNow.Date.ToString("yyyy-MM-dd");
        var settings = new AppSettings
        {
            GeminiApiKey = "test-api-key",
            VisionPrivacyConsentAccepted = true,
            DailyVisionRequestLimit = 10,
            VisionUsageDate = today,
            VisionUsageCount = 0
        };

        var requestedUrls = new List<string>();
        var handler = new FakeHandler();
        handler.Handler = (req, ct) =>
        {
            string url = req.RequestUri!.ToString();
            requestedUrls.Add(url);

            if (req.Method == HttpMethod.Get && url.EndsWith("/v1beta/models", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"models\":[{\"name\":\"models/gemini-2.0-flash-exp\",\"supportedGenerationMethods\":[\"generateContent\"]}]}",
                        Encoding.UTF8, "application/json")
                });
            }

            if (url.Contains("/models/gemini-2.0-flash-exp:generateContent", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Dinamik Model Başarılı\"}]}}]}",
                        Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        };

        var provider = new GeminiTranslationProvider(new HttpClient(handler), settings)
        {
            ModelName = "gemini-2.5-flash",
            ApiKey = "test-api-key"
        };

        var result = await provider.TranslateImageAsync("dGVzdA==", "en", "tr");
        Assert.True(result.IsSuccess);
        Assert.Equal("Dinamik Model Başarılı", result.TranslatedText);
        Assert.Contains(requestedUrls, u => u.EndsWith("/v1beta/models", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(requestedUrls, u => u.Contains("/models/gemini-2.0-flash-exp:generateContent", StringComparison.OrdinalIgnoreCase));
    }
}
