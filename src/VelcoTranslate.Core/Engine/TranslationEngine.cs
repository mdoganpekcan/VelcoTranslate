using System.Diagnostics;
using VelcoTranslate.Core.Audio;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;

namespace VelcoTranslate.Core.Engine;

public class TranslationEngine : IDisposable
{
    private readonly ScreenCaptureService _captureService = new();
    private readonly FrameDiffDetector _diffDetector = new();
    private readonly TextStabilityDebouncer _debouncer = new();
    private readonly IOcrEngine _ocrEngine;
    private readonly TranslationManager _translationManager;
    private readonly TextToSpeechService _ttsService = new();

    private byte[] _maskBuffer = Array.Empty<byte>();
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private bool _isRunning;

    // Subtitle Presence & Intelligent Synchronized Disappearance
    private bool _hasActiveTranslation;
    private long _minDisplayEndTimestamp;
    private long _lastScreenPresenceTimestamp;
    private readonly object _lock = new();

    public nint TargetWindowHwnd { get; set; } = 0;
    public GameProfile CurrentProfile { get; set; } = new();

    public TranslationManager TranslationManager => _translationManager;
    public TextToSpeechService TtsService => _ttsService;

    public event Action<string, string, bool>? SubtitleTranslated; // (original, translated, isFromCache)
    public event Action<long, long, bool>? LatencyUpdated; // (ocrMs, translateMs, isFromCache)
    public event Action<bool>? StateChanged;
    public event Action? SubtitleTimedOut; // Synchronized disappear trigger

    public bool IsRunning => _isRunning;

    public TranslationEngine(IOcrEngine? ocrEngine = null, TranslationManager? translationManager = null)
    {
        _ocrEngine = ocrEngine ?? new WinRtOcrEngine();
        _translationManager = translationManager ?? new TranslationManager();
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_isRunning) return;

            _isRunning = true;
            _cts = new CancellationTokenSource();
            _debouncer.DebounceMs = CurrentProfile.StabilityDebounceMs;
            _ttsService.IsEnabled = CurrentProfile.TtsEnabled;
            _ttsService.Volume = CurrentProfile.TtsVolume;

            // Sync API keys to translation manager
            _translationManager.GeminiProvider.ApiKey = CurrentProfile.GeminiApiKey;
            _translationManager.GeminiProvider.ModelName = CurrentProfile.GeminiModel;
            _translationManager.DeepLProvider.ApiKey = CurrentProfile.DeepLApiKey;

            // Sync Glossary
            _translationManager.Glossary.Clear();
            foreach (var kvp in CurrentProfile.GlossaryTerms)
            {
                _translationManager.Glossary.AddOrUpdateTerm(kvp.Key, kvp.Value);
            }

            _diffDetector.Reset();
            _debouncer.Reset();
            _hasActiveTranslation = false;
            _minDisplayEndTimestamp = 0;
            _lastScreenPresenceTimestamp = 0;

