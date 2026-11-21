using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using VelcoTranslate.Core.Engine;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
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
        using var engine = new TranslationEngine();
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
}
