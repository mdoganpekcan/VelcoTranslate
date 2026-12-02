using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class TranslationFallbackTimeoutTests
{
    private sealed class SlowHangingProvider : ITranslationProvider
    {
        public string Name => "SlowPrimary";

        public async Task<TranslationResult> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken ct = default)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new TranslationResult(text, "ShouldNotReach", Name, 5000, false, true);
            }
            catch (OperationCanceledException)
            {
                return TranslationResult.Failed(text, Name, "Canceled", 2200);
            }
        }
    }

    private sealed class FastFallbackProvider : ITranslationProvider
    {
        public string Name => "FastFallback";

        public Task<TranslationResult> TranslateAsync(
            string text,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken ct = default)
        {
            return Task.FromResult(new TranslationResult(text, "Merhaba dünya", Name, 12, false, true));
        }
    }

    private sealed class CapturingMessageHandler : HttpMessageHandler
    {
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            const string okJson = "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Merhaba\"}]}}]}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(okJson, Encoding.UTF8, "application/json")
            };
        }
    }

    [Fact]
    public async Task TranslateAsync_WhenPrimaryHangsPastBudget_FallbackSucceedsInsteadOfTaskCanceled()
    {
        var tempCachePath = Path.Combine(Path.GetTempPath(), $"velco_fallback_test_{Guid.NewGuid():N}.json");
        try
        {
            var manager = new TranslationManager(new DiskCacheService(tempCachePath))
            {
                PrimaryProvider = new SlowHangingProvider(),
                FallbackProvider = new FastFallbackProvider()
            };

            using var outerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(4800));
            TranslationResult result = await manager.TranslateAsync("Hello world", "en", "tr", outerCts.Token);

            Assert.True(result.IsSuccess);
            Assert.Equal("FastFallback", result.ProviderName);
            Assert.Equal("Merhaba dünya", result.TranslatedText);
        }
        finally
        {
            if (File.Exists(tempCachePath))
            {
                File.Delete(tempCachePath);
            }
        }
    }

    [Fact]
    public async Task GeminiProvider_SendsThinkingBudgetZero_ForFlashLatestModels()
    {
        var handler = new CapturingMessageHandler();
        using var httpClient = new HttpClient(handler);
        var provider = new GeminiTranslationProvider(httpClient)
        {
            ApiKey = "test-api-key",
            ModelName = "gemini-flash-lite-latest"
        };

        TranslationResult result = await provider.TranslateAsync("Hello there", "en", "tr");

        Assert.True(result.IsSuccess);
        Assert.NotNull(handler.LastRequestBody);
        Assert.Contains("\"thinkingBudget\":0", handler.LastRequestBody, StringComparison.Ordinal);
    }
}
