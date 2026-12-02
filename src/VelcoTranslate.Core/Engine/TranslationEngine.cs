using System.Diagnostics;
using System.Threading.Channels;
using VelcoTranslate.Core.Audio;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;
using VelcoTranslate.Core.Vision;

namespace VelcoTranslate.Core.Engine;

public class TranslationEngine : IDisposable
{
    private readonly ScreenCaptureService _captureService = new();
    private readonly CaptureDiagnosticMonitor _captureDiagnostics = new();
    private readonly FrameDiffDetector _diffDetector = new();
    private readonly FrameDiffDetector _secondaryDiffDetector = new();
    private readonly TextStabilityDebouncer _debouncer = new();
    private IOcrEngine _ocrEngine;
    private readonly TranslationManager _translationManager;
    private readonly TextToSpeechService _ttsService = new();

    private byte[] _maskBuffer = Array.Empty<byte>();
    private byte[] _secondaryMaskBuffer = Array.Empty<byte>();
    private CancellationTokenSource? _cts;
    private Task? _workerTask;          // Producer: OCR capture loop
    private Task? _translationWorkerTask; // Consumer: translation worker loop
    private bool _isRunning;

    // Async producer-consumer channel: OCR capture (producer) -> translation (consumer)
    private Channel<OcrJobPayload> _translationChannel = CreateTranslationChannel();
    private static Channel<OcrJobPayload> CreateTranslationChannel() =>
        Channel.CreateBounded<OcrJobPayload>(new BoundedChannelOptions(5)
        {
            FullMode = BoundedChannelFullMode.DropOldest
        });

    // Ultra-Low Latency Pipeline Tunings
    private const int LoopDelayMs = 16;
    private const double OcrHeartbeatIntervalMs = 200.0;
    private const int TypewriterWaitCeilingMs = 70;
    private const int OcrTimeoutMs = 1500;

    // Self-Healing & Watchdog Telemetry
    public DateTime LastHeartbeatUtc { get; private set; } = DateTime.MinValue;
    public int ConsecutiveErrors { get; private set; }

    // Subtitle Presence & Intelligent Synchronized Disappearance
    private bool _hasActiveTranslation;
    private long _minDisplayEndTimestamp;
    private long _lastOcrTimestamp;
    private int _consecutiveEmptyOcr;
    private SubtitleRegion? _lastEmittedEffectiveRegion;
    private OcrBounds? _pendingCandidateBounds;
    private OcrBounds? _lastOcrBounds;
    private string _lastEmittedText = string.Empty;
    private string? _pendingCandidate;
    private long _candidateTimestamp;
    private long _activeTranslationStartTimestamp;
    private readonly object _lock = new();

    // Smart Hybrid Vision AI & Quota Protection state
    private long _lastPixelChangeTimestamp;
    private long _lastVisionDispatchTimestamp;
    private bool _hasPendingVisionChange;
    private long _lastVisionFailureWarnTimestamp;
    private const double VisionWarningRateLimitMs = 10_000.0;

    public enum FrameProcessOutcome
    {
        Skipped = 0,
        OcrQueued = 1,
        VisionQueued = 2
    }

    // Self-OCR Loop guard (Kendi Çevirisini Görmeme Kuralı):
    // When running in desktop mode (no target window), the overlay's own translated text
    // could be re-OCR'd and re-translated endlessly. WDA_EXCLUDEFROMCAPTURE hides the
    // overlay from capture, and this queue is the secondary guarantee: any newly recognized
    // text that is Levenshtein >= 0.80 similar to a recently emitted translation is dropped.
    private readonly Queue<string> _recentTranslations = new();
    private const int MaxRecentTranslations = 200;
    private const double SelfOcrSimilarityThreshold = 0.80;

    public nint TargetWindowHwnd { get; set; } = 0;
    public GameProfile CurrentProfile { get; set; } = new();
    public OcrBounds? LastOcrBounds => _lastOcrBounds;

    public IOcrEngine OcrEngine => _ocrEngine;
    public TranslationManager TranslationManager => _translationManager;
    public TextToSpeechService TtsService => _ttsService;

    public event Action<string, string, bool>? SubtitleTranslated; // (original, translated, isFromCache)
    public event Action<string, string, bool, OcrBounds?>? SubtitleTranslatedWithBounds; // (original, translated, isFromCache, ocrBounds)
    public event Action<string, string, bool, OcrBounds?, IReadOnlyList<OcrBounds>?, uint?>? SubtitleTranslatedRich;
    public event Action<long, long, bool>? LatencyUpdated; // (ocrMs, translateMs, isFromCache)
    public event Action<bool>? StateChanged;
    public event Action? SubtitleTimedOut; // Synchronized disappear trigger
    public event Action<SubtitleRegion>? EffectiveRegionChanged; // Live window-tracked ROI sync
    public event Action<CaptureDiagnosticNotice>? CaptureDiagnosticWarning;
    public event Action<string, string, bool, SubtitleRegion>? SecondarySubtitleTranslated;
    public event Action? SecondarySubtitleTimedOut;

    private long _lastSecondaryCheckTimestamp;
    private string _lastSecondaryText = string.Empty;
    private int _secondaryEmptyCount;
    private bool _hasActiveSecondaryTranslation;

    public bool IsRunning => _isRunning;

    /// <summary>
    /// Payload carried from the OCR capture producer to the translation consumer.
    /// </summary>
    private record OcrJobPayload(
        string Text,
        OcrBounds? Bounds,
        SubtitleRegion Region,
        string? Base64Image = null,
        ulong? VisualHash = null,
        IReadOnlyList<OcrBounds>? LineBounds = null,
        uint? AmbientMaskColorArgb = null);

    public TranslationEngine(IOcrEngine? ocrEngine = null, TranslationManager? translationManager = null)
    {
        _ocrEngine = ocrEngine ?? new WinRtOcrEngine();
        _translationManager = translationManager ?? new TranslationManager();
    }

