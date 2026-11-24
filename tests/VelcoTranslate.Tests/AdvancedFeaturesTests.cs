using System.Diagnostics;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class AdvancedFeaturesTests
{
    [Fact]
    public void GameProfile_VisionAiEnabled_DefaultsToFalseAndCanBeToggled()
    {
        var profile = new GameProfile();
        Assert.False(profile.VisionAiEnabled);

        profile.VisionAiEnabled = true;
        Assert.True(profile.VisionAiEnabled);

        profile.VisionAiEnabled = false;
        Assert.False(profile.VisionAiEnabled);
    }

    [Fact]
    public async Task TranslationEngine_VisionAiMode_EncodesAndRoutesToTranslateImageAsync()
    {
        // Arrange: Vision AI modu açık profil ve sahte translation manager
        var profile = new GameProfile
        {
            VisionAiEnabled = true,
            SourceLanguage = "en",
            TargetLanguage = "tr"
        };

        var calls = new List<string>();
        var fakeManager = new FakeTranslationManagerForVision
        {
            TranslateImageAsyncStub = async (base64, src, tgt, ct) =>
            {
                calls.Add(base64);
                return new TranslationResult("", "Merhaba Dünya", "Fake", 0, false, true);
            }
        };

        var engine = new TranslationEngine(ocrEngine: null, translationManager: fakeManager)
        {
            CurrentProfile = profile
        };

        // Act: 1x1 lik geçerli bir BGRA karesi oluştur (siyah piksel, 4 bayt)
        byte[] bgra = new byte[] { 0, 0, 0, 255 };
        var result = await engine.SnipAndTranslateAsync(new SubtitleRegion(0, 0, 1, 1), CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.True(result.IsSuccess);
        Assert.Equal("Merhaba Dünya", result.TranslatedText);
        Assert.Single(calls);
        Assert.NotEmpty(calls[0]);
    }

    // --- Test yardımcıları (bu sınıfa özel) ---

    private sealed class FakeTranslationManagerForVision : TranslationManager
    {
        public Func<string, string, string, CancellationToken, Task<TranslationResult>>? TranslateImageAsyncStub { get; set; }

        public override Task<TranslationResult> TranslateImageAsync(string base64Image, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            if (TranslateImageAsyncStub != null)
                return TranslateImageAsyncStub(base64Image, sourceLanguage, targetLanguage, ct);
            return Task.FromResult(new TranslationResult("", "stub", "Fake", 0, false, true));
        }
    }

    private sealed class FakeOcrEngineForVision : IOcrEngine
    {
        public string NextResult { get; set; } = string.Empty;
        public int CallCount { get; private set; }

        public Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(NextResult);
        }

        public bool IsLanguageSupported(string languageTag) => true;
    }

    private static long MsToTicks(long ms) => (long)((ms / 1000.0) * Stopwatch.Frequency);

    private static byte[] CreateBlankBgraFrame(int width, int height)
    {
        byte[] bgra = new byte[width * height * 4];
        for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255; // Opaque black (luminance = 0)
        return bgra;
    }

    private static byte[] CreateActiveTextBgraFrame(int width, int height, int stripeStartRow)
    {
        byte[] bgra = CreateBlankBgraFrame(width, height);
        int rowEnd = Math.Min(height, stripeStartRow + 4);
        for (int y = Math.Max(0, stripeStartRow); y < rowEnd; y++)
        {
            for (int x = 2; x < width - 2; x++)
            {
                int idx = (y * width + x) * 4;
                bgra[idx] = 255;     // B
                bgra[idx + 1] = 255; // G
                bgra[idx + 2] = 255; // R (pure white -> active luminance mask)
                bgra[idx + 3] = 255; // A
            }
        }
        return bgra;
    }

    [Fact]
    public void GameProfile_VisionMode_SyncsWithVisionAiEnabledAndDefaults()
    {
        var profile = new GameProfile();
        Assert.Equal(VisionExecutionMode.Off, profile.VisionMode);
        Assert.False(profile.VisionAiEnabled);
        Assert.Equal(250, profile.VisionQuietDebounceMs);
        Assert.Equal(1200, profile.VisionCooldownMs);

        // Legacy toggle ON maps to SmartHybrid
        profile.VisionAiEnabled = true;
        Assert.Equal(VisionExecutionMode.SmartHybrid, profile.VisionMode);
        Assert.True(profile.VisionAiEnabled);

        // Explicit ForceRetroVision stays preserved when VisionAiEnabled is set true again
        profile.VisionMode = VisionExecutionMode.ForceRetroVision;
        Assert.True(profile.VisionAiEnabled);
        profile.VisionAiEnabled = true;
        Assert.Equal(VisionExecutionMode.ForceRetroVision, profile.VisionMode);

        // Legacy toggle OFF resets VisionMode to Off
        profile.VisionAiEnabled = false;
        Assert.Equal(VisionExecutionMode.Off, profile.VisionMode);
        Assert.False(profile.VisionAiEnabled);
    }

    [Fact]
    public async Task VisionPipeline_RapidFrameChanges_DoNotSpamVisionAndEnforceCooldown()
    {
        var fakeOcr = new FakeOcrEngineForVision { NextResult = "Should never be called in ForceRetroVision" };
        var engine = new TranslationEngine(ocrEngine: fakeOcr, translationManager: new FakeTranslationManagerForVision())
        {
            CurrentProfile = new GameProfile
            {
                VisionMode = VisionExecutionMode.ForceRetroVision,
                VisionQuietDebounceMs = 250,
                VisionCooldownMs = 1200
            }
        };

        var region = new SubtitleRegion(0, 0, 32, 32);
        long baseMs = 10_000;
        int visionDispatches = 0;

        // Simulate 10 rapid typewriter ticks spaced 50ms apart (< 250ms quiet debounce)
        for (int tick = 0; tick < 10; tick++)
        {
            var frame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: (tick * 2) % 24);
            var outcome = await engine.ProcessCapturedFrameAsync(frame, 32, 32, region, MsToTicks(baseMs + tick * 50), CancellationToken.None);
            if (outcome == TranslationEngine.FrameProcessOutcome.VisionQueued) visionDispatches++;
        }

        // Zero dispatches during rapid animation ticks, and zero local OCR calls
        Assert.Equal(0, visionDispatches);
        Assert.Equal(0, fakeOcr.CallCount);

        // Last tick was at baseMs + 450ms; hold same frame steady
        var settledFrame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: (9 * 2) % 24);

        // 200ms after last change (< 250ms quiet debounce) -> still skipped
        var beforeQuiet = await engine.ProcessCapturedFrameAsync(settledFrame, 32, 32, region, MsToTicks(baseMs + 650), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, beforeQuiet);

        // 260ms after last change (>= 250ms quiet debounce) -> dispatches ONCE
        var afterQuiet = await engine.ProcessCapturedFrameAsync(settledFrame, 32, 32, region, MsToTicks(baseMs + 710), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, afterQuiet);

        // Static frame on subsequent ticks must NOT re-dispatch
        var staticRepeat = await engine.ProcessCapturedFrameAsync(settledFrame, 32, 32, region, MsToTicks(baseMs + 2500), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, staticRepeat);

        // New subtitle appears at baseMs + 1000ms (only 290ms after last Vision dispatch at 710ms)
        var secondFrame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: 2);
        var changeTick = await engine.ProcessCapturedFrameAsync(secondFrame, 32, 32, region, MsToTicks(baseMs + 1000), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, changeTick);

        // Settled for 300ms (baseMs + 1300ms), but only 590ms since last dispatch (< 1200ms cooldown) -> blocked!
        var duringCooldown = await engine.ProcessCapturedFrameAsync(secondFrame, 32, 32, region, MsToTicks(baseMs + 1300), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, duringCooldown);

        // Once 1200ms cooldown elapses (baseMs + 1950ms -> 1240ms since 710ms) -> dispatches!
        var afterCooldown = await engine.ProcessCapturedFrameAsync(secondFrame, 32, 32, region, MsToTicks(baseMs + 1950), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, afterCooldown);
        Assert.Equal(0, fakeOcr.CallCount);
    }

    [Fact]
    public async Task SmartHybrid_UsesLocalOcrWhenClean_AndEscalatesOnlyOnGibberishOrEmptyWithActiveMask()
    {
        var fakeOcr = new FakeOcrEngineForVision { NextResult = "Follow me to the tavern." };
        var engine = new TranslationEngine(ocrEngine: fakeOcr, translationManager: new FakeTranslationManagerForVision())
        {
            CurrentProfile = new GameProfile
            {
                VisionMode = VisionExecutionMode.SmartHybrid,
                EnableTextStabilization = false,
                VisionQuietDebounceMs = 250,
                VisionCooldownMs = 1200
            }
        };

        var region = new SubtitleRegion(0, 0, 32, 32);
        long t = 10_000;

        // 1. Clean local OCR -> queues OCR job, never escalates to Vision even after quiet debounce
        var cleanFrame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: 4);
        var cleanOutcome = await engine.ProcessCapturedFrameAsync(cleanFrame, 32, 32, region, MsToTicks(t), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.OcrQueued, cleanOutcome);

        var cleanSettled = await engine.ProcessCapturedFrameAsync(cleanFrame, 32, 32, region, MsToTicks(t + 400), CancellationToken.None);
        Assert.NotEqual(TranslationEngine.FrameProcessOutcome.VisionQueued, cleanSettled);

        // 2. Gibberish local OCR -> does NOT escalate immediately; escalates once settled (>= 250ms quiet)
        fakeOcr.NextResult = "xqz #! 99k";
        var gibberishFrame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: 12);
        var gibImmediate = await engine.ProcessCapturedFrameAsync(gibberishFrame, 32, 32, region, MsToTicks(t + 500), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, gibImmediate);

        var gibSettled = await engine.ProcessCapturedFrameAsync(gibberishFrame, 32, 32, region, MsToTicks(t + 800), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, gibSettled);

        // 3. Empty local OCR with active mask -> waits for quiet debounce + cooldown (1200ms after t+800 -> t+2000+)
        fakeOcr.NextResult = "   ";
        var emptyOcrFrame = CreateActiveTextBgraFrame(32, 32, stripeStartRow: 20);
        var emptyImmediate = await engine.ProcessCapturedFrameAsync(emptyOcrFrame, 32, 32, region, MsToTicks(t + 1800), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.Skipped, emptyImmediate);

        var emptySettled = await engine.ProcessCapturedFrameAsync(emptyOcrFrame, 32, 32, region, MsToTicks(t + 2100), CancellationToken.None);
        Assert.Equal(TranslationEngine.FrameProcessOutcome.VisionQueued, emptySettled);
    }

    [Theory]
    [InlineData(VisionExecutionMode.SmartHybrid)]
    [InlineData(VisionExecutionMode.ForceRetroVision)]
    public async Task VisionPipeline_BlankFrames_NeverTriggerVision(VisionExecutionMode mode)
    {
        var fakeOcr = new FakeOcrEngineForVision { NextResult = string.Empty };
        var engine = new TranslationEngine(ocrEngine: fakeOcr, translationManager: new FakeTranslationManagerForVision())
        {
            CurrentProfile = new GameProfile
            {
                VisionMode = mode,
                VisionQuietDebounceMs = 250,
                VisionCooldownMs = 1200
            }
        };

        var region = new SubtitleRegion(0, 0, 32, 32);
        var blankFrame = CreateBlankBgraFrame(32, 32);

        // Even across initial frame and after quiet + cooldown intervals, blank frames must NEVER dispatch Vision
        var o1 = await engine.ProcessCapturedFrameAsync(blankFrame, 32, 32, region, MsToTicks(10_000), CancellationToken.None);
        var o2 = await engine.ProcessCapturedFrameAsync(blankFrame, 32, 32, region, MsToTicks(10_500), CancellationToken.None);
        var o3 = await engine.ProcessCapturedFrameAsync(blankFrame, 32, 32, region, MsToTicks(12_000), CancellationToken.None);

        Assert.NotEqual(TranslationEngine.FrameProcessOutcome.VisionQueued, o1);
        Assert.NotEqual(TranslationEngine.FrameProcessOutcome.VisionQueued, o2);
        Assert.NotEqual(TranslationEngine.FrameProcessOutcome.VisionQueued, o3);
        Assert.False(engine.CanDispatchVisionFrame(MsToTicks(12_000), hasActiveMask: false));
    }

    [Fact]
    public void GameGlossary_ProtectsAndRestoresTerms()
    {
        var glossary = new GameGlossary();
        glossary.AddOrUpdateTerm("Geralt", "Geralt");
        glossary.AddOrUpdateTerm("Witcher", "Efsunger");

        string original = "Geralt is a famous Witcher of Rivia.";
        string protectedText = glossary.ProtectTerms(original, out var replacements);

        Assert.Contains("[[VT_", protectedText);
        Assert.Equal(2, replacements.Count);

        // Simulate translation preserving placeholders
        string mockTranslated = protectedText
            .Replace("is a famous", "ünlü bir")
            .Replace("of Rivia.", "Rivyalı.");

        string restored = glossary.RestoreTerms(mockTranslated, replacements);

        Assert.Contains("Geralt", restored);
        Assert.Contains("Efsunger", restored);
        Assert.DoesNotContain("[[VT_", restored);
    }

    [Fact]
    public async Task LocalDictionary_TranslatesHighFrequencyGamingPhraseInstantaneously()
    {
        var provider = new LocalDictionaryTranslationProvider();

        var res1 = await provider.TranslateAsync("Quest Completed", "en", "tr");
        Assert.True(res1.IsSuccess);
        Assert.Equal("Görev Tamamlandı", res1.TranslatedText);

        var res2 = await provider.TranslateAsync("Follow me", "en", "tr");
        Assert.True(res2.IsSuccess);
        Assert.Equal("Beni takip et", res2.TranslatedText);
    }
}
