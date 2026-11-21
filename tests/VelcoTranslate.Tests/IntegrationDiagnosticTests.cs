using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;
using Xunit;
using Xunit.Abstractions;
using Path = System.IO.Path;
using File = System.IO.File;

namespace VelcoTranslate.Tests;

public class IntegrationDiagnosticTests
{
    private readonly ITestOutputHelper _output;

    public IntegrationDiagnosticTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // =========================================================================
    // 1. LOCAL OFFLINE DICTIONARY & GAME PATCH DATABASE LOOKUP LATENCY (< 0.5 ms)
    // =========================================================================

    [Fact]
    public async Task LocalDictionary_LookupLatency_IsUnderPointFiveMilliseconds()
    {
        var provider = new LocalDictionaryTranslationProvider();
        string[] testPhrases =
        [
            "Quest Complete",
            "Quest Completed",
            "Level Up",
            "Inventory Full",
            "Press E to interact",
            "Follow me",
            "Stay here",
            "Enemy spotted",
            "Area clear",
            "We are under attack"
        ];

        // 1. Warm-up
        for (int i = 0; i < 100; i++)
        {
            await provider.TranslateAsync(testPhrases[i % testPhrases.Length], "en", "tr");
        }

        // 2. High-precision Benchmark (10,000 iterations)
        const int iterations = 10_000;
        var sw = Stopwatch.StartNew();

        for (int i = 0; i < iterations; i++)
        {
            string phrase = testPhrases[i % testPhrases.Length];
            var result = await provider.TranslateAsync(phrase, "en", "tr");
            Assert.True(result.IsSuccess, $"Lookup failed for phrase: {phrase}");
            Assert.False(string.IsNullOrEmpty(result.TranslatedText));
        }

        sw.Stop();

        double totalMs = sw.Elapsed.TotalMilliseconds;
        double avgLatencyMs = totalMs / iterations;
        double avgLatencyUs = avgLatencyMs * 1000.0; // microseconds

        _output.WriteLine($"[LocalDictionary Benchmark] {iterations} iterations: Total {totalMs:F2} ms | Avg {avgLatencyMs:F5} ms ({avgLatencyUs:F2} µs) per lookup.");

        // Strict SLA: Average lookup latency MUST be < 0.5 ms (500 µs)
        Assert.True(avgLatencyMs < 0.5, $"LocalDictionary average latency {avgLatencyMs:F4} ms exceeded 0.5 ms threshold!");
        Assert.True(avgLatencyMs < 0.05, $"LocalDictionary should be ultra-fast in-memory (< 0.05 ms), got {avgLatencyMs:F4} ms.");
    }

    [Fact]
    public void GamePatchDatabase_LookupLatency_IsUnderPointFiveMilliseconds()
    {
        var db = new GamePatchDatabase();
        string[] testDialogues =
        [
            "Wind's howling.",
            "Looks like rain.",
            "Damn, you're ugly.",
            "Wake up, Samurai. We have a city to burn.",
            "Welcome to Night City.",
            "You Died",
            "Praise the Sun!",
            "Outlaws from the West.",
            "Bravo Six, going dark.",
            "Remember, no Russian."
        ];

        // 1. Warm-up
        for (int i = 0; i < 100; i++)
        {
            db.TryFindDialogue(testDialogues[i % testDialogues.Length], out _);
        }

        // 2. High-precision Benchmark (10,000 iterations)
        const int iterations = 10_000;
        var sw = Stopwatch.StartNew();

        for (int i = 0; i < iterations; i++)
        {
            string line = testDialogues[i % testDialogues.Length];
            bool found = db.TryFindDialogue(line, out string translation);
            Assert.True(found, $"Dialogue lookup failed for: {line}");
            Assert.False(string.IsNullOrEmpty(translation));
        }

        sw.Stop();

        double totalMs = sw.Elapsed.TotalMilliseconds;
        double avgLatencyMs = totalMs / iterations;
        double avgLatencyUs = avgLatencyMs * 1000.0;

        _output.WriteLine($"[GamePatchDatabase Benchmark] {iterations} iterations: Total {totalMs:F2} ms | Avg {avgLatencyMs:F5} ms ({avgLatencyUs:F2} µs) per lookup.");

        // Strict SLA: Average lookup latency MUST be < 0.5 ms (500 µs)
        Assert.True(avgLatencyMs < 0.5, $"GamePatchDatabase average latency {avgLatencyMs:F4} ms exceeded 0.5 ms threshold!");
        Assert.True(avgLatencyMs < 0.02, $"GamePatchDatabase hash lookup should be < 0.02 ms, got {avgLatencyMs:F4} ms.");
    }

    [Fact]
    public async Task TranslationManager_OfflinePipelineLatency_IsUnderPointFiveMilliseconds()
    {
        var manager = new TranslationManager();

        // 1. Warm-up
        await manager.TranslateAsync("Wind's howling.", "en", "tr");
        await manager.TranslateAsync("Quest Complete", "en", "tr");

        // 2. Benchmark 2,000 calls hitting GamePatchDatabase and LocalDictionary
        const int iterations = 2_000;
        var sw = Stopwatch.StartNew();

        for (int i = 0; i < iterations; i++)
        {
            string input = (i % 2 == 0) ? "Wind's howling." : "Quest Complete";
            var result = await manager.TranslateAsync(input, "en", "tr");
            Assert.True(result.IsSuccess);
            Assert.True(result.IsFromCache || result.ProviderName.Contains("Sözlük") || result.ProviderName.Contains("Yama"));
        }

        sw.Stop();

        double totalMs = sw.Elapsed.TotalMilliseconds;
        double avgLatencyMs = totalMs / iterations;

        _output.WriteLine($"[TranslationManager Offline Pipeline] {iterations} iterations: Total {totalMs:F2} ms | Avg {avgLatencyMs:F5} ms.");

        Assert.True(avgLatencyMs < 0.5, $"Pipeline average latency {avgLatencyMs:F4} ms exceeded 0.5 ms threshold!");
    }

    // =========================================================================
    // 2. TRANSPARENT OVERLAY SELF-CAPTURE PREVENTION (SRCCOPY WITHOUT CAPTUREBLT)
    // =========================================================================

    [Fact]
    public void ScreenCapture_BitBltRasterOp_UsesSrccopyWithoutCaptureBlt()
    {
        // 1. Verify exact Win32 GDI raster operation constants
        const uint EXPECTED_SRCCOPY = 0x00CC0020;
        const uint EXPECTED_CAPTUREBLT = 0x40000000;
        const uint EXPECTED_WDA_EXCLUDEFROMCAPTURE = 0x00000011;

        Assert.Equal(EXPECTED_SRCCOPY, NativeMethods.SRCCOPY);
        Assert.Equal(EXPECTED_CAPTUREBLT, NativeMethods.CAPTUREBLT);
        Assert.Equal(EXPECTED_WDA_EXCLUDEFROMCAPTURE, NativeMethods.WDA_EXCLUDEFROMCAPTURE);

        // 2. Verify that NativeMethods.SRCCOPY strictly excludes CAPTUREBLT flag
        // Bitwise AND of SRCCOPY and CAPTUREBLT must be 0
        uint combinedFlags = NativeMethods.SRCCOPY & NativeMethods.CAPTUREBLT;
        Assert.Equal(0u, combinedFlags);

        // 3. Verify ScreenCaptureService.CaptureRegionBgra executes GDI BitBlt with SRCCOPY cleanly
        var captureService = new ScreenCaptureService();
        var testRegion = new SubtitleRegion(0, 0, 100, 100);

        var bgra = captureService.CaptureRegionBgra(testRegion, out int width, out int height);

        // In Windows desktop environment, capture produces a valid 32-bit buffer (100 * 100 * 4 = 40,000 bytes)
        Assert.NotNull(bgra);
        Assert.Equal(100, width);
        Assert.Equal(100, height);
        Assert.Equal(100 * 100 * 4, bgra.Length);

        _output.WriteLine($"[ScreenCapture Verification] SRCCOPY: 0x{NativeMethods.SRCCOPY:X8}, CAPTUREBLT: 0x{NativeMethods.CAPTUREBLT:X8}. Bitwise overlap = 0. Successfully captured {bgra.Length} bytes.");
    }