    /// <summary>
    /// Calisma aninda OCR motorunu degistirir (UI secimi sonrasi).
    /// Yeni engine bir sonraki kareden itibaren etkili olur.
    /// </summary>
    public void SetOcrEngine(IOcrEngine engine)
    {
        _ocrEngine = engine ?? new WinRtOcrEngine();
        if (_ocrEngine is WinRtOcrEngine winRt) winRt.PreprocessPreset = CurrentProfile.PreprocessPreset;
        else if (_ocrEngine is RapidOcrEngine rapid) rapid.PreprocessPreset = CurrentProfile.PreprocessPreset;
    }

    /// <summary>
    /// Seçilen ön işleme preset'ini profil ve aktif OCR motoruna uygular.
    /// </summary>
    public void SetPreprocessPreset(OcrPreprocessPreset preset)
    {
        CurrentProfile.PreprocessPreset = preset;
        if (_ocrEngine is WinRtOcrEngine winRt) winRt.PreprocessPreset = preset;
        else if (_ocrEngine is RapidOcrEngine rapidOcr) rapidOcr.PreprocessPreset = preset;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_isRunning) return;

            _isRunning = true;
            Log.Info("ENGINE", "Translation engine started");
            _cts = new CancellationTokenSource();
            // Self-OCR kuyruğunu her başlangıçta sıfırla: önceki artıklar yeni oturumu kirletmesin.
            _recentTranslations.Clear();
            _debouncer.Reset();
            _diffDetector.Reset();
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
            _lastOcrTimestamp = 0;
            _consecutiveEmptyOcr = 0;
            _lastPixelChangeTimestamp = 0;
            _lastVisionDispatchTimestamp = 0;
            _hasPendingVisionChange = false;
            Interlocked.Exchange(ref _lastVisionFailureWarnTimestamp, 0);
            _lastEmittedEffectiveRegion = null;
            _pendingCandidateBounds = null;
            _lastOcrBounds = null;
            _lastEmittedText = string.Empty;
            _pendingCandidate = null;
            _translationManager.DialogueContext.Clear();
            _translationManager.EnableDialogueContext = CurrentProfile.EnableDialogueContext;
            _captureDiagnostics.Reset();
            _secondaryDiffDetector.Reset();
            _lastSecondaryCheckTimestamp = 0;
            _lastSecondaryText = string.Empty;
            _secondaryEmptyCount = 0;
            _hasActiveSecondaryTranslation = false;

            // Har Start'ta taze bir kanal ac: onceki Start/Stop dongusu closed kalmis olabilir,
            // bu sayede OCR yakalayan metinler kapida dusmez, çeviri iscisine ulasir.
            _translationChannel = CreateTranslationChannel();

            // Producer: OCR capture loop (screen capture -> luminance -> diff -> OCR -> debounce -> channel write)
            _workerTask = Task.Factory.StartNew(
                () => OcrCaptureLoopAsync(_cts.Token),
                _cts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default
            ).Unwrap();

            // Consumer: translation worker loop (channel read -> cache check -> translate -> events)
            _translationWorkerTask = Task.Run(() => TranslationWorkerLoopAsync(_cts.Token));

