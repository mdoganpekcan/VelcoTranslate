using System;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class CaptureDiagnosticTests
{
    [Fact]
    public void BlackFrameWarning_FiresAtThresholdForTargetedWindow_AndResetsOnNonBlackPixel()
    {
        DateTimeOffset now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var monitor = new CaptureDiagnosticMonitor(
            failureThreshold: 3,
            blackFrameThreshold: 3,
            cooldown: TimeSpan.FromSeconds(30),
            clock: () => now);

        byte[] blackFrame = new byte[16 * 16 * 4];
        byte[] litFrame = new byte[16 * 16 * 4];
        // Light up pixel near center (grid step (2,2) -> (10,10))
        int litOffset = (10 * 16 + 10) * 4;
        litFrame[litOffset] = 40;
        litFrame[litOffset + 1] = 40;
        litFrame[litOffset + 2] = 40;

        // Desktop mode (isWindowTargeted: false) never triggers black-frame exclusive fullscreen warning
        for (int i = 0; i < 5; i++)
        {
            Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: false));
        }

        // Targeted window: 2 black frames, then 1 lit frame resets counter
        Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true));
        Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true));
        Assert.Null(monitor.RecordFrameSample(litFrame, 16, 16, isWindowTargeted: true));
        Assert.Equal(0, monitor.ConsecutiveBlackFrames);

        // 3 consecutive black frames trigger warning
        Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true));
        Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true));
        var notice = monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true);

        Assert.NotNull(notice);
        Assert.Equal(CaptureDiagnosticKind.BlackFrameLikelyExclusiveFullscreen, notice!.Kind);

        // Cooldown suppresses immediate repeat
        now = now.AddSeconds(10);
        Assert.Null(monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true));

        // After 30s cooldown, warning can emit again
        now = now.AddSeconds(21);
        var secondNotice = monitor.RecordFrameSample(blackFrame, 16, 16, isWindowTargeted: true);
        Assert.NotNull(secondNotice);
    }

    [Fact]
    public void CaptureFailureWarning_FiresAtThreshold_RespectsCooldown_AndResets()
    {
        DateTimeOffset now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var monitor = new CaptureDiagnosticMonitor(
            failureThreshold: 2,
            blackFrameThreshold: 3,
            cooldown: TimeSpan.FromSeconds(30),
            clock: () => now);

        Assert.Null(monitor.RecordCaptureFailure(isWindowTargeted: true));
        var notice = monitor.RecordCaptureFailure(isWindowTargeted: true);
        Assert.NotNull(notice);
        Assert.Equal(CaptureDiagnosticKind.CaptureFailed, notice!.Kind);
        Assert.Contains("Borderless", notice.Message, StringComparison.OrdinalIgnoreCase);

        // Suppressed during cooldown
        now = now.AddSeconds(15);
        Assert.Null(monitor.RecordCaptureFailure(isWindowTargeted: true));

        // Reset clears counters & cooldown
        monitor.Reset();
        Assert.Equal(0, monitor.ConsecutiveFailures);
        Assert.Null(monitor.RecordCaptureFailure(isWindowTargeted: false));
        var afterReset = monitor.RecordCaptureFailure(isWindowTargeted: false);
        Assert.NotNull(afterReset);
        Assert.Equal(CaptureDiagnosticKind.CaptureFailed, afterReset!.Kind);
    }
}
