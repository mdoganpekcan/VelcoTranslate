using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class ProviderHealthTests
{
    private sealed class CountingProvider(string name, bool shouldSucceed, string? output = null) : ITranslationProvider
    {
        public string Name => name;
        public int CallCount { get; private set; }

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            CallCount++;
            return shouldSucceed
                ? Task.FromResult(new TranslationResult(text, output ?? "Başarılı", Name, 80, false, true))
                : Task.FromResult(TranslationResult.Failed(text, Name, "Simulated error", 150));
        }
    }

    [Fact]
    public void ProviderHealthTracker_TracksRollingWindowCooldownAndRecovery()
    {
        DateTimeOffset now = new(2026, 12, 2, 14, 0, 0, TimeSpan.Zero);
        var tracker = new ProviderHealthTracker(
            windowSize: 10,
            failureCooldownThreshold: 3,
            cooldownDuration: TimeSpan.FromSeconds(30),
            clock: () => now);

        tracker.RecordSuccess("Gemini", 100);
        tracker.RecordSuccess("Gemini", 200);
        var healthy = tracker.GetSnapshot("Gemini");
        Assert.Equal(ProviderHealthStatus.Healthy, healthy.Status);
        Assert.Equal(150.0, healthy.AverageLatencyMs);
        Assert.Equal(1.0, healthy.SuccessRate);

        // 2 consecutive failures -> Degraded
        tracker.RecordFailure("Gemini");
        tracker.RecordFailure("Gemini");
        Assert.Equal(ProviderHealthStatus.Degraded, tracker.GetSnapshot("Gemini").Status);
        Assert.False(tracker.ShouldSkipProvider("Gemini"));

        // 3rd consecutive failure -> Cooldown
        tracker.RecordFailure("Gemini");
        Assert.Equal(ProviderHealthStatus.Cooldown, tracker.GetSnapshot("Gemini").Status);
        Assert.True(tracker.ShouldSkipProvider("Gemini"));

        // After 30s cooldown expires -> no longer skipped
        now = now.AddSeconds(31);
        Assert.False(tracker.ShouldSkipProvider("Gemini"));
    }

    [Fact]
    public async Task TranslationManager_SmartAutoRouting_SkipsCoolingDownPrimaryProvider()
    {
        string tempCachePath = Path.Combine(Path.GetTempPath(), $"vt_health_test_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempCachePath, TimeSpan.FromSeconds(10));
            var manager = new TranslationManager(diskCache);
            var failingPrimary = new CountingProvider("PrimaryBad", shouldSucceed: false);
            var healthyFallback = new CountingProvider("FallbackGood", shouldSucceed: true, output: "Yedek çeviri");

            manager.PrimaryProvider = failingPrimary;
            manager.FallbackProvider = healthyFallback;
            manager.SmartAutoRoutingEnabled = true;

            // Trigger 3 failures on primary to activate cooldown
            await manager.TranslateAsync("Unique sentence one for test.", "en", "tr");
            await manager.TranslateAsync("Unique sentence two for test.", "en", "tr");
            await manager.TranslateAsync("Unique sentence three for test.", "en", "tr");
            Assert.Equal(3, failingPrimary.CallCount);
            Assert.True(manager.HealthTracker.ShouldSkipProvider("PrimaryBad"));

            // 4th call should skip PrimaryBad completely and route straight to FallbackGood
            var r4 = await manager.TranslateAsync("Unique sentence four for test.", "en", "tr");
            Assert.True(r4.IsSuccess);
            Assert.Equal("Yedek çeviri", r4.TranslatedText);
            Assert.Equal(3, failingPrimary.CallCount);
            Assert.Equal(4, healthyFallback.CallCount);
        }
        finally
        {
            if (File.Exists(tempCachePath))
            {
                try { File.Delete(tempCachePath); } catch { }
            }
        }
    }
}