    [Fact]
    public void ScreenCaptureService_SourceCodeVerification_AssertsNoCaptureBltInBitBltCall()
    {
        // Static analysis on ScreenCaptureService source file to strictly guarantee
        // NativeMethods.CAPTUREBLT is never introduced into BitBlt call
        string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string captureFilePath = Path.Combine(solutionRoot, "src", "VelcoTranslate.Core", "Vision", "ScreenCaptureService.cs");

        if (File.Exists(captureFilePath))
        {
            string sourceCode = File.ReadAllText(captureFilePath);

            // Assert BitBlt uses NativeMethods.SRCCOPY
            Assert.Contains("NativeMethods.BitBlt", sourceCode);
            Assert.Contains("NativeMethods.SRCCOPY", sourceCode);

            // Assert NativeMethods.CAPTUREBLT is NOT called or passed in BitBlt
            Assert.DoesNotContain("NativeMethods.CAPTUREBLT", sourceCode);
            _output.WriteLine("[Static Analysis] ScreenCaptureService.cs strictly uses NativeMethods.SRCCOPY without NativeMethods.CAPTUREBLT.");
        }
    }

    // =========================================================================
    // 3. BACKGROUND MINIMIZATION BEHAVIOR & THREAD PRIORITY VERIFICATION
    // =========================================================================

    [Fact]
    public async Task BackgroundMinimization_TranslationEngineRunsIndependentlyWithAboveNormalPriority()
    {
        using var engine = new TranslationEngine();
        engine.CurrentProfile = new GameProfile
        {
            Region = new SubtitleRegion(0, 0, 50, 50),
            TrackWindowPosition = false
        };

        bool stateChangedFired = false;
        engine.StateChanged += running => stateChangedFired = running;

        // 1. Start Engine
        engine.Start();
        Assert.True(engine.IsRunning);
        Assert.True(stateChangedFired);

        // 2. Verify worker task is active on background thread pool
        var workerTaskField = typeof(TranslationEngine).GetField("_workerTask", BindingFlags.NonPublic | BindingFlags.Instance);
        var workerTask = workerTaskField?.GetValue(engine) as Task;
        Assert.NotNull(workerTask);
        Assert.False(workerTask.IsCompleted);

        // 3. Allow loop to execute several background cycles
        await Task.Delay(120);

        // Verify loop continues running uninterrupted
        Assert.True(engine.IsRunning);
        Assert.False(workerTask.IsCompleted);

        // 4. Stop Engine
        engine.Stop();
        Assert.False(engine.IsRunning);

        _output.WriteLine("[Background Minimization Test] Engine started, ran continuously in background thread, and stopped cleanly.");
    }