            _workerTask = Task.Run(() => ProcessingLoopAsync(_cts.Token));
            StateChanged?.Invoke(true);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning) return;

            _isRunning = false;
            _cts?.Cancel();
            try
            {
                _workerTask?.Wait(500);
            }
            catch
            {
                // Task cancelled
            }

            _cts?.Dispose();
            _cts = null;
            _workerTask = null;
            _ttsService.Stop();
            StateChanged?.Invoke(false);
        }
    }

    public void Toggle()
    {
        if (_isRunning) Stop();
        else Start();
    }

    private async Task ProcessingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SubtitleRegion effectiveRegion = CurrentProfile.Region;

                // Window tracking: If a target game window is selected, translate ROI relative to window coordinates
                if (TargetWindowHwnd != 0 && CurrentProfile.TrackWindowPosition)
                {
                    var rect = WindowHelper.GetActualWindowRect(TargetWindowHwnd);
                    if (rect.Width > 100 && rect.Height > 100)
                    {
                        effectiveRegion = new SubtitleRegion(
                            rect.Left + CurrentProfile.Region.X,
                            rect.Top + CurrentProfile.Region.Y,
                            CurrentProfile.Region.Width,
                            CurrentProfile.Region.Height,
                            CurrentProfile.Region.ScaleFactor
                        );
                    }
                }

                if (!effectiveRegion.IsValid)
                {
                    await Task.Delay(250, ct);
                    continue;
                }

                // 1. Capture screen region (~2-3 ms)
                var bgra = _captureService.CaptureRegionBgra(effectiveRegion, out int width, out int height);
                if (bgra == null || width <= 0 || height <= 0)
                {
                    await Task.Delay(100, ct);
                    continue;
                }

                // 2. Prepare mask buffer & apply luminance threshold (~1 ms)
                int pixelCount = width * height;
                if (_maskBuffer.Length != pixelCount)
                {
                    _maskBuffer = new byte[pixelCount];
                }

                LuminanceFilter.ApplyThresholdBgra32(
                    bgra,
                    _maskBuffer,
                    CurrentProfile.LuminanceThreshold,
                    CurrentProfile.DetectYellowSubtitles
                );

                // Count active subtitle pixels on screen
                int activePixels = 0;
                for (int i = 0; i < pixelCount; i++)
                {
                    if (_maskBuffer[i] > 0) activePixels++;
                }

                // Subtitle is present if at least 0.25% of ROI pixels are subtitle color
                bool isSubtitlePresentOnScreen = activePixels >= (pixelCount * 0.0025);
                long now = Stopwatch.GetTimestamp();

                if (isSubtitlePresentOnScreen)
                {
                    _lastScreenPresenceTimestamp = now;
                }
                else
                {
                    // Subtitle is NO LONGER on screen in the game!
                    // Check if we should synchronize dismissal
                    if (_hasActiveTranslation)
                    {
                        // Check if minimum reading duration based on word count has elapsed
                        if (now >= _minDisplayEndTimestamp)
                        {
                            // And confirm the screen has been clear for at least 150 ms
                            double clearDuration = (double)(now - _lastScreenPresenceTimestamp) / Stopwatch.Frequency;
                            if (clearDuration >= 0.15)
                            {
                                _hasActiveTranslation = false;
                                SubtitleTimedOut?.Invoke();
                            }
                        }
                    }
                }

                // 3. Masked Frame Diff: If subtitle region has NOT changed, skip OCR!
                // As long as subtitle is static on screen, overlay STAYS VISIBLE (never disappears before the game's subtitle)!
                if (!_diffDetector.HasSignificantChange(_maskBuffer))
                {
                    await Task.Delay(40, ct);
                    continue;
                }

                // If pixels dropped to near zero, diff triggered because subtitle disappeared
                if (!isSubtitlePresentOnScreen)
                {
                    await Task.Delay(40, ct);
                    continue;
                }

                // 4. Run WinRT OCR (~15-25 ms)
                var swOcr = Stopwatch.StartNew();
                string recognizedText = await _ocrEngine.RecognizeFromBgra32Async(bgra, width, height, ct);
                swOcr.Stop();

                if (string.IsNullOrWhiteSpace(recognizedText))
                {
                    await Task.Delay(40, ct);
                    continue;
                }

                // 5. Debounce & Typewriter Filter (130 ms stability check)
                if (_debouncer.ProcessIncomingText(recognizedText, out string stabilizedText))
                {
                    // 6. Translate via Game Patch DB, Local Dictionary, Gemini, DeepL or Cache
                    var swTrans = Stopwatch.StartNew();
                    var result = await _translationManager.TranslateAsync(
                        stabilizedText,
                        CurrentProfile.SourceLanguage,
                        CurrentProfile.TargetLanguage,
                        ct
                    );
                    swTrans.Stop();

                    if (result.IsSuccess)
                    {
                        _hasActiveTranslation = true;

                        // Calculate dynamic reading duration based on sentence length / word count
                        int wordCount = result.TranslatedText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                        double minSeconds = Math.Max(
                            CurrentProfile.MinDisplayTimeBaseMs / 1000.0,
                            1.2 + (wordCount * (CurrentProfile.MinDisplayTimePerWordMs / 1000.0))
                        );

                        _minDisplayEndTimestamp = now + (long)(minSeconds * Stopwatch.Frequency);

                        SubtitleTranslated?.Invoke(result.OriginalText, result.TranslatedText, result.IsFromCache);
                        LatencyUpdated?.Invoke(swOcr.ElapsedMilliseconds, swTrans.ElapsedMilliseconds, result.IsFromCache);

                        // 7. Optional Text-To-Speech
                        if (CurrentProfile.TtsEnabled)
                        {
                            _ = _ttsService.SpeakAsync(result.TranslatedText, ct);
                        }
                    }
                }

                await Task.Delay(25, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(120, ct);
            }
        }
    }

    public async Task<TranslationResult?> SnipAndTranslateAsync(SubtitleRegion customRegion, CancellationToken ct = default)
    {
        var bgra = _captureService.CaptureRegionBgra(customRegion, out int width, out int height);
        if (bgra == null || width <= 0 || height <= 0) return null;

        string recognized = await _ocrEngine.RecognizeFromBgra32Async(bgra, width, height, ct);
        string cleaned = TextStabilityDebouncer.CleanOcrText(recognized);
        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        return await _translationManager.TranslateAsync(cleaned, CurrentProfile.SourceLanguage, CurrentProfile.TargetLanguage, ct);
    }

    public void Dispose()
    {
        Stop();
        _ttsService.Dispose();
    }
}
