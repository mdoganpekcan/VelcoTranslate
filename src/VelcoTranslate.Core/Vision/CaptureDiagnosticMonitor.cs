using System;

namespace VelcoTranslate.Core.Vision;

public enum CaptureDiagnosticKind
{
    None = 0,
    CaptureFailed = 1,
    BlackFrameLikelyExclusiveFullscreen = 2
}

public sealed record CaptureDiagnosticNotice(
    CaptureDiagnosticKind Kind,
    string Title,
    string Message,
    DateTimeOffset Timestamp);

/// <summary>
/// Zero-allocation capture health monitor that detects sustained capture failures or
/// black-frame output (typical of Exclusive Fullscreen mode) and emits cooldown-debounced warnings.
/// </summary>
public sealed class CaptureDiagnosticMonitor
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromSeconds(30);

    private readonly int _failureThreshold;
    private readonly int _blackFrameThreshold;
    private readonly TimeSpan _cooldown;
    private readonly Func<DateTimeOffset> _clock;

    private int _consecutiveFailures;
    private int _consecutiveBlackFrames;
    private DateTimeOffset _lastFailureWarnUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBlackFrameWarnUtc = DateTimeOffset.MinValue;

    public CaptureDiagnosticMonitor(
        int failureThreshold = 25,
        int blackFrameThreshold = 90,
        TimeSpan? cooldown = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (failureThreshold < 1)
            throw new ArgumentOutOfRangeException(nameof(failureThreshold), "Failure threshold must be at least 1.");
        if (blackFrameThreshold < 1)
            throw new ArgumentOutOfRangeException(nameof(blackFrameThreshold), "Black frame threshold must be at least 1.");

        _failureThreshold = failureThreshold;
        _blackFrameThreshold = blackFrameThreshold;
        _cooldown = cooldown ?? DefaultCooldown;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public int ConsecutiveFailures => _consecutiveFailures;
    public int ConsecutiveBlackFrames => _consecutiveBlackFrames;

    public CaptureDiagnosticNotice? RecordCaptureFailure(bool isWindowTargeted)
    {
        _consecutiveBlackFrames = 0;
        _consecutiveFailures++;

        if (_consecutiveFailures < _failureThreshold)
            return null;

        DateTimeOffset now = _clock();
        if (now - _lastFailureWarnUtc < _cooldown)
            return null;

        _lastFailureWarnUtc = now;
        string message = isWindowTargeted
            ? "Hedef oyun penceresi yakalanamıyor. Oyunu 'Çerçevesiz Tam Ekran (Borderless)' moduna alın veya pencereyi yeniden seçin."
            : "Ekran görüntüsü alınamıyor. Monitör veya ROI ayarını kontrol edin.";

        return new CaptureDiagnosticNotice(
            CaptureDiagnosticKind.CaptureFailed,
            "Ekran Yakalama Başarısız",
            message,
            now);
    }

    public CaptureDiagnosticNotice? RecordFrameSample(ReadOnlySpan<byte> bgra, int width, int height, bool isWindowTargeted)
    {
        _consecutiveFailures = 0;

        if (!isWindowTargeted || width <= 0 || height <= 0 || bgra.Length < 4)
        {
            _consecutiveBlackFrames = 0;
            return null;
        }

        if (!IsSampledFrameAllBlack(bgra, width, height))
        {
            _consecutiveBlackFrames = 0;
            return null;
        }

        _consecutiveBlackFrames++;
        if (_consecutiveBlackFrames < _blackFrameThreshold)
            return null;

        DateTimeOffset now = _clock();
        if (now - _lastBlackFrameWarnUtc < _cooldown)
            return null;

        _lastBlackFrameWarnUtc = now;
        return new CaptureDiagnosticNotice(
            CaptureDiagnosticKind.BlackFrameLikelyExclusiveFullscreen,
            "Tam Ekran (Exclusive) Algılandı",
            "Oyun siyah kare döndürüyor. Çeviri için oyun ayarlarından 'Çerçevesiz Tam Ekran (Borderless)' moduna geçin.",
            now);
    }

    public void Reset()
    {
        _consecutiveFailures = 0;
        _consecutiveBlackFrames = 0;
        _lastFailureWarnUtc = DateTimeOffset.MinValue;
        _lastBlackFrameWarnUtc = DateTimeOffset.MinValue;
    }

    private static bool IsSampledFrameAllBlack(ReadOnlySpan<byte> bgra, int width, int height)
    {
        const int gridSteps = 4;
        int stride = width * 4;

        for (int gy = 0; gy < gridSteps; gy++)
        {
            int y = (int)(((gy + 0.5) / gridSteps) * height);
            if (y >= height) y = height - 1;

            for (int gx = 0; gx < gridSteps; gx++)
            {
                int x = (int)(((gx + 0.5) / gridSteps) * width);
                if (x >= width) x = width - 1;

                int offset = y * stride + x * 4;
                if (offset + 2 >= bgra.Length)
                    continue;

                if (bgra[offset] > 2 || bgra[offset + 1] > 2 || bgra[offset + 2] > 2)
                    return false;
            }
        }

        return true;
    }
}