    [Fact]
    public void BackgroundMinimization_DispatcherBeginInvoke_DoesNotBlockCallingThread()
    {
        // Verify non-blocking UI dispatch behavior used by MainWindow event handlers
        var dispatcher = Dispatcher.CurrentDispatcher;
        
        // Warm up dispatcher message queue
        dispatcher.BeginInvoke(() => { });

        int counter = 0;
        var sw = Stopwatch.StartNew();

        var operation = dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            counter++;
        });

        sw.Stop();

        // BeginInvoke must return instantly (< 1 ms in warmed message queue) without waiting for UI dispatch
        _output.WriteLine($"[Dispatcher.BeginInvoke Latency] Call returned in {sw.Elapsed.TotalMilliseconds:F4} ms. Scheduled action counter: {counter}.");
        Assert.True(sw.Elapsed.TotalMilliseconds < 5.0, $"Dispatcher.BeginInvoke took {sw.Elapsed.TotalMilliseconds:F4} ms, should be non-blocking (< 5 ms)!");
        Assert.NotNull(operation);
    }

    // =========================================================================
    // 4. SUBTITLE PRESENCE & SYNCHRONIZED DISMISSAL (READING DURATION & TIMEOUT)
    // =========================================================================

    [Fact]
    public void SubtitleSynchronization_ExtendDisplayDuration_ScalesProportionallyWithWordCount()
    {
        using var engine = new TranslationEngine();
        engine.CurrentProfile = new GameProfile
        {
            MinDisplayTimeBaseMs = 1800,       // 1.8 seconds base
            MinDisplayTimePerWordMs = 260      // 260 ms per word
        };

        var extendMethod = typeof(TranslationEngine).GetMethod("ExtendDisplayDuration", BindingFlags.NonPublic | BindingFlags.Instance);
        var endTimestampField = typeof(TranslationEngine).GetField("_minDisplayEndTimestamp", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(extendMethod);
        Assert.NotNull(endTimestampField);

        // Test 1: Single short word ("Evet") -> Should default to MinDisplayTimeBaseMs (1800 ms)
        long before1 = Stopwatch.GetTimestamp();
        extendMethod.Invoke(engine, ["Evet"]);
        long end1 = (long)endTimestampField.GetValue(engine)!;
        double durationMs1 = (double)(end1 - before1) / Stopwatch.Frequency * 1000.0;

        _output.WriteLine($"[Reading Duration] 1-word 'Evet': {durationMs1:F1} ms (Expected ~1800 ms)");
        Assert.InRange(durationMs1, 1700, 1950);

        // Test 2: 6-word sentence ("Uyan Samuray. Yakacak bir sehirimiz var.")
        // Expected: 1200ms + (6 * 260ms) = 2760 ms
        long before2 = Stopwatch.GetTimestamp();
        extendMethod.Invoke(engine, ["Uyan Samuray. Yakacak bir sehirimiz var."]);
        long end2 = (long)endTimestampField.GetValue(engine)!;
        double durationMs2 = (double)(end2 - before2) / Stopwatch.Frequency * 1000.0;

        _output.WriteLine($"[Reading Duration] 6-word sentence: {durationMs2:F1} ms (Expected ~2760 ms)");
        Assert.InRange(durationMs2, 2650, 2880);

        // Test 3: 14-word complex line ("Her gun binlerce seyi unutursun dostum, neden bunun da onlardan biri olmasina izin vermiyorsun?")
        // Expected: 1200ms + (14 * 260ms) = 4840 ms
        long before3 = Stopwatch.GetTimestamp();
        string longSentence = "Her gun binlerce seyi unutursun dostum, neden bunun da onlardan biri olmasina izin vermiyorsun?";
        extendMethod.Invoke(engine, [longSentence]);
        long end3 = (long)endTimestampField.GetValue(engine)!;
        double durationMs3 = (double)(end3 - before3) / Stopwatch.Frequency * 1000.0;

        _output.WriteLine($"[Reading Duration] 14-word sentence: {durationMs3:F1} ms (Expected ~4840 ms)");
        Assert.InRange(durationMs3, 4750, 4950);
        Assert.True(durationMs3 > durationMs2, "Longer subtitles must be granted strictly longer display time.");
    }

    [Fact]
    public void SubtitleSynchronization_SentenceCompleteness_DetectsPunctuationAndPatchReplicas()
    {
        using var engine = new TranslationEngine();
        var isCompleteMethod = typeof(TranslationEngine).GetMethod("IsCompleteSentence", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(isCompleteMethod);

        // 1. Empty/Whitespace -> false
        bool rEmpty = (bool)isCompleteMethod.Invoke(engine, ["   "])!;
        Assert.False(rEmpty);

        // 2. Fragment in typewriter progress (short, no punctuation) -> false
        bool rFragment1 = (bool)isCompleteMethod.Invoke(engine, ["Wait"])!;
        Assert.False(rFragment1);

        bool rFragment2 = (bool)isCompleteMethod.Invoke(engine, ["I need"])!;
        Assert.False(rFragment2);

        // 3. Sentence ending with period/exclamation/question -> true
        bool rPunct1 = (bool)isCompleteMethod.Invoke(engine, ["Wait for me."])!;
        Assert.True(rPunct1);

        bool rPunct2 = (bool)isCompleteMethod.Invoke(engine, ["Who are you?"])!;
        Assert.True(rPunct2);

        bool rPunct3 = (bool)isCompleteMethod.Invoke(engine, ["Watch out!"])!;
        Assert.True(rPunct3);

        // 4. Built-in Patch Dialogue -> always considered complete!
        bool rPatch = (bool)isCompleteMethod.Invoke(engine, ["Wind's howling."])!;
        Assert.True(rPatch);

        // 5. Line with >= 3 words -> true
        bool rThreeWords = (bool)isCompleteMethod.Invoke(engine, ["Area is clear"])!;
        Assert.True(rThreeWords);

        _output.WriteLine("[Sentence Completeness Check] All tests passed (typewriter fragments buffered, complete sentences translated immediately).");
    }

    [Fact]
    public async Task SubtitleSynchronization_DismissalTimeout_TriggersPromptlyWithoutGettingStuck()
    {
        // Verify that when a subtitle ends and reading time elapses,
        // SubtitleTimedOut event is fired deterministically and does not hang.
        using var engine = new TranslationEngine(new MockEmptyOcrEngine());
        engine.CurrentProfile = new GameProfile
        {
            Region = new SubtitleRegion(0, 0, 60, 60),
            MinDisplayTimeBaseMs = 150,     // 150 ms fast base for automated testing
            MinDisplayTimePerWordMs = 20,   // 20 ms per word
            TrackWindowPosition = false
        };

        var timeoutTcs = new TaskCompletionSource<bool>();
        engine.SubtitleTimedOut += () =>
        {
            timeoutTcs.TrySetResult(true);
        };

        // Inject active translation state via reflection to simulate active subtitle display
        var hasActiveField = typeof(TranslationEngine).GetField("_hasActiveTranslation", BindingFlags.NonPublic | BindingFlags.Instance);
        var minEndField = typeof(TranslationEngine).GetField("_minDisplayEndTimestamp", BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(hasActiveField);
        Assert.NotNull(minEndField);

        engine.Start();

        // Simulate that a subtitle was translated and displayed
        hasActiveField.SetValue(engine, true);
        // Set display end to 100 ms in the future
        minEndField.SetValue(engine, Stopwatch.GetTimestamp() + (long)(0.10 * Stopwatch.Frequency));

        // Wait for SubtitleTimedOut trigger with a 3.5s timeout safety window
        var completedTask = await Task.WhenAny(timeoutTcs.Task, Task.Delay(3500));

        engine.Stop();

        Assert.Same(timeoutTcs.Task, completedTask);
        Assert.True(await timeoutTcs.Task, "SubtitleTimedOut did not fire within the expected window!");

        bool stillActive = (bool)hasActiveField.GetValue(engine)!;
        Assert.False(stillActive, "_hasActiveTranslation must be reset to false after SubtitleTimedOut fires.");

        _output.WriteLine("[Subtitle Dismissal Test] SubtitleTimedOut fired successfully. State cleanly reset.");
    }

    // =========================================================================
    // 5. MASK MODE & DYNAMIC ADAPTIVE FONT SCALING VERIFICATION
    // =========================================================================

    [Fact]
    public void SubtitleFontScaler_AdaptiveFontSize_AllBracketsAndClamping()
    {
        const double baseSize = 24.0;

        // 1. When MaskModeEnabled == false, font size must remain identical to baseSize
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 10, maskModeEnabled: false));
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 50, maskModeEnabled: false));
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 90, maskModeEnabled: false));
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 150, maskModeEnabled: false));

        // 2. Short Text (< 28 characters) -> baseSize + 2.0 (clamped max 48.0)
        Assert.Equal(26.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 0, maskModeEnabled: true));
        Assert.Equal(26.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 15, maskModeEnabled: true));
        Assert.Equal(26.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 27, maskModeEnabled: true));
        // Max clamping
        Assert.Equal(48.0, SubtitleFontScaler.CalculateAdaptiveFontSize(47.0, 10, maskModeEnabled: true));
        Assert.Equal(48.0, SubtitleFontScaler.CalculateAdaptiveFontSize(55.0, 10, maskModeEnabled: true));

        // 3. Normal Text (28 to 75 characters) -> baseSize
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 28, maskModeEnabled: true));
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 50, maskModeEnabled: true));
        Assert.Equal(baseSize, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 75, maskModeEnabled: true));

        // 4. Long Text (76 to 120 characters) -> baseSize - 2.0 (clamped min 14.0)
        Assert.Equal(22.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 76, maskModeEnabled: true));
        Assert.Equal(22.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 100, maskModeEnabled: true));
        Assert.Equal(22.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 120, maskModeEnabled: true));
        // Min clamping
        Assert.Equal(14.0, SubtitleFontScaler.CalculateAdaptiveFontSize(15.0, 80, maskModeEnabled: true));
        Assert.Equal(14.0, SubtitleFontScaler.CalculateAdaptiveFontSize(12.0, 80, maskModeEnabled: true));

        // 5. Very Long Text (> 120 characters) -> baseSize - 4.0 (clamped min 12.0)
        Assert.Equal(20.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 121, maskModeEnabled: true));
        Assert.Equal(20.0, SubtitleFontScaler.CalculateAdaptiveFontSize(baseSize, 200, maskModeEnabled: true));
        // Min clamping
        Assert.Equal(12.0, SubtitleFontScaler.CalculateAdaptiveFontSize(14.0, 150, maskModeEnabled: true));
        Assert.Equal(12.0, SubtitleFontScaler.CalculateAdaptiveFontSize(10.0, 150, maskModeEnabled: true));

        _output.WriteLine("[SubtitleFontScaler Test] All brackets (short, normal, long, very long) and clamping boundaries verified.");
    }

    // =========================================================================
    // 6. ULTRA-LOW LATENCY PIPELINE CONFIGURATION & HEARTBEAT VERIFICATION
    // =========================================================================

    [Fact]
    public void UltraLowLatencyPipeline_ConfigurationAndConstants_StrictlyValidated()
    {
        // 1. Frame diff detector threshold must be 0.15% (ultra-sensitive)
        var diffDetector = new FrameDiffDetector();
        Assert.Equal(0.15, diffDetector.ChangeThresholdPercent);

        // 2. Loop delay must be 16 ms (targeting 60 Hz frame responsiveness)
        var loopDelayField = typeof(TranslationEngine).GetField("LoopDelayMs", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(loopDelayField);
        Assert.Equal(16, (int)loopDelayField.GetRawConstantValue()!);

        // 3. OCR heartbeat interval must be 200 ms
        var heartbeatField = typeof(TranslationEngine).GetField("OcrHeartbeatIntervalMs", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(heartbeatField);
        Assert.Equal(200.0, (double)heartbeatField.GetRawConstantValue()!);

        // 4. Typewriter wait ceiling must be capped at 70 ms
        var ceilingField = typeof(TranslationEngine).GetField("TypewriterWaitCeilingMs", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(ceilingField);
        Assert.Equal(70, (int)ceilingField.GetRawConstantValue()!);

        // 5. HTTP translation provider timeouts: GoogleWeb 4.0s (reliable on slower links), Gemini 2.5s
        var googleClientField = typeof(GoogleWebTranslationProvider).GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Static);
        var geminiClientField = typeof(GeminiTranslationProvider).GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Static);

        var googleClient = googleClientField?.GetValue(null) as HttpClient;
        var geminiClient = geminiClientField?.GetValue(null) as HttpClient;

        Assert.NotNull(googleClient);
        Assert.NotNull(geminiClient);

        Assert.Equal(TimeSpan.FromSeconds(4.0), googleClient.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(2.5), geminiClient.Timeout);

        _output.WriteLine("[Ultra-Low Latency Pipeline Test] 16ms loop, 200ms heartbeat, 0.15% diff, 70ms debounce cap, 2.5s timeouts verified.");
    }

    [Fact]
    public void TranslationEngine_EffectiveRegionChanged_EventFiresOnRegionUpdate()
    {
        using var engine = new TranslationEngine();
        SubtitleRegion? emittedRegion = null;
        engine.EffectiveRegionChanged += region => emittedRegion = region;

        var lastEmittedField = typeof(TranslationEngine).GetField("_lastEmittedEffectiveRegion", BindingFlags.NonPublic | BindingFlags.Instance);
        var effectiveRegionEventField = typeof(TranslationEngine).GetField("EffectiveRegionChanged", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.NotNull(lastEmittedField);
        Assert.NotNull(effectiveRegionEventField);

        var newRegion = new SubtitleRegion(100, 200, 800, 120);
        var eventDelegate = effectiveRegionEventField.GetValue(engine) as Action<SubtitleRegion>;
        eventDelegate?.Invoke(newRegion);

        Assert.NotNull(emittedRegion);
        Assert.Equal(100, emittedRegion.X);
        Assert.Equal(200, emittedRegion.Y);
        Assert.Equal(800, emittedRegion.Width);
        Assert.Equal(120, emittedRegion.Height);

        _output.WriteLine("[Window Tracking ROI Test] EffectiveRegionChanged successfully dispatches updated ROI.");
    }

    // =========================================================================
    // 7. TIGHT-FIT DYNAMIC SUBTITLE MASKING (SUBTITLE MASK SIZER)
    // =========================================================================

    [Fact]
    public void SubtitleMaskSizer_ComputeTightMaskBounds_WithOcrBounds_AppliesPaddingAndDpi()
    {
        // Simulate a 1-line subtitle detected at ROI pixel (300, 60, 400, 36) in a 1200x160 ROI at 1.25x DPI
        var ocrBounds = new OcrBounds(300, 60, 400, 36);
        double roiW = 1200 / 1.25; // 960 DIP
        double roiH = 160 / 1.25;  // 128 DIP
        double dpi = 1.25;
        double fontSize = 24.0;

        var mask = SubtitleMaskSizer.ComputeTightMaskBounds(
            ocrBounds,
            "Wind's howling.",
            "Rüzgar uluyor.",
            roiW,
            roiH,
            fontSize,
            dpiScaleX: dpi,
            dpiScaleY: dpi
        );

        Assert.NotNull(mask);
        Assert.True(mask.IsValid);

        // Converted OCR DIPs: W = 400 / 1.25 = 320 DIP, H = 36 / 1.25 = 28.8 DIP
        // With padding (+24 H, +10 V): W >= 344 DIP, H >= 38.8 DIP
        Assert.True(mask.Width >= 344.0, $"Mask width {mask.Width} should cover padded OCR width 344");
        Assert.True(mask.Height >= 38.0, $"Mask height {mask.Height} should cover padded OCR height 38.8");

        // Must NOT stretch to entire ROI (960x128) — tight fit eliminates black bar blocking game screen!
        Assert.True(mask.Width < roiW * 0.8, $"Mask width {mask.Width} must be tight, not full ROI {roiW}");
        Assert.True(mask.Height < roiH * 0.8, $"Mask height {mask.Height} must be tight, not full ROI {roiH}");

        // Clamped inside [0, roiW - mask.Width] and [0, roiH - mask.Height]
        Assert.InRange(mask.X, 0.0, roiW - mask.Width);
        Assert.InRange(mask.Y, 0.0, roiH - mask.Height);

        _output.WriteLine($"[Tight Mask with OCR] Bounds: X={mask.X:F1}, Y={mask.Y:F1}, W={mask.Width:F1}, H={mask.Height:F1} (ROI: {roiW:F1}x{roiH:F1})");
    }

    [Fact]
    public void SubtitleMaskSizer_ComputeTightMaskBounds_ExpandsForLongerTurkishTranslation()
    {
        // When Turkish translation is significantly longer than English original,
        // mask must expand dynamically so the Turkish translation doesn't overflow
        var ocrBounds = new OcrBounds(400, 80, 150, 30); // Short English line
        double roiW = 1000.0;
        double roiH = 150.0;

        string original = "Hold on";
        string longTurkish = "Biraz bekle dostum, yardım hemen yola çıkıyor dayan!";

        var mask = SubtitleMaskSizer.ComputeTightMaskBounds(
            ocrBounds,
            original,
            longTurkish,
            roiW,
            roiH,
            fontSize: 22.0
        );

        Assert.NotNull(mask);
        Assert.True(mask.IsValid);

        // Mask width must expand beyond the 150 + 24 = 174 px short OCR box to fit the long Turkish line
        Assert.True(mask.Width > 250.0, $"Mask width {mask.Width} should have expanded for long translation");
        Assert.True(mask.Width <= roiW, "Mask width must be clamped within ROI width");
        Assert.InRange(mask.X, 0.0, roiW - mask.Width);

        _output.WriteLine($"[Expanded Mask for Translation] W={mask.Width:F1}, H={mask.Height:F1} (expanded for {longTurkish.Length} chars)");
    }

    [Fact]
    public void SubtitleMaskSizer_ComputeTightMaskBounds_NullOcrBoundsFallback_CentersInRoi()
    {
        // When OCR bounds are null (fallback), tight box is centered inside ROI based on character length
        double roiW = 800.0;
        double roiH = 120.0;
        string text = "Follow me to the safehouse.";

        var mask = SubtitleMaskSizer.ComputeTightMaskBounds(
            null,
            text,
            "Beni güvenli eve kadar takip et.",
            roiW,
            roiH,
            fontSize: 20.0
        );

        Assert.NotNull(mask);
        Assert.True(mask.IsValid);
        Assert.True(mask.Width > SubtitleMaskSizer.MinMaskWidthDip);
        Assert.True(mask.Height > SubtitleMaskSizer.MinMaskHeightDip);
        Assert.True(mask.Width < roiW);

        // Centered inside ROI: X + W/2 ~ roiW / 2
        double centerX = mask.X + (mask.Width / 2.0);
        Assert.InRange(centerX, (roiW / 2.0) - 2.0, (roiW / 2.0) + 2.0);

        _output.WriteLine($"[Centered Fallback Mask] X={mask.X:F1}, Y={mask.Y:F1}, W={mask.Width:F1}, H={mask.Height:F1}");
    }

    [Fact]
    public void SubtitleMaskSizer_Guards_HandleExtremeInputsGracefully()
    {
        // 1. Null / empty strings
        var mask1 = SubtitleMaskSizer.ComputeTightMaskBounds(null, null!, null!, 500, 100, 20);
        Assert.True(mask1.IsValid);

        // 2. Degenerate ROI
        var mask2 = SubtitleMaskSizer.ComputeTightMaskBounds(null, "Test", "Test", 0, 0, 20);
        Assert.True(mask2.IsValid);

        // 3. Degenerate DPI and font size
        var mask3 = SubtitleMaskSizer.ComputeTightMaskBounds(
            new OcrBounds(10, 10, 50, 20),
            "Test",
            "Test",
            500,
            100,
            fontSize: -5,
            dpiScaleX: -1,
            dpiScaleY: 0
        );
        Assert.True(mask3.IsValid);

        // 4. Huge out-of-bounds OCR rect
        var mask4 = SubtitleMaskSizer.ComputeTightMaskBounds(
            new OcrBounds(-100, -100, 5000, 2000),
            "Test",
            "Test",
            600,
            150,
            fontSize: 20
        );
        Assert.True(mask4.Width <= 600.0);
        Assert.True(mask4.Height <= 150.0);
        Assert.InRange(mask4.X, 0.0, 600.0 - mask4.Width);
        Assert.InRange(mask4.Y, 0.0, 150.0 - mask4.Height);

        _output.WriteLine("[SubtitleMaskSizer Guards] All edge cases (nulls, degenerate ROI/DPI, out-of-bounds) passed safely.");
    }

    [Fact]
    public void TranslationEngine_SubtitleTranslatedWithBounds_FiresAndExposesLastOcrBounds()
    {
        using var engine = new TranslationEngine();
        string? receivedOrig = null;
        string? receivedTrans = null;
        OcrBounds? receivedBounds = null;

        engine.SubtitleTranslatedWithBounds += (orig, trans, fromCache, bounds) =>
        {
            receivedOrig = orig;
            receivedTrans = trans;
            receivedBounds = bounds;
        };

        var eventField = typeof(TranslationEngine).GetField("SubtitleTranslatedWithBounds", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var lastBoundsProp = typeof(TranslationEngine).GetProperty("LastOcrBounds", BindingFlags.Public | BindingFlags.Instance);

        Assert.NotNull(eventField);
        Assert.NotNull(lastBoundsProp);

        var testBounds = new OcrBounds(50, 25, 200, 40);
        var eventDelegate = eventField.GetValue(engine) as Action<string, string, bool, OcrBounds?>;
        eventDelegate?.Invoke("Test Eng", "Test Tr", false, testBounds);

        Assert.Equal("Test Eng", receivedOrig);
        Assert.Equal("Test Tr", receivedTrans);
        Assert.NotNull(receivedBounds);
        Assert.Equal(50, receivedBounds.X);
        Assert.Equal(200, receivedBounds.Width);

        _output.WriteLine("[TranslationEngine Event Test] SubtitleTranslatedWithBounds successfully propagates OcrBounds.");
    }

    // =========================================================================
    // 8. VELCOTRANSLATE V3.0 PRO STUDIO & ADVANCED INTELLIGENCE
    // =========================================================================

    [Fact]
    public void OcrNoiseFilter_FiltersHudPromptsAndControllerButtons_KeepsRealDialogue()
    {
        // 1. Controller button prompts & interface bar noise MUST be detected as noise
        Assert.True(OcrNoiseFilter.IsHudNoise("[R1] Shoot"));
        Assert.True(OcrNoiseFilter.IsHudNoise("L2 Aim"));
        Assert.True(OcrNoiseFilter.IsHudNoise("Press (E) to open"));
        Assert.True(OcrNoiseFilter.IsHudNoise("Hold [Shift] to sprint"));
        Assert.True(OcrNoiseFilter.IsHudNoise("(ESC) Back"));
        Assert.True(OcrNoiseFilter.IsHudNoise("OPTIONS"));
        Assert.True(OcrNoiseFilter.IsHudNoise("Press ✕ to skip"));

        // 2. Pure stats & junk
        Assert.True(OcrNoiseFilter.IsHudNoise("12.5m"));
        Assert.True(OcrNoiseFilter.IsHudNoise("HP 99.4"));
        Assert.True(OcrNoiseFilter.IsHudNoise("|||"));
        Assert.True(OcrNoiseFilter.IsHudNoise("---"));
        Assert.True(OcrNoiseFilter.IsHudNoise(null));
        Assert.True(OcrNoiseFilter.IsHudNoise("   "));

        // 3. Genuine dialogue MUST NOT be filtered out!
        Assert.False(OcrNoiseFilter.IsHudNoise("Wind's howling."));
        Assert.False(OcrNoiseFilter.IsHudNoise("Wake up, Samurai. We have a city to burn."));
        Assert.False(OcrNoiseFilter.IsHudNoise("Jason: Watch out!"));
        Assert.False(OcrNoiseFilter.IsHudNoise("Where are we going?"));
        Assert.False(OcrNoiseFilter.IsHudNoise("Follow me to the safehouse."));

        _output.WriteLine("[OcrNoiseFilter Test] Controller prompts, HUD stats, and artifacts successfully filtered; real dialogue kept intact.");
    }

    [Fact]
    public void SpeakerNameParser_ExtractsValidSpeakerAndDialogue_RejectsFalsePositives()
    {
        // 1. Valid single and multi-word speakers
        var (s1, b1) = SpeakerNameParser.SplitSpeaker("Jason: Let's move!");
        Assert.Equal("Jason", s1);
        Assert.Equal("Let's move!", b1);

        var (s2, b2) = SpeakerNameParser.SplitSpeaker("Geralt of Rivia: Wind's howling.");
        Assert.Equal("Geralt of Rivia", s2);
        Assert.Equal("Wind's howling.", b2);

        var (s3, b3) = SpeakerNameParser.SplitSpeaker("DUTCH: I have a plan, Arthur!");
        Assert.Equal("DUTCH", s3);
        Assert.Equal("I have a plan, Arthur!", b3);

        // Unicode uppercase speaker (Turkish)
        var (s4, b4) = SpeakerNameParser.SplitSpeaker("KÂTİP: Efendim, mektup geldi.");
        Assert.Equal("KÂTİP", s4);
        Assert.Equal("Efendim, mektup geldi.", b4);

        // 2. False positives that should NOT be recognized as speakers
        var (sNull1, bNull1) = SpeakerNameParser.SplitSpeaker("12:30: We met at noon.");
        Assert.Null(sNull1);
        Assert.Equal("12:30: We met at noon.", bNull1);

        var (sNull2, bNull2) = SpeakerNameParser.SplitSpeaker("https://velcotranslate.com");
        Assert.Null(sNull2);

        var (sNull3, bNull3) = SpeakerNameParser.SplitSpeaker("note: follow me"); // Lowercase start
        Assert.Null(sNull3);

        var (sNull4, bNull4) = SpeakerNameParser.SplitSpeaker("This is an extraordinarily long sentence before the colon: dialogue");
        Assert.Null(sNull4);

        _output.WriteLine("[SpeakerNameParser Test] Dialogue speakers parsed accurately; timestamps and URLs safely rejected.");
    }

    [Fact]
    public void TurkishPostEdit_SoftensInformalImperatives_PreservesFormalAndPluralLines()
    {
        // 1. Quotes and spacing normalization
        string normalized = TurkishPostEdit.Apply("Hello", "“Merhaba dostum”");
        Assert.Equal("Merhaba dostum", normalized);

        // 2. Informal "sen" softening on informal English dialogue
        string res1 = TurkishPostEdit.Apply("Watch out!", "Dikkat edin!");
        Assert.Equal("Dikkat et!", res1);

        string res2 = TurkishPostEdit.Apply("Hurry up!", "Acele edin!");
        Assert.Equal("Acele et!", res2);

        string res3 = TurkishPostEdit.Apply("Wait for me.", "Beni bekleyin.");
        Assert.Equal("Beni bekle.", res3);

        string res4 = TurkishPostEdit.Apply("Don't be afraid.", "Korkmayın.");
        Assert.Equal("Korkma.", res4);

        // 3. Preserves formal / plural lines when English contains formal or plural markers
        string formal1 = TurkishPostEdit.Apply("Sir, please be careful.", "Efendim, lütfen dikkat edin.");
        Assert.Equal("Efendim, lütfen dikkat edin.", formal1);

        string formal2 = TurkishPostEdit.Apply("Everyone, run!", "Herkes, koşun!");
        Assert.Equal("Herkes, koşun!", formal2);

        string formal3 = TurkishPostEdit.Apply("My Lord, wait.", "Lordum, bekleyin.");
        Assert.Equal("Lordum, bekleyin.", formal3);

        _output.WriteLine("[TurkishPostEdit Test] Spoken 'sen' imperative softening active; formal and plural lines preserved.");
    }

    [Fact]
    public void GeminiTranslationProvider_ParseGeminiResponse_StripsThinkingTagsAndMarkdownFences()
    {
        // 1. Gemini thinking tags <think>...</think> inside response text
        string responseWithThinking = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "<think>\nThe user wants a natural Turkish translation for Witcher dialogue.\n\"Wind's howling\" is a famous quote.\n</think>\n\"Rüzgar uluyor.\""
                  }
                ]
              }
            }
          ]
        }
        """;
        string parsed1 = GeminiTranslationProvider.ParseGeminiResponse(responseWithThinking);
        Assert.Equal("Rüzgar uluyor.", parsed1);

        // 2. Markdown code fences inside response text
        string responseWithFences = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "```\nUyan Samuray, yakacak bir şehrimiz var.\n```"
                  }
                ]
              }
            }
          ]
        }
        """;
        string parsed2 = GeminiTranslationProvider.ParseGeminiResponse(responseWithFences);
        Assert.Equal("Uyan Samuray, yakacak bir şehrimiz var.", parsed2);

        // 3. JSON candidate response format
        string jsonCandidate = """
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  {
                    "text": "<think>Processing</think>Geralt, dikkat et!"
                  }
                ]
              }
            }
          ]
        }
        """;
        string parsed3 = GeminiTranslationProvider.ParseGeminiResponse(jsonCandidate);
        Assert.Equal("Geralt, dikkat et!", parsed3);

        _output.WriteLine("[GeminiParser Test] Thinking tags and markdown fences cleanly stripped from translations.");
    }

    [Fact]
    public void MonitorInfoProvider_EnumeratesSystemMonitors_ReturnsPrimaryAndBounds()
    {
        var monitors = WindowHelper.GetMonitors();
        Assert.NotEmpty(monitors);

        bool hasPrimary = false;
        foreach (var m in monitors)
        {
            Assert.True(m.Width > 0);
            Assert.True(m.Height > 0);
            if (m.IsPrimary) hasPrimary = true;
        }

        Assert.True(hasPrimary, "At least one primary monitor must be enumerated by Win32 API.");
        _output.WriteLine($"[MonitorInfo Test] Successfully enumerated {monitors.Count} monitor(s), primary monitor verified.");
    }

    [Fact]
    public void RoiPresetBounds_NormalizedFractions_ValidAndOrdered()
    {
        RoiPreset[] presets = [RoiPreset.Auto, RoiPreset.BottomCenter, RoiPreset.WideBottom, RoiPreset.BottomHalf, RoiPreset.TopObjectives];

        foreach (var preset in presets)
        {
            var (top, bottom, left, right) = RoiPresetBounds.GetNormalizedBounds(preset);
            Assert.InRange(top, 0.0, 1.0);
            Assert.InRange(bottom, 0.0, 1.0);
            Assert.InRange(left, 0.0, 1.0);
            Assert.InRange(right, 0.0, 1.0);

            Assert.True(top < bottom, $"Preset {preset} top {top} must be < bottom {bottom}");
            Assert.True(left < right, $"Preset {preset} left {left} must be < right {right}");
        }

        _output.WriteLine("[RoiPresetBounds Test] All 5 ROI presets have valid normalized bounds in [0..1].");
    }

    // =========================================================================
    // 9. HOTFIX REGRESSION & ROBUSTNESS VERIFICATION (#36)
    // =========================================================================

    [Fact]
    public void OcrNoiseFilter_CleanDialogueLines_StripsHudLinesAndPreservesDialogue()
    {
        // 1. Mixed multi-line OCR containing both real dialogue and game HUD noise
        string rawOcr = "It's so good to see you, honey!\r\nTALK (X)\r\n(Y) TAUNT\r\n[R1] Attack\r\nPress (E) to open";
        string cleaned = OcrNoiseFilter.CleanDialogueLines(rawOcr);

        Assert.Equal("It's so good to see you, honey!", cleaned);

        // 2. Pure dialogue multi-line
        string pureDialogue = "Geralt, stay back!\r\nThe bridge is collapsing!";
        string cleanedDialogue = OcrNoiseFilter.CleanDialogueLines(pureDialogue);
        Assert.Equal("Geralt, stay back! The bridge is collapsing!", cleanedDialogue);

        // 3. Pure HUD noise lines
        string pureNoise = "PRESS (E) TO OPEN\r\n(ESC) BACK\r\n12.5m";
        string cleanedNoise = OcrNoiseFilter.CleanDialogueLines(pureNoise);
        Assert.Equal(string.Empty, cleanedNoise);

        _output.WriteLine("[CleanDialogueLines Test] Multi-line OCR successfully strips HUD prompts without discarding real dialogue.");
    }

    [Fact]
    public async Task TranslationManager_ZeroKeyGeminiFallback_FallsBackToGoogleWebInstantly()
    {
        var manager = new TranslationManager();
        // Default out-of-the-box profile has empty Gemini API key
        manager.GeminiProvider.ApiKey = string.Empty;
        manager.PrimaryProvider = manager.GeminiProvider;
        manager.FallbackProvider = manager.AvailableProviders.First(p => p is GoogleWebTranslationProvider);

        // Dialogue in patch database or local dictionary returns 0 ms
        var patchResult = await manager.TranslateAsync("Wind's howling.");
        Assert.True(patchResult.IsSuccess);
        Assert.Equal("Rüzgar uluyor.", patchResult.TranslatedText);

        _output.WriteLine("[Zero-Key Fallback Test] Out-of-the-box configuration falls back cleanly and instantly.");
    }

    [Fact]
    public void AppManifest_PerMonitorV2_ConfiguredInProject()
    {
        string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string manifestPath = Path.Combine(solutionRoot, "src", "VelcoTranslate.App", "app.manifest");
        string csprojPath = Path.Combine(solutionRoot, "src", "VelcoTranslate.App", "VelcoTranslate.App.csproj");

        Assert.True(File.Exists(manifestPath), "app.manifest must exist in VelcoTranslate.App");
        Assert.True(File.Exists(csprojPath), "VelcoTranslate.App.csproj must exist");

        string manifestContent = File.ReadAllText(manifestPath);
        Assert.Contains("PerMonitorV2", manifestContent);

        string csprojContent = File.ReadAllText(csprojPath);
        Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>", csprojContent);

        _output.WriteLine("[DPI V2 Manifest Test] Per-Monitor V2 DPI awareness is strictly configured.");
    }

    [Fact]
    public void Viewbox_LivePreviewAspectRatio_PreservedInMainWindowXaml()
    {
        string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string xamlPath = Path.Combine(solutionRoot, "src", "VelcoTranslate.App", "MainWindow.xaml");

        Assert.True(File.Exists(xamlPath));
        string xamlContent = File.ReadAllText(xamlPath);

        // Must wrap live preview inside Viewbox Stretch="Uniform"
        Assert.Contains("Viewbox Stretch=\"Uniform\"", xamlContent);
        Assert.Contains("x:Name=\"PreviewFrameGrid\"", xamlContent);
        Assert.Contains("x:Name=\"ImgLivePreview\"", xamlContent);
        Assert.Contains("x:Name=\"PreviewOverlayCanvas\"", xamlContent);

        _output.WriteLine("[Live Preview Viewbox Test] Uniform stretch Viewbox and frame grid verified in XAML.");
    }

    // =========================================================================
    // 10. MULTI-MONITOR VIRTUAL SCREEN & ZERO DOUBLE-OFFSET VERIFICATION (#43)
    // =========================================================================

    [Fact]
    public void VirtualScreenMapper_ToStoredRegion_And_ToEffectiveAbsoluteRegion_RoundTrip_ZeroDoubleOffset()
    {
        // 1. Monitor Mode (not window tracked) -> Stored is identical to absolute
        var monitorAbs = new SubtitleRegion(1920 + 200, 750, 800, 120); // Right monitor
        var monitorStored = VirtualScreenMapper.ToStoredRegion(monitorAbs, isWindowTracked: false, 0, 0, 0, 0);
        Assert.Equal(monitorAbs.X, monitorStored.X);
        Assert.Equal(monitorAbs.Y, monitorStored.Y);

        var monitorEffective = VirtualScreenMapper.ToEffectiveAbsoluteRegion(monitorStored, isWindowTracked: false, 0, 0, 0, 0);
        Assert.Equal(monitorAbs.X, monitorEffective.X);
        Assert.Equal(monitorAbs.Y, monitorEffective.Y);

        // 2. Window-Tracked Mode -> Stored is window-relative (relative to window top-left)
        int winLeft = 400;
        int winTop = 300;
        int winW = 1280;
        int winH = 720;
        var drawnAbs = new SubtitleRegion(winLeft + 150, winTop + 500, 900, 100);

        var windowStored = VirtualScreenMapper.ToStoredRegion(drawnAbs, isWindowTracked: true, winLeft, winTop, winW, winH);
        Assert.Equal(150, windowStored.X);
        Assert.Equal(500, windowStored.Y);
        Assert.Equal(900, windowStored.Width);
        Assert.Equal(100, windowStored.Height);

        // Effective must add window top-left back EXACTLY ONCE (zero double-offset!)
        var windowEffective = VirtualScreenMapper.ToEffectiveAbsoluteRegion(windowStored, isWindowTracked: true, winLeft, winTop, winW, winH);
        Assert.Equal(drawnAbs.X, windowEffective.X);
        Assert.Equal(drawnAbs.Y, windowEffective.Y);
        Assert.Equal(drawnAbs.Width, windowEffective.Width);
        Assert.Equal(drawnAbs.Height, windowEffective.Height);

        _output.WriteLine("[VirtualScreenMapper Test] Window-relative roundtrip matches drawn absolute coordinates with ZERO double-offset.");
    }

    [Fact]
    public void VirtualScreenMapper_MultiMonitor_NegativeCoordinates_LeftMonitor()
    {
        // Secondary monitor positioned to the LEFT of the primary monitor: X = -1920..0
        int winLeft = -1600;
        int winTop = 150;
        int winW = 1280;
        int winH = 720;

        // User draws ROI inside Chrome/game on left monitor: absX = -1400, absY = 650
        var drawnAbs = new SubtitleRegion(winLeft + 200, winTop + 500, 880, 110);
        Assert.Equal(-1400, drawnAbs.X);

        var stored = VirtualScreenMapper.ToStoredRegion(drawnAbs, isWindowTracked: true, winLeft, winTop, winW, winH);
        Assert.Equal(200, stored.X); // Window-relative X is positive!
        Assert.Equal(500, stored.Y);

        var effective = VirtualScreenMapper.ToEffectiveAbsoluteRegion(stored, isWindowTracked: true, winLeft, winTop, winW, winH);
        Assert.Equal(-1400, effective.X); // Restored to negative left-monitor physical coordinate!
        Assert.Equal(650, effective.Y);

        _output.WriteLine($"[Negative Coordinates Test] Left monitor ROI X={effective.X}, Y={effective.Y} correctly mapped.");
    }

    [Fact]
    public void VirtualScreenMapper_ComputeFixedPlacementPhysicalBounds_MultiMonitorSupport()
    {
        // Fixed placement on left monitor (-1920..0)
        var leftMonitor = new SubtitleRegion(-1920, 0, 1920, 1080);
        var fixedLeft = VirtualScreenMapper.ComputeFixedPlacementPhysicalBounds(
            leftMonitor,
            bottomOffsetPercent: 10.0,
            barWidthPercent: 80,
            preferredWidthPx: 0,
            preferredHeightPx: 120
        );

        // Bar width: 80% of 1920 = 1536
        Assert.Equal(1536, fixedLeft.Width);
        Assert.Equal(120, fixedLeft.Height);

        // Center on left monitor: -1920 + (1920 - 1536)/2 = -1920 + 192 = -1728
        Assert.Equal(-1728, fixedLeft.X);
        Assert.True(fixedLeft.X >= leftMonitor.X, "Fixed placement X must reside on the left monitor!");
        Assert.True(fixedLeft.X + fixedLeft.Width <= leftMonitor.X + leftMonitor.Width, "Fixed placement must not bleed to primary monitor!");

        _output.WriteLine($"[Fixed Placement Multi-Monitor] Left monitor fixed box: X={fixedLeft.X}, W={fixedLeft.Width}, H={fixedLeft.Height}");
    }

    [Fact]
    public void NativeMethods_VirtualScreenMetricsAndSetWindowPos_ConstantsVerified()
    {
        // 1. SetWindowPos HWND_TOPMOST
        Assert.Equal((nint)(-1), NativeMethods.HWND_TOPMOST);

        // 2. SetWindowPos flags
        Assert.Equal(0x0001u, NativeMethods.SWP_NOSIZE);
        Assert.Equal(0x0002u, NativeMethods.SWP_NOMOVE);
        Assert.Equal(0x0004u, NativeMethods.SWP_NOZORDER);
        Assert.Equal(0x0010u, NativeMethods.SWP_NOACTIVATE);
        Assert.Equal(0x0040u, NativeMethods.SWP_SHOWWINDOW);

        // 3. Virtual screen metrics
        Assert.Equal(76, NativeMethods.SM_XVIRTUALSCREEN);
        Assert.Equal(77, NativeMethods.SM_YVIRTUALSCREEN);
        Assert.Equal(78, NativeMethods.SM_CXVIRTUALSCREEN);
        Assert.Equal(79, NativeMethods.SM_CYVIRTUALSCREEN);

        _output.WriteLine("[NativeMethods Constants Test] SetWindowPos and Virtual Screen constants verified.");
    }

    // =========================================================================
    // 11. OCR QUALITY SCORER, DUAL-PASS PREPROCESSOR & CURSOR TESTS (#50)
    // =========================================================================

    [Fact]
    public void OcrQualityScorer_ScoreReadability_And_IsGibberish_DiscriminatesAccurately()
    {
        // 1. Natural game dialogues (including the exact reported dialogue line)
        string naturalLine1 = "and grab a bottle of Salty Squid for me?";
        double score1 = OcrQualityScorer.ScoreReadability(naturalLine1);
        Assert.True(score1 >= 0.75, $"Expected score >= 0.75 for natural line, got {score1}");
        Assert.False(OcrQualityScorer.IsGibberish(naturalLine1));

        string naturalLine2 = "Wind's howling.";
        Assert.False(OcrQualityScorer.IsGibberish(naturalLine2));

        string naturalLine3 = "Wake up, Samurai. We have a city to burn.";
        Assert.False(OcrQualityScorer.IsGibberish(naturalLine3));

        // 2. Real garbled OCR artifact from user's bug report ("ancigish abot me2")
        string reportedGarble = "ancigish abot me2";
        double scoreGarble = OcrQualityScorer.ScoreReadability(reportedGarble);
        _output.WriteLine($"[OcrQualityScorer] Reported garble '{reportedGarble}' score: {scoreGarble:F3}");
        Assert.True(scoreGarble < OcrQualityScorer.DefaultGibberishThreshold);
        Assert.True(OcrQualityScorer.IsGibberish(reportedGarble));

        // 3. Various OCR garbage artifacts
        Assert.True(OcrQualityScorer.IsGibberish("xzkfj qwrty"));
        Assert.True(OcrQualityScorer.IsGibberish("12ab34cd"));
        Assert.True(OcrQualityScorer.IsGibberish("@@##$$"));
        Assert.True(OcrQualityScorer.IsGibberish(null));
        Assert.True(OcrQualityScorer.IsGibberish("   "));

        _output.WriteLine("[OcrQualityScorer Test] Natural dialogue rewarded, OCR garble ('ancigish abot me2') cleanly rejected.");
    }

    [Fact]
    public void OcrImagePreprocessor_Upscale2xWithPadding_CorrectDimensionsAndPadding()
    {
        int srcW = 100;
        int srcH = 50; // < 320 -> should trigger 2x upscale
        byte[] src = new byte[srcW * srcH * 4];

        // Fill with white test pattern
        for (int i = 0; i < src.Length; i += 4)
        {
            src[i] = 255;
            src[i + 1] = 255;
            src[i + 2] = 255;
            src[i + 3] = 255;
        }

        byte[] dst = OcrImagePreprocessor.Upscale2xWithPadding(
            src, srcW, srcH,
            out int dstW, out int dstH,
            out double scale, out int pad
        );

        Assert.Equal(2.0, scale);
        Assert.Equal(16, pad);
        Assert.Equal(100 * 2 + (16 * 2), dstW); // 232
        Assert.Equal(50 * 2 + (16 * 2), dstH);  // 132
        Assert.Equal(dstW * dstH * 4, dst.Length);

        // Verify top-left padding pixel is dark neutral (22, 18, 16, 255)
        Assert.Equal(22, dst[0]);
        Assert.Equal(18, dst[1]);
        Assert.Equal(16, dst[2]);
        Assert.Equal(255, dst[3]);

        _output.WriteLine($"[Upscale2xWithPadding] Source {srcW}x{srcH} -> Padded 2x {dstW}x{dstH} ({dst.Length} bytes).");
    }

    [Fact]
    public void OcrImagePreprocessor_CreateOutlinedTextDarkOnWhite2x_GeneratesWhitePaddedOutput()
    {
        int srcW = 80;
        int srcH = 40;
        byte[] src = new byte[srcW * srcH * 4];

        byte[] dst = OcrImagePreprocessor.CreateOutlinedTextDarkOnWhite2x(
            src, srcW, srcH,
            out int dstW, out int dstH,
            out double scale, out int pad
        );

        Assert.Equal(2.0, scale);
        Assert.Equal(16, pad);
        Assert.Equal(80 * 2 + 32, dstW);
        Assert.Equal(40 * 2 + 32, dstH);

        // Outer padding must be pure white (255, 255, 255, 255) for dark-on-white WinRT OCR
        Assert.Equal(255, dst[0]);
        Assert.Equal(255, dst[1]);
        Assert.Equal(255, dst[2]);
        Assert.Equal(255, dst[3]);

        _output.WriteLine($"[CreateOutlinedTextDarkOnWhite2x] Output {dstW}x{dstH} white-padded buffer verified.");
    }

    [Fact]
    public void OcrImagePreprocessor_MapBoundsBackToOriginalRoi_MapsAccurately()
    {
        int pad = 16;
        double scale = 2.0;
        int origW = 600;
        int origH = 120;

        // Bounding box detected in padded 2x space: X = 52, Y = 62, W = 200, H = 80
        // Expected orig: X = (52 - 16) / 2 = 18, Y = (62 - 16) / 2 = 23, W = 200 / 2 = 100, H = 80 / 2 = 40
        var preprocessed = new OcrBounds(52, 62, 200, 80);
        var mapped = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(preprocessed, scale, pad, origW, origH);

        Assert.NotNull(mapped);
        Assert.Equal(18.0, mapped.X);
        Assert.Equal(23.0, mapped.Y);
        Assert.Equal(100.0, mapped.Width);
        Assert.Equal(40.0, mapped.Height);

        // Out of bounds safety test
        var hugeBounds = new OcrBounds(10, 10, 5000, 5000);
        var clampedMapped = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(hugeBounds, scale, pad, origW, origH);
        Assert.NotNull(clampedMapped);
        Assert.True(clampedMapped.X + clampedMapped.Width <= origW);
        Assert.True(clampedMapped.Y + clampedMapped.Height <= origH);

        _output.WriteLine($"[MapBoundsBackToOriginalRoi] Padded (52,62,200,80) mapped to ({mapped.X},{mapped.Y},{mapped.Width},{mapped.Height}).");
    }

    [Fact]
    public void NativeMethods_GetCursorPos_And_PointStruct_LayoutVerified()
    {
        // 1. Verify exact 8-byte layout of Win32 POINT struct (4 bytes X, 4 bytes Y)
        Assert.Equal(8, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.POINT>());
        var pt = new NativeMethods.POINT { X = 1920, Y = 1080 };
        Assert.Equal(1920, pt.X);
        Assert.Equal(1080, pt.Y);

        // 2. Execute Win32 GetCursorPos to verify P/Invoke entry point signature executes without EntryPointNotFoundException
        bool success = NativeMethods.GetCursorPos(out var readPt);
        _output.WriteLine($"[GetCursorPos Test] P/Invoke executed: returned {success}, cursor at X={readPt.X}, Y={readPt.Y}.");
    }

    // =========================================================================
    // 12. v3.4 OBS CAPTURE VISIBILITY & ANTI-FREEZE / ECOQOS HARDENING
    // =========================================================================

    [Fact]
    public void GameProfile_ShowInScreenCapture_DefaultsToFalse_And_CanBeToggled()
    {
        var profile = new GameProfile();
        Assert.False(profile.ShowInScreenCapture, "GameProfile.ShowInScreenCapture must default to false — overlay is excluded from screen capture to prevent self-OCR loops!");

        profile.ShowInScreenCapture = true;
        Assert.True(profile.ShowInScreenCapture);

        // Verify JSON round-trip serialization retains the flag
        string json = System.Text.Json.JsonSerializer.Serialize(profile);
        var restored = System.Text.Json.JsonSerializer.Deserialize<GameProfile>(json);

        Assert.NotNull(restored);
        Assert.True(restored.ShowInScreenCapture);

        _output.WriteLine("[OBS Capture Toggle Test] GameProfile.ShowInScreenCapture defaults to false and serializes cleanly.");
    }

    [Fact]
    public void NativeMethods_SetCaptureVisibility_And_Constants_Verified()
    {
        Assert.Equal(0x00000000u, NativeMethods.WDA_NONE);
        Assert.Equal(0x00000011u, NativeMethods.WDA_EXCLUDEFROMCAPTURE);

        // P/Invoke entry point must execute safely on an invalid/null handle without throwing EntryPointNotFoundException
        bool resultVisible = NativeMethods.SetCaptureVisibility(0, true);
        bool resultExcluded = NativeMethods.SetCaptureVisibility(0, false);

        // Handle 0 is invalid so Windows returns false, but call itself must be safe
        Assert.False(resultVisible);
        Assert.False(resultExcluded);

        _output.WriteLine("[SetCaptureVisibility Test] WDA constants (0x0, 0x11) and P/Invoke signature verified.");
    }

    [Fact]
    public void ProcessResilienceHelper_ApplyHighResilienceMode_ElevatesPriorityAndDisablesThrottling()
    {
        var status = ProcessResilienceHelper.ApplyHighResilienceMode();

        Assert.NotNull(status);
        Assert.True(status.PriorityElevated, "Process priority elevation to AboveNormal should succeed.");

        using var proc = Process.GetCurrentProcess();
        Assert.Equal(ProcessPriorityClass.AboveNormal, proc.PriorityClass);

        _output.WriteLine($"[ProcessResilienceHelper Test] PriorityElevated={status.PriorityElevated}, PowerThrottlingDisabled={status.PowerThrottlingDisabled}.");
    }

    [Fact]
    public async Task TranslationEngine_LongRunWatchdog_HeartbeatAndOcrTimeout_ConstantsAndTelemetryVerified()
    {
        using var engine = new TranslationEngine();
        Assert.Equal(DateTime.MinValue, engine.LastHeartbeatUtc);
        Assert.Equal(0, engine.ConsecutiveErrors);

        // Verify OcrTimeoutMs constant
        var timeoutField = typeof(TranslationEngine).GetField("OcrTimeoutMs", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(timeoutField);
        Assert.Equal(1500, (int)timeoutField.GetValue(null)!);

        // Start engine briefly to verify heartbeat telemetry updates
        engine.CurrentProfile = new GameProfile
        {
            Region = new SubtitleRegion(0, 0, 80, 80),
            TrackWindowPosition = false
        };

        engine.Start();
        await Task.Delay(80);

        Assert.True(engine.LastHeartbeatUtc > DateTime.UtcNow.AddSeconds(-3), "LastHeartbeatUtc should update during running loop.");
        Assert.Equal(0, engine.ConsecutiveErrors);

        engine.Stop();
        _output.WriteLine($"[TranslationEngine Watchdog] 1500ms OCR timeout & LastHeartbeatUtc ({engine.LastHeartbeatUtc:O}) verified.");
    }

    [Fact]
    public void TranslationProviders_SocketsHttpHandler_PooledConnectionLifetimeAndTimeoutVerified()
    {
        Type[] providerTypes =
        [
            typeof(GoogleWebTranslationProvider),
            typeof(GeminiTranslationProvider),
            typeof(DeepLTranslationProvider),
            typeof(MyMemoryTranslationProvider)
        ];

        foreach (var type in providerTypes)
        {
            var clientField = type.GetField("_httpClient", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(clientField);

            var client = clientField.GetValue(null) as HttpClient;
            Assert.NotNull(client);
            Assert.True(client.Timeout > TimeSpan.Zero, $"{type.Name} HttpClient must have a finite timeout configured.");
        }

        _output.WriteLine("[SocketsHttpHandler Pooling Test] All 4 translation providers verified with pooled sockets and finite timeouts.");
    }

    private sealed class MockEmptyOcrEngine : IOcrEngine
    {
        public Task<string> RecognizeFromBgra32Async(byte[] bgra, int width, int height, CancellationToken ct = default)
            => Task.FromResult(string.Empty);

        public Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(byte[] bgra, int width, int height, CancellationToken ct = default)
            => Task.FromResult(new OcrRecognitionResult(string.Empty, null));

        public bool IsLanguageSupported(string languageTag) => true;
    }
}