            StateChanged?.Invoke(true);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_isRunning) return;

            _isRunning = false;

            // Complete the channel so the consumer can drain remaining items, then cancel
            _translationChannel.Writer.TryComplete();
            _cts?.Cancel();

            try
            {
                _workerTask?.Wait(500);
            }
            catch
            {
                // Task cancelled
            }

            try
            {
                _translationWorkerTask?.Wait(500);
            }
            catch
            {
                // Task cancelled
            }

            _cts?.Dispose();
            _cts = null;
            _workerTask = null;
            _translationWorkerTask = null;
            Log.Info("ENGINE", "Translation engine stopped");
            _translationManager.DialogueContext.Clear();
            _captureDiagnostics.Reset();
            _ttsService.Stop();
            if (_hasActiveTranslation)
            {
                _hasActiveTranslation = false;
                _activeTranslationStartTimestamp = 0;
                SubtitleTimedOut?.Invoke();
            }
            if (_hasActiveSecondaryTranslation)
            {
                _hasActiveSecondaryTranslation = false;
                SecondarySubtitleTimedOut?.Invoke();
            }
            StateChanged?.Invoke(false);
        }
    }

    public void Toggle()
    {
        if (_isRunning) Stop();
        else Start();
    }

    public async Task<(string SourceText, string TranslatedText, bool IsSuccess, string? Error)> TranslateRegionOnceAsync(
        SubtitleRegion region,
        CancellationToken ct = default)
    {
        if (!region.IsValid)
            return (string.Empty, string.Empty, false, "Geçersiz bölge seçildi.");

        byte[]? bgra = _captureService.CaptureRegionBgra(region, out int width, out int height);
        if (bgra == null || width <= 0 || height <= 0)
            return (string.Empty, string.Empty, false, "Bölge görüntüsü yakalanamadı.");

        var ocrResult = await _ocrEngine.RecognizeWithBoundsFromBgra32Async(bgra, width, height, ct);
        string ocrText = ocrResult.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ocrText))
            return (string.Empty, string.Empty, false, "Seçilen bölgede metin algılanamadı.");

        _translationManager.EnableDialogueContext = CurrentProfile.EnableDialogueContext;
        var result = await _translationManager.TranslateAsync(
            ocrText,
            CurrentProfile.SourceLanguage,
            CurrentProfile.TargetLanguage,
            ct);

        if (!result.IsSuccess)
            return (ocrText, string.Empty, false, result.ErrorMessage ?? "Çeviri başarısız oldu.");

        string finalTranslated = string.Equals(CurrentProfile.TargetLanguage, "tr", StringComparison.OrdinalIgnoreCase)
            ? TurkishPostEdit.Apply(ocrText, result.TranslatedText)
            : result.TranslatedText;

        return (ocrText, finalTranslated, true, null);
    }

    /// <summary>
    /// Tüm çeviri önbelleğini temizler (bellek + disk).
    /// </summary>
    private async Task ProcessSecondaryRoiAsync(CancellationToken ct)
    {
        SubtitleRegion secRegion = CurrentProfile.SecondaryRegion;
        if (TargetWindowHwnd != 0 && CurrentProfile.TrackWindowPosition)
        {
            var rect = WindowHelper.GetActualWindowRect(TargetWindowHwnd);
            secRegion = VirtualScreenMapper.ToEffectiveAbsoluteRegion(
                CurrentProfile.SecondaryRegion,
                isWindowTracked: true,
                rect.Left,
                rect.Top,
                rect.Width,
                rect.Height);
        }

        if (!secRegion.IsValid)
            return;

        byte[]? secBgra = TargetWindowHwnd != 0
            ? _captureService.CaptureWindowRegionBgra(TargetWindowHwnd, secRegion, out int sw, out int sh)
            : _captureService.CaptureRegionBgra(secRegion, out sw, out sh);

        if (secBgra == null || sw <= 0 || sh <= 0)
            return;

        int pixelCount = sw * sh;
        if (_secondaryMaskBuffer.Length != pixelCount)
            _secondaryMaskBuffer = new byte[pixelCount];

        LuminanceFilter.ApplyThresholdBgra32(
            secBgra,
            _secondaryMaskBuffer,
            CurrentProfile.LuminanceThreshold,
            CurrentProfile.DetectYellowSubtitles);

        if (!_secondaryDiffDetector.HasSignificantChange(_secondaryMaskBuffer))
            return;

        var ocrResult = await _ocrEngine.RecognizeWithBoundsFromBgra32Async(secBgra, sw, sh, ct);
        string cleaned = TextStabilityDebouncer.CleanOcrText(OcrNoiseFilter.CleanDialogueLines(ocrResult.Text));
        cleaned = PostOcrCorrectionDictionary.Apply(cleaned, CurrentProfile.OcrTypoCorrections);

        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length < 2)
        {
            _secondaryEmptyCount++;
            if (_hasActiveSecondaryTranslation && _secondaryEmptyCount >= 3)
            {
                _hasActiveSecondaryTranslation = false;
                _lastSecondaryText = string.Empty;
                SecondarySubtitleTimedOut?.Invoke();
            }
            return;
        }

        _secondaryEmptyCount = 0;
        if (string.Equals(cleaned, _lastSecondaryText, StringComparison.OrdinalIgnoreCase) || IsSelfOcrCandidate(cleaned))
            return;

        _lastSecondaryText = cleaned;
        var result = await _translationManager.TranslateAsync(
            cleaned,
            CurrentProfile.SourceLanguage,
            CurrentProfile.TargetLanguage,
            ct);

        if (result.IsSuccess && !ct.IsCancellationRequested)
        {
            string finalTranslated = string.Equals(CurrentProfile.TargetLanguage, "tr", StringComparison.OrdinalIgnoreCase)
                ? TurkishPostEdit.Apply(cleaned, result.TranslatedText)
                : result.TranslatedText;

            _hasActiveSecondaryTranslation = true;
            RecordRecentTranslation(finalTranslated);
            SecondarySubtitleTranslated?.Invoke(cleaned, finalTranslated, result.IsFromCache, secRegion);
        }
    }

    public void ClearCache()
    {
        _translationManager.ClearCache();
        // Self-OCR kuyruğunu da temizle: "Çeviri Önbelleğini Temizle" butonuyla
        // önceki çevirilerin self-OCR engeli kalmasın.
        lock (_lock)
        {
            _recentTranslations.Clear();
        }
    }

    /// <summary>
    /// PRODUCER: OCR capture loop. Runs at high frequency, captures screen,
    /// applies luminance + diff filtering, runs OCR, debounces, and writes
    /// stable non-empty text to the translation channel. Never blocks on translation.
    /// </summary>
    private async Task OcrCaptureLoopAsync(CancellationToken ct)
    {
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        }
        catch { }

        _consecutiveEmptyOcr = 0;

        Log.Info("CAPTURE", "OCR capture loop started");

        while (!ct.IsCancellationRequested)
        {
            LastHeartbeatUtc = DateTime.UtcNow;
            try
            {
                SubtitleRegion effectiveRegion = CurrentProfile.Region;

                // Window tracking: If a target game window is selected, translate window-relative ROI to absolute virtual-screen pixels
                if (TargetWindowHwnd != 0 && CurrentProfile.TrackWindowPosition)
                {
                    var rect = WindowHelper.GetActualWindowRect(TargetWindowHwnd);
                    effectiveRegion = VirtualScreenMapper.ToEffectiveAbsoluteRegion(
                        CurrentProfile.Region,
                        isWindowTracked: true,
                        rect.Left,
                        rect.Top,
                        rect.Width,
                        rect.Height
                    );
                }

                if (!effectiveRegion.IsValid)
                {
                    await Task.Delay(200, ct);
                    continue;
                }

                if (effectiveRegion != _lastEmittedEffectiveRegion)
                {
                    _lastEmittedEffectiveRegion = effectiveRegion;
                    EffectiveRegionChanged?.Invoke(effectiveRegion);
                }

                long now = Stopwatch.GetTimestamp();

                // 1. Check pending typewriter candidate:
                // Emit quickly once unextended for min(70ms, StabilityDebounceMs)
                if (!string.IsNullOrEmpty(_pendingCandidate))
                {
                    double candidateAgeMs = (double)(now - _candidateTimestamp) / Stopwatch.Frequency * 1000.0;
                    int waitLimitMs = Math.Min(TypewriterWaitCeilingMs, Math.Max(0, CurrentProfile.StabilityDebounceMs));
                    if (candidateAgeMs >= waitLimitMs)
                    {
                        string candidateToEmit = _pendingCandidate;
                        OcrBounds? boundsToEmit = _pendingCandidateBounds;
                        _pendingCandidate = null;
                        _pendingCandidateBounds = null;
                        _lastEmittedText = candidateToEmit;
                        _translationChannel.Writer.TryWrite(new OcrJobPayload(candidateToEmit, boundsToEmit, effectiveRegion));
                        Log.Debug("CHANNEL", $"Job queued (typewriter): {candidateToEmit}");
                    }
                }

                // 2. Active Subtitle Dismissal Check:
                // When AutoSyncWithGameSubtitles is enabled and OCR confirms >=2 empty frames, dismiss promptly (fixes stuck PDA/dialogue).
                // Otherwise fall back to minDisplayEndTimestamp / 5.5s hard ceiling so subtitles never freeze forever.
                if (_hasActiveTranslation)
                {
                    double totalActiveSec = _activeTranslationStartTimestamp > 0
                        ? (double)(now - _activeTranslationStartTimestamp) / Stopwatch.Frequency
                        : 0.0;

                    if (CurrentProfile.AutoSyncWithGameSubtitles && _consecutiveEmptyOcr >= 2 && totalActiveSec >= 0.45)
                    {
                        _hasActiveTranslation = false;
                        _activeTranslationStartTimestamp = 0;
                        SubtitleTimedOut?.Invoke();
                        Log.Info("TIMEOUT", "SubtitleTimedOut invoked — game subtitle disappeared (auto-sync)");
                    }
                    else if (totalActiveSec >= 5.5)
                    {
                        _hasActiveTranslation = false;
                        _activeTranslationStartTimestamp = 0;
                        SubtitleTimedOut?.Invoke();
                        Log.Info("TIMEOUT", "SubtitleTimedOut invoked — hard 5.5s ceiling exceeded");
                    }
                    else if (now >= _minDisplayEndTimestamp)
                    {
                        double postTimeoutSeconds = (double)(now - _minDisplayEndTimestamp) / Stopwatch.Frequency;
                        if (_consecutiveEmptyOcr >= 2 || postTimeoutSeconds >= 1.5)
                        {
                            _hasActiveTranslation = false;
                            _activeTranslationStartTimestamp = 0;
                            SubtitleTimedOut?.Invoke();
                            Log.Info("TIMEOUT", "SubtitleTimedOut invoked — forced subtitle dismissal");
                        }
                    }
                }

                // 3. Screen Capture (~1-2 ms)
                // When a target window is selected, use PrintWindow/PW_RENDERFULLCONTENT to capture
                // the window's own drawing context directly. This excludes overlay windows sitting
                // on top of the target — the Self-OCR Loop rule: the capture engine never sees
                // its own translation overlay, only the original English subtitles below.
                byte[]? bgra;
                int width;
                int height;
                if (TargetWindowHwnd != 0)
                {
                    bgra = _captureService.CaptureWindowRegionBgra(TargetWindowHwnd, effectiveRegion, out width, out height);
                }
                else
                {
                    bgra = _captureService.CaptureRegionBgra(effectiveRegion, out width, out height);
                }
                if (bgra == null || width <= 0 || height <= 0)
                {
                    var diagNotice = _captureDiagnostics.RecordCaptureFailure(TargetWindowHwnd != 0);
                    if (diagNotice != null)
                    {
                        Log.Warn("CAPTURE", $"{diagNotice.Title}: {diagNotice.Message}");
                        CaptureDiagnosticWarning?.Invoke(diagNotice);
                    }
                    await Task.Delay(40, ct);
                    continue;
                }

                int byteLen = Math.Min(bgra.Length, width * height * 4);
                var frameNotice = _captureDiagnostics.RecordFrameSample(bgra.AsSpan(0, byteLen), width, height, TargetWindowHwnd != 0);
                if (frameNotice != null)
                {
                    Log.Warn("CAPTURE", $"{frameNotice.Title}: {frameNotice.Message}");
                    CaptureDiagnosticWarning?.Invoke(frameNotice);
                }

                // 4-6. Luminance filter, diff, Smart Hybrid Vision / OCR pipeline
                await ProcessCapturedFrameAsync(bgra, width, height, effectiveRegion, now, ct);

                // 7. Staggered Secondary ROI check (Multi-ROI Tracking, >= 450 ms interval)
                if (CurrentProfile.EnableSecondaryRoi && CurrentProfile.SecondaryRegion.IsValid)
                {
                    double secondaryElapsedMs = _lastSecondaryCheckTimestamp == 0
                        ? double.MaxValue
                        : (double)(now - _lastSecondaryCheckTimestamp) / Stopwatch.Frequency * 1000.0;
                    if (secondaryElapsedMs >= 450.0)
                    {
                        _lastSecondaryCheckTimestamp = now;
                        await ProcessSecondaryRoiAsync(ct);
                    }
                }

                await Task.Delay(LoopDelayMs, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[VelcoTranslate] OCR capture loop recovered from error: {ex.Message}");
                ConsecutiveErrors++;
                if (ConsecutiveErrors >= 10)
                {
                    _diffDetector.Reset();
                    ConsecutiveErrors = 0;
                }
                try { await Task.Delay(100, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>
    /// Evaluates whether a Vision AI frame may be dispatched under all quota-protection guards:
    /// (a) active mask pixels present (never send blank frames),
    /// (b) frame has been quiet (no significant pixel change) for at least VisionQuietDebounceMs,
    /// (c) at least VisionCooldownMs elapsed since last Vision dispatch (and frame changed since then).
    /// </summary>
    public bool CanDispatchVisionFrame(long nowTimestamp, bool hasActiveMask)
    {
        if (!hasActiveMask) return false;
        if (!_hasPendingVisionChange || _lastPixelChangeTimestamp == 0) return false;

        int quietDebounceMs = Math.Max(0, CurrentProfile.VisionQuietDebounceMs);
        double quietMs = (double)(nowTimestamp - _lastPixelChangeTimestamp) / Stopwatch.Frequency * 1000.0;
        if (quietMs < quietDebounceMs) return false;

        if (_lastVisionDispatchTimestamp != 0)
        {
            int cooldownMs = Math.Max(0, CurrentProfile.VisionCooldownMs);
            double sinceLastVisionMs = (double)(nowTimestamp - _lastVisionDispatchTimestamp) / Stopwatch.Frequency * 1000.0;
            if (sinceLastVisionMs < cooldownMs) return false;
        }

        return true;
    }

    private bool TryQueueVisionFrame(
        byte[] bgra,
        int width,
        int height,
        SubtitleRegion effectiveRegion,
        long nowTimestamp,
        bool hasActiveMask,
        VisionExecutionMode visionMode,
        string triggerReason)
    {
        if (!CanDispatchVisionFrame(nowTimestamp, hasActiveMask))
            return false;

        try
        {
            string base64 = ImageEncoder.ToJpegBase64(bgra, width, height, quality: 75);
            if (string.IsNullOrEmpty(base64))
                return false;

            ulong dHash = PerceptualImageHash.ComputeDHash64(_maskBuffer, width, height);
            _lastVisionDispatchTimestamp = nowTimestamp;
            _hasPendingVisionChange = false;
            _translationChannel.Writer.TryWrite(new OcrJobPayload(string.Empty, null, effectiveRegion, base64, dHash));
            Log.Info("VISION", $"[TRACE][VISION] Dispatch mode={visionMode} reason={triggerReason} dHash={dHash:X16}");
            return true;
        }
        catch (Exception ex)
        {
            LogRateLimitedVisionWarning($"Vision frame encoding failed: {ex.Message}", nowTimestamp);
            return false;
        }
    }

    private void LogRateLimitedVisionWarning(string message, long? nowTimestamp = null)
    {
        long now = nowTimestamp ?? Stopwatch.GetTimestamp();
        long prev = Interlocked.Read(ref _lastVisionFailureWarnTimestamp);
        if (prev != 0)
        {
            double elapsedMs = (double)(now - prev) / Stopwatch.Frequency * 1000.0;
            if (elapsedMs < VisionWarningRateLimitMs)
                return;
        }

        if (Interlocked.CompareExchange(ref _lastVisionFailureWarnTimestamp, now, prev) == prev)
        {
            Log.Warn("VISION", message);
        }
    }

    /// <summary>
    /// Processes a single captured BGRA frame through luminance masking, frame diffing,
    /// Smart Hybrid / ForceRetroVision quota guards, and local OCR.
    /// Uses ValueTask to avoid any heap allocations on the synchronous idle hot path.
    /// </summary>
    public async ValueTask<FrameProcessOutcome> ProcessCapturedFrameAsync(
        byte[] bgra,
        int width,
        int height,
        SubtitleRegion effectiveRegion,
        long now,
        CancellationToken ct)
    {
        // 4. Threshold & Luminance Filtering (~1 ms)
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

        // 5. Frame Diff Check + Periodic OCR Heartbeat (~200 ms)
        bool hasSignificantChange = _diffDetector.HasSignificantChange(_maskBuffer);
        VisionExecutionMode visionMode = CurrentProfile.VisionMode;

        bool hasActiveMask = false;
        if (visionMode != VisionExecutionMode.Off)
        {
            hasActiveMask = HasActiveMaskPixels(_maskBuffer);
            if (hasSignificantChange)
            {
                _lastPixelChangeTimestamp = now;
                _hasPendingVisionChange = hasActiveMask;
            }
            else if (!hasActiveMask)
            {
                _hasPendingVisionChange = false;
            }
        }

        // ForceRetroVision: bypass local OCR, strictly enforce quiet debounce, cooldown, and active-mask guard.
        if (visionMode == VisionExecutionMode.ForceRetroVision)
        {
            return TryQueueVisionFrame(bgra, width, height, effectiveRegion, now, hasActiveMask, visionMode, "retro-settled")
                ? FrameProcessOutcome.VisionQueued
                : FrameProcessOutcome.Skipped;
        }

        if (CurrentProfile.EnableTextStabilization && hasSignificantChange)
        {
            _debouncer.OnPixelChanged(DateTimeOffset.UtcNow);
        }

        bool shouldRunHeartbeat = false;
        if (!hasSignificantChange)
        {
            double msSinceLastOcr = _lastOcrTimestamp == 0
                ? double.MaxValue
                : (double)(now - _lastOcrTimestamp) / Stopwatch.Frequency * 1000.0;

            if (msSinceLastOcr >= OcrHeartbeatIntervalMs &&
                (_hasActiveTranslation || (visionMode != VisionExecutionMode.Off ? hasActiveMask : HasActiveMaskPixels(_maskBuffer))))
            {
                shouldRunHeartbeat = true;
            }
        }

        bool smartHybridVisionReady = visionMode == VisionExecutionMode.SmartHybrid
            && CanDispatchVisionFrame(now, hasActiveMask);

        // If neither frame change, heartbeat, nor settled SmartHybrid Vision check, return immediately (zero allocations)
        if (!hasSignificantChange && !shouldRunHeartbeat && !smartHybridVisionReady)
        {
            return FrameProcessOutcome.Skipped;
        }

        // 6. Run local OCR (~12-20 ms) with exact word bounding box & 1500ms anti-freeze watchdog
        _lastOcrTimestamp = now;
        OcrRecognitionResult ocrResult;
        using (var ocrCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            ocrCts.CancelAfter(OcrTimeoutMs);
            try
            {
                ocrResult = await _ocrEngine.RecognizeWithBoundsFromBgra32Async(bgra, width, height, ocrCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Debug.WriteLine($"[VelcoTranslate] OCR watchdog timeout ({OcrTimeoutMs}ms) — recovering loop.");
                ConsecutiveErrors++;
                if (ConsecutiveErrors >= 10)
                {
                    _diffDetector.Reset();
                    ConsecutiveErrors = 0;
                }
                return FrameProcessOutcome.Skipped;
            }
        }
        ConsecutiveErrors = 0;

        string dialogueOnly = OcrNoiseFilter.CleanDialogueLines(ocrResult.Text);
        string cleaned = TextStabilityDebouncer.CleanOcrText(dialogueOnly);

        // STAGE 3 — Per-profile OCR typo correction, applied BEFORE TextStabilityDebouncer (per pipeline diagram)
        cleaned = PostOcrCorrectionDictionary.Apply(cleaned, CurrentProfile.OcrTypoCorrections);

        Log.Debug("OCR", $"Cleaned text: '{cleaned}'");

        if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length < 2)
        {
            _consecutiveEmptyOcr++;

            if (CurrentProfile.EnableTextStabilization)
            {
                _debouncer.OnEmptyFrame();
                // Boş karede de sessizlik/tavan kontrolüyle bekleyen emit'i sonuçlandır.
                string? quietEmit = _debouncer.TryEmitIfQuietOrMaxWait();
                if (quietEmit != null)
                {
                    _lastEmittedText = quietEmit;
                    _translationChannel.Writer.TryWrite(new OcrJobPayload(quietEmit, ocrResult.Bounds, effectiveRegion));
                    Log.Debug("CHANNEL", $"Job queued (debouncer empty-frame quiet): {quietEmit}");
                    return FrameProcessOutcome.OcrQueued;
                }
            }

            // SmartHybrid escalation: settled frame has active mask pixels, but local OCR produced empty/whitespace text
            if (visionMode == VisionExecutionMode.SmartHybrid &&
                TryQueueVisionFrame(bgra, width, height, effectiveRegion, now, hasActiveMask, visionMode, "empty-ocr"))
            {
                return FrameProcessOutcome.VisionQueued;
            }

            return FrameProcessOutcome.Skipped;
        }

        // Gibberish Gate: never translate or display garbled OCR like "ancigish abot me2"
        if (OcrQualityScorer.IsGibberish(cleaned))
        {
            Log.Debug("OCR_NOISE", $"Gibberish discarded: {cleaned}");

            // SmartHybrid escalation: settled frame has active mask pixels, but local OCR produced gibberish
            if (visionMode == VisionExecutionMode.SmartHybrid &&
                TryQueueVisionFrame(bgra, width, height, effectiveRegion, now, hasActiveMask, visionMode, "gibberish"))
            {
                return FrameProcessOutcome.VisionQueued;
            }

            return FrameProcessOutcome.Skipped;
        }

        // Self-OCR Loop guard (all modes): drop text that is >= 0.80 similar
        // to a recently emitted translation — prevents overlay text from being re-OCR'd
        // and re-translated endlessly.
        // Türkçe kalkanı: Kaynak dil İngilizce iken OCR metni Türkçe'ye özgü
        // karakterler içeriyorsa kendi altyazı sızıntımız olduğu için reddedilir.
        if (IsSelfOcrCandidate(cleaned) || (CurrentProfile.SourceLanguage == "en" && IsTurkishOverlayLeak(cleaned)))
        {
            if (IsTurkishOverlayLeak(cleaned))
            {
                Log.Warn("SELF_OCR", $"Detected Turkish overlay leak in OCR: '{cleaned}' — rejected!");
            }
            else
            {
                Log.Debug("OCR_NOISE", $"Self-OCR candidate discarded: {cleaned}");
            }
            _hasPendingVisionChange = false;
            return FrameProcessOutcome.Skipped;
        }

        _consecutiveEmptyOcr = 0;
        // Local OCR succeeded with clean text -> clear pending Vision escalation for this frame
        _hasPendingVisionChange = false;

        // Keep static PDA/dialogue alive while text is genuinely still on screen
        if (CurrentProfile.AutoSyncWithGameSubtitles && _hasActiveTranslation)
        {
            _activeTranslationStartTimestamp = now;
        }

        uint? ambientArgb = CurrentProfile.MaskModeEnabled && CurrentProfile.AdaptiveMaskColorEnabled
            ? AmbientMaskColorSampler.SampleAmbientMaskColorArgb(bgra, width, height, ocrResult.Bounds)
            : null;

        if (CurrentProfile.EnableTextStabilization)
        {
            // Piksel-sessiz debouncer akışı (v5.5 Dalga 2A):
            //   - Boş kare -> OnEmptyFrame (zaten üstte işlendi, cleaned boşsa devam etmez)
            //   - OCR sonucu -> OnOcrResult (null dönerse henüz emit yok)
            //   - Değişmeyen/boş kare -> TryEmitIfQuietOrMaxWait (piksel sessizliği veya 300ms tavan)
            string? emitted = _debouncer.OnOcrResult(cleaned, CurrentProfile.GlossaryTerms);
            if (emitted != null)
            {
                _lastEmittedText = emitted;
                _translationChannel.Writer.TryWrite(new OcrJobPayload(emitted, ocrResult.Bounds, effectiveRegion, LineBounds: ocrResult.LineBounds, AmbientMaskColorArgb: ambientArgb));
                Log.Debug("CHANNEL", $"Job queued (debouncer emit): {emitted}");
                return FrameProcessOutcome.OcrQueued;
            }
            else
            {
                // Henüz emit yoksa, sessizlik/tavan kontrolü yap (45ms piksel sessiz veya 300ms tavan).
                string? quietEmit = _debouncer.TryEmitIfQuietOrMaxWait();
                if (quietEmit != null)
                {
                    _lastEmittedText = quietEmit;
                    _translationChannel.Writer.TryWrite(new OcrJobPayload(quietEmit, ocrResult.Bounds, effectiveRegion, LineBounds: ocrResult.LineBounds, AmbientMaskColorArgb: ambientArgb));
                    Log.Debug("CHANNEL", $"Job queued (debouncer quiet/max-wait): {quietEmit}");
                    return FrameProcessOutcome.OcrQueued;
                }
            }

            return FrameProcessOutcome.Skipped;
        }

        // Eski v4.1 davranışı (rollback anahtarı: EnableTextStabilization == false).
        // If identical to what we already emitted, extend display time and continue
        if (string.Equals(cleaned, _lastEmittedText, StringComparison.OrdinalIgnoreCase))
        {
            ExtendDisplayDuration(cleaned);
            return FrameProcessOutcome.Skipped;
        }

        // Determine if sentence is complete or typewriter fragment
        bool isCompleteSentence = IsCompleteSentence(cleaned);

        if (isCompleteSentence)
        {
            // Complete sentence or in database -> write to channel immediately without delay!
            _pendingCandidate = null;
            _pendingCandidateBounds = null;
            _lastEmittedText = cleaned;
            _translationChannel.Writer.TryWrite(new OcrJobPayload(cleaned, ocrResult.Bounds, effectiveRegion, LineBounds: ocrResult.LineBounds, AmbientMaskColorArgb: ambientArgb));
            return FrameProcessOutcome.OcrQueued;
        }
        else
        {
            // Short fragment (typewriter in progress) -> buffer candidate
            _pendingCandidate = cleaned;
            _pendingCandidateBounds = ocrResult.Bounds;
            _candidateTimestamp = Stopwatch.GetTimestamp();
            return FrameProcessOutcome.Skipped;
        }
    }

    /// <summary>
    /// CONSUMER: Translation worker loop. Reads jobs from the channel, checks
    /// all cache layers (patch DB, memory, dictionary, disk) via TranslationManager,
    /// translates via the selected provider, and fires subtitle events.
    /// </summary>
    private async Task TranslationWorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Kanalda en az bir iş var mı? Yoksa kısa bekle (hot path'te bloklama yok).
                if (!_translationChannel.Reader.TryRead(out var job))
                {
                    await Task.Delay(16, ct);
                    continue;
                }

                // Stale job drop: kanalda daha fazla iş varsa eski olanları atıp en sonuncuyu al.
                while (_translationChannel.Reader.TryRead(out var newerJob))
                {
                    Log.Debug("CHANNEL", $"Dropped stale job: '{job.Text}'");
                    job = newerJob;
                }

                try
                {
                    var swTrans = Stopwatch.StartNew();
                    using var transCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    int watchdogMs = !string.IsNullOrEmpty(job.Base64Image) ? 7000 : 4800;
                    transCts.CancelAfter(TimeSpan.FromMilliseconds(watchdogMs)); // anti-lag watchdog

                    TranslationResult result;
                    if (!string.IsNullOrEmpty(job.Base64Image))
                    {
                        result = await _translationManager.TranslateImageAsync(
                            job.Base64Image,
                            CurrentProfile.SourceLanguage,
                            CurrentProfile.TargetLanguage,
                            job.VisualHash,
                            transCts.Token);
                    }
                    else
                    {
                        _translationManager.EnableDialogueContext = CurrentProfile.EnableDialogueContext;
                        result = await _translationManager.TranslateAsync(
                            job.Text,
                            CurrentProfile.SourceLanguage,
                            CurrentProfile.TargetLanguage,
                            transCts.Token);
                    }
                    swTrans.Stop();

                    if (result.IsSuccess && !ct.IsCancellationRequested)
                    {
                        string finalTranslated = string.Equals(CurrentProfile.TargetLanguage, "tr", StringComparison.OrdinalIgnoreCase)
                            ? TurkishPostEdit.Apply(job.Text, result.TranslatedText)
                            : result.TranslatedText;

                        string origDisplay = string.IsNullOrWhiteSpace(job.Text) ? "[Vision AI]" : job.Text;
                        Log.Info("TRANSLATE", $"Completed in {swTrans.ElapsedMilliseconds}ms, cache={result.IsFromCache}, text='{origDisplay}'");

                        // Record the translated text in the self-OCR guard queue so our own overlay
                        // text is never re-OCR'd and re-translated endlessly in desktop mode.
                        if (!string.Equals(finalTranslated, origDisplay, StringComparison.OrdinalIgnoreCase))
                        {
                            RecordRecentTranslation(finalTranslated);
                        }

                        _hasActiveTranslation = true;
                        _activeTranslationStartTimestamp = Stopwatch.GetTimestamp();
                        _lastOcrBounds = job.Bounds;
                        ExtendDisplayDuration(finalTranslated);

                        SubtitleTranslated?.Invoke(origDisplay, finalTranslated, result.IsFromCache);
                        SubtitleTranslatedWithBounds?.Invoke(origDisplay, finalTranslated, result.IsFromCache, job.Bounds);
                        SubtitleTranslatedRich?.Invoke(origDisplay, finalTranslated, result.IsFromCache, job.Bounds, job.LineBounds, job.AmbientMaskColorArgb);
                        LatencyUpdated?.Invoke(0, swTrans.ElapsedMilliseconds, result.IsFromCache);

                        if (CurrentProfile.TtsEnabled)
                        {
                            _ = _ttsService.SpeakAsync(finalTranslated, ct);
                        }
                    }
                    else if (!result.IsSuccess)
                    {
                        if (!string.IsNullOrEmpty(job.Base64Image))
                        {
                            LogRateLimitedVisionWarning($"Vision translation failed [{result.ProviderName}]: {result.ErrorMessage}");
                        }
                        else
                        {
                            Log.Warn("TRANSLATE", $"Translation failed ('{job.Text}') [{result.ProviderName}]: {result.ErrorMessage}");
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    if (!string.IsNullOrEmpty(job.Base64Image))
                    {
                        LogRateLimitedVisionWarning("Vision translation watchdog expired (7000ms).");
                    }
                    else
                    {
                        Log.Warn("TIMEOUT", $"Translation watchdog expired (4800ms) for: '{job.Text}'");
                    }
                }
                catch (Exception ex)
                {
                    if (!string.IsNullOrEmpty(job.Base64Image))
                    {
                        LogRateLimitedVisionWarning($"Vision translation error: {ex.Message}");
                    }
                    else
                    {
                        Log.Error("TRANSLATE", ex.Message);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Channel completed or cancellation requested — normal shutdown
        }
        catch (Exception ex)
        {
            Log.Error("WORKER", ex.Message);
        }
    }

    private void ExtendDisplayDuration(string text)
    {
        int wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        double minSeconds = Math.Max(
            CurrentProfile.MinDisplayTimeBaseMs / 1000.0,
            1.2 + (wordCount * (CurrentProfile.MinDisplayTimePerWordMs / 1000.0))
        );
        minSeconds = Math.Min(minSeconds, 5.0); // Hard ceiling 5.0s
        _minDisplayEndTimestamp = Stopwatch.GetTimestamp() + (long)(minSeconds * Stopwatch.Frequency);
    }

    private bool IsCompleteSentence(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Check if in patch DB or local dictionary -> always complete!
        if (_translationManager.PatchDatabase.TryFindDialogue(text, out _)) return true;

        // Check sentence ending punctuation
        char lastChar = text[^1];
        if (lastChar == '.' || lastChar == '!' || lastChar == '?' || lastChar == '"' || lastChar == '\'' || text.EndsWith("..."))
        {
            return true;
        }

        // More than 3 words is considered a full line
        int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return words >= 3;
    }

    private static bool HasActiveMaskPixels(ReadOnlySpan<byte> mask)
    {
        if (mask.IsEmpty) return false;
        int minPixels = Math.Max(8, (int)(mask.Length * 0.0005)); // >= 0.05% or 8 pixels
        int active = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] > 0)
            {
                active++;
                if (active >= minPixels) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Turkish Shield: When source language is English, rejects OCR text containing
    /// Turkish-specific characters (ç, ğ, ı, ö, ş, ü and uppercase forms) that indicate
    /// our own overlay leaked into capture.
    /// Guards against single-character retro OCR hallucinations (e.g. "OBüECTIVE" or
    /// "fac:illtv MISSION OBüECTIVE Fac:illty'") so Vision AI escalation is not blocked.
    /// </summary>
    private static bool IsTurkishOverlayLeak(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        int turkishCount = 0;
        int singleTurkishIndex = -1;

        for (int i = 0; i < text.Length; i++)
        {
            if (IsTurkishSpecificChar(text[i]))
            {
                turkishCount++;
                singleTurkishIndex = i;
                if (turkishCount >= 2)
                    return true;
            }
        }

        if (turkishCount == 0)
            return false;

        // Single Turkish-specific character: reject as retro OCR hallucination (not a Turkish leak)
        // if it is a lowercase diacritic embedded inside an uppercase ASCII word (e.g. "OBüECTIVE")
        // or if the line contains obvious retro OCR corruption tokens (e.g. mid-word colons).
        if (singleTurkishIndex > 0 && singleTurkishIndex < text.Length - 1 &&
            char.IsLower(text[singleTurkishIndex]) &&
            char.IsUpper(text[singleTurkishIndex - 1]) &&
            char.IsUpper(text[singleTurkishIndex + 1]))
        {
            return false;
        }

        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        // A single Turkish-specific character inside a longer sentence (4+ words or 25+ chars)
        // is almost always a single misread OCR diacritic (e.g. "trappeö") rather than a Turkish overlay leak.
        if (tokens.Length >= 4 || text.Length >= 25)
        {
            return false;
        }

        foreach (var rawToken in tokens)
        {
            if (OcrQualityScorer.HasMidWordColon(rawToken) ||
                OcrQualityScorer.HasCorruptedUpperCaseInterior(rawToken))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTurkishSpecificChar(char c) => c is
        'ç' or 'Ç' or 'ğ' or 'Ğ' or 'ı' or 'İ' or 'ö' or 'Ö' or 'ş' or 'Ş' or 'ü' or 'Ü';

    /// <summary>
    /// Self-OCR Loop guard (Kendi Çevirisini Görmeme Kuralı).
    /// When running in desktop mode (no target window), checks whether the newly recognized
    /// text is Levenshtein >= 0.80 similar to a recently emitted translation. If so, it's
    /// almost certainly our own overlay text being re-OCR'd — drop it to prevent endless loops.
    /// WDA_EXCLUDEFROMCAPTURE is the primary guarantee; this queue is the secondary safety net.
    /// </summary>
    private bool IsSelfOcrCandidate(string text)
    {
        lock (_lock)
        {
            foreach (var recent in _recentTranslations)
            {
                if (LevenshteinDistance.CalculateSimilarity(text, recent) >= SelfOcrSimilarityThreshold)
                    return true;
            }
            return false;
        }
    }

    private void RecordRecentTranslation(string text)
    {
        lock (_lock)
        {
            // Boş veya geçerli bir çeviri bulunmamasıyla kuyruğa ekleme yapılmaz.
            if (string.IsNullOrWhiteSpace(text)) return;

            _recentTranslations.Enqueue(text);
            while (_recentTranslations.Count > MaxRecentTranslations)
            {
                _recentTranslations.Dequeue();
            }
        }
    }

    public async Task<TranslationResult?> SnipAndTranslateAsync(SubtitleRegion customRegion, CancellationToken ct = default)
    {
        var bgra = _captureService.CaptureRegionBgra(customRegion, out int width, out int height);
        if (bgra == null || width <= 0 || height <= 0) return null;

        // Vision AI mode: send captured region directly to multimodal translation when Vision is active.
        if (CurrentProfile.VisionMode != VisionExecutionMode.Off)
        {
            string base64 = ImageEncoder.ToJpegBase64(bgra, width, height, quality: 75);
            if (string.IsNullOrEmpty(base64)) return null;
            return await _translationManager.TranslateImageAsync(
                base64,
                CurrentProfile.SourceLanguage,
                CurrentProfile.TargetLanguage,
                ct);
        }

        string recognized = await _ocrEngine.RecognizeFromBgra32Async(bgra, width, height, ct);
        string cleaned = TextStabilityDebouncer.CleanOcrText(recognized);
        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        return await _translationManager.TranslateAsync(cleaned, CurrentProfile.SourceLanguage, CurrentProfile.TargetLanguage, ct);
    }

    public void Dispose()
    {
        Stop();
        _translationManager.FlushCache();
        _captureService.Dispose();
        _ttsService.Dispose();
    }
}
