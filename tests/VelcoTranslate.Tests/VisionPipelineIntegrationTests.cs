using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;

namespace VelcoTranslate.Tests;

public class VisionPipelineIntegrationTests
{
    private sealed class FakeGeminiHttpHandler : HttpMessageHandler
    {
        public int CallCount => _callCount;
        private int _callCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _callCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"candidates\":[{{\"content\":{{\"parts\":[{{\"text\":\"Tavernaya gel #{idx}\"}}]}}}}]}}",
                    Encoding.UTF8,
                    "application/json")
            });
        }
    }

    private sealed class DummyOcrEngine : IOcrEngine
    {
        public string Name => "DummyOcr";
        public bool IsLanguageSupported(string languageTag) => true;
        public Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
            => Task.FromResult(string.Empty);
        public Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(string.Empty, null));
    }

    private static long MsToTicks(long ms) => (long)(ms * (Stopwatch.Frequency / 1000.0));

    private static byte[] CreateSubtitleBgraFrame(int width, int height, byte bgB, byte bgG, byte bgR, bool addCornerShimmer)
    {
        byte[] bgra = new byte[width * height * 4];

        // Fill background
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = bgB;
            bgra[i + 1] = bgG;
            bgra[i + 2] = bgR;
            bgra[i + 3] = 255;
        }

        // Draw asymmetric bright white subtitle-like glyphs across rows 12..28 so dHash has strong non-zero gradients
        void FillRect(int x0, int y0, int x1, int y1)
        {
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int idx = (y * width + x) * 4;
                    bgra[idx] = 255;
                    bgra[idx + 1] = 255;
                    bgra[idx + 2] = 255;
                    bgra[idx + 3] = 255;
                }
            }
        }

        FillRect(10, 12, 26, 26);
        FillRect(34, 14, 52, 24);
        FillRect(60, 12, 74, 28);

        if (addCornerShimmer)
        {
            // Flip 12 pixels in the bottom-right corner (> 0.15% of 90x40 = 5.4px) to trigger FrameDiffDetector
            // while keeping perceptual dHash within HammingDistance <= 4.
            FillRect(84, 36, 88, 39);
        }

        return bgra;
    }

    [Fact]
    public async Task VisionPipeline_EndToEnd_SlightBackgroundNoiseHitsPerceptualDHashCacheAndDisposeFlushesDisk()
    {
        string tempCachePath = Path.Combine(Path.GetTempPath(), $"velco_e2e_vhash_{Guid.NewGuid():N}.json");
        try
        {
            using var diskCache = new DiskCacheService(tempCachePath, TimeSpan.FromSeconds(30));
            var manager = new TranslationManager(diskCache);
            var gemini = manager.GeminiProvider;
            gemini.ApiKey = "test-offline-key";

            var settingsField = typeof(GeminiTranslationProvider).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Instance);
            var settings = (AppSettings)settingsField!.GetValue(gemini)!;
            settings.VisionPrivacyConsentAccepted = true;
            settings.DailyVisionRequestLimit = 20;

            var fakeHttp = new FakeGeminiHttpHandler();
            var httpClientField = typeof(GeminiTranslationProvider).GetField("_injectedHttpClient", BindingFlags.NonPublic | BindingFlags.Instance);
            httpClientField!.SetValue(gemini, new HttpClient(fakeHttp));

            var engine = new TranslationEngine(ocrEngine: new DummyOcrEngine(), translationManager: manager)
            {
                CurrentProfile = new GameProfile
                {
                    SourceLanguage = "en",
                    TargetLanguage = "tr",
                    LuminanceThreshold = 185,
                    VisionMode = VisionExecutionMode.ForceRetroVision,
                    VisionQuietDebounceMs = 200,
                    VisionCooldownMs = 500
                }
            };

            var received = new List<(string Original, string Translated, bool IsFromCache)>();
            var firstDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            engine.SubtitleTranslated += (orig, trans, isFromCache) =>
            {
                lock (received)
                {
                    received.Add((orig, trans, isFromCache));
                    if (received.Count == 1) firstDone.TrySetResult(true);
                    else if (received.Count == 2) secondDone.TrySetResult(true);
                }
            };

            // Start only the translation consumer loop so no real screen capture occurs
            using var workerCts = new CancellationTokenSource();
            var workerMethod = typeof(TranslationEngine).GetMethod("TranslationWorkerLoopAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var workerTask = (Task)workerMethod.Invoke(engine, new object[] { workerCts.Token })!;

            const int width = 90;
            const int height = 40;
            var region = new SubtitleRegion(0, 0, width, height);

            // Frame 1: clean dark background + subtitle blocks
            byte[] frame1 = CreateSubtitleBgraFrame(width, height, bgB: 15, bgG: 15, bgR: 15, addCornerShimmer: false);
            // Frame 2: slightly noisier background RGB + minor corner shimmer (different JPEG bytes, same/near dHash)
            byte[] frame2 = CreateSubtitleBgraFrame(width, height, bgB: 38, bgG: 26, bgR: 42, addCornerShimmer: true);

            // Sanity-check that JPEG payloads differ while perceptual dHash stays within Hamming <= 4
            Assert.NotEqual(
                ImageEncoder.ToJpegBase64(frame1, width, height, quality: 75),
                ImageEncoder.ToJpegBase64(frame2, width, height, quality: 75));

            byte[] mask1 = new byte[width * height];
            byte[] mask2 = new byte[width * height];
            LuminanceFilter.ApplyThresholdBgra32(frame1, mask1, 185, false);
            LuminanceFilter.ApplyThresholdBgra32(frame2, mask2, 185, false);
            ulong expectedHash1 = PerceptualImageHash.ComputeDHash64(mask1, width, height);
            ulong expectedHash2 = PerceptualImageHash.ComputeDHash64(mask2, width, height);
            Assert.NotEqual(0UL, expectedHash1);
            Assert.True(PerceptualImageHash.HammingDistance(expectedHash1, expectedHash2) <= 4);

            // Feed Frame 1: change at t=10_000ms, settled at t=10_250ms -> VisionQueued
            var o1a = await engine.ProcessCapturedFrameAsync(frame1, width, height, region, MsToTicks(10_000), CancellationToken.None);
            Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, o1a);

            var o1b = await engine.ProcessCapturedFrameAsync(frame1, width, height, region, MsToTicks(10_250), CancellationToken.None);
            Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, o1b);

            Assert.True(await Task.WhenAny(firstDone.Task, Task.Delay(3000)) == firstDone.Task, "Timed out waiting for first Vision translation");

            // Feed Frame 2 (with background noise + shimmer): change at t=10_900ms, settled at t=11_150ms (> 500ms cooldown) -> VisionQueued
            var o2a = await engine.ProcessCapturedFrameAsync(frame2, width, height, region, MsToTicks(10_900), CancellationToken.None);
            Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, o2a);

            var o2b = await engine.ProcessCapturedFrameAsync(frame2, width, height, region, MsToTicks(11_150), CancellationToken.None);
            Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, o2b);

            Assert.True(await Task.WhenAny(secondDone.Task, Task.Delay(3000)) == secondDone.Task, "Timed out waiting for second Vision translation");

            workerCts.Cancel();
            try { await workerTask; } catch (OperationCanceledException) { }

            Assert.Equal(2, received.Count);
            Assert.False(received[0].IsFromCache);
            Assert.Equal("Tavernaya gel #1", received[0].Translated);
            Assert.True(received[1].IsFromCache);
            Assert.Equal("Tavernaya gel #1", received[1].Translated);
            Assert.Equal(1, fakeHttp.CallCount); // Second noisy frame hit dHash cache without calling Gemini!

            // Verify TranslationEngine.Dispose() synchronously flushes the debounced disk cache
            Assert.False(File.Exists(tempCachePath));
            engine.Dispose();
            Assert.True(File.Exists(tempCachePath));
            Assert.False(File.Exists(tempCachePath + ".tmp"));

            using var reloaded = new DiskCacheService(tempCachePath, TimeSpan.FromSeconds(30));
            Assert.True(reloaded.TryGet($"img_dhash_en_tr_{expectedHash1:X16}", out var persisted));
            Assert.Equal("Tavernaya gel #1", persisted);
        }
        finally
        {
            if (File.Exists(tempCachePath)) File.Delete(tempCachePath);
            if (File.Exists(tempCachePath + ".tmp")) File.Delete(tempCachePath + ".tmp");
        }
    }
}
