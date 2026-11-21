using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Interop;

/// <summary>
/// Pure multi-monitor virtual desktop coordinate mapper ensuring zero double-offset
/// between absolute virtual-screen physical pixels (including negative left-monitor coordinates)
/// and window-relative ROI coordinates.
/// </summary>
public static class VirtualScreenMapper
{
    /// <summary>
    /// Converts an absolute physical virtual-desktop ROI (e.g. drawn via RoiSelectorWindow)
    /// into the stored GameProfile.Region coordinate space (window-relative when tracking a window,
    /// absolute virtual-screen pixels when targeting a monitor).
    /// </summary>
    public static SubtitleRegion ToStoredRegion(
        SubtitleRegion absolutePhysicalRegion,
        bool isWindowTracked,
        int windowLeft,
        int windowTop,
        int windowWidth,
        int windowHeight)
    {
        if (isWindowTracked && windowWidth > 100 && windowHeight > 100)
        {
            return new SubtitleRegion(
                absolutePhysicalRegion.X - windowLeft,
                absolutePhysicalRegion.Y - windowTop,
                absolutePhysicalRegion.Width,
                absolutePhysicalRegion.Height,
                absolutePhysicalRegion.ScaleFactor
            );
        }

        return absolutePhysicalRegion;
    }

    /// <summary>
    /// Converts a stored GameProfile.Region into an effective absolute physical virtual-desktop ROI
    /// for BitBlt capture and Win32 SetWindowPos overlay placement.
    /// </summary>
    public static SubtitleRegion ToEffectiveAbsoluteRegion(
        SubtitleRegion storedRegion,
        bool isWindowTracked,
        int windowLeft,
        int windowTop,
        int windowWidth,
        int windowHeight)
    {
        if (isWindowTracked && windowWidth > 100 && windowHeight > 100)
        {
            return new SubtitleRegion(
                windowLeft + storedRegion.X,
                windowTop + storedRegion.Y,
                storedRegion.Width,
                storedRegion.Height,
                storedRegion.ScaleFactor
            );
        }

        return storedRegion;
    }

    /// <summary>
    /// Computes the stored GameProfile.Region from normalized [0..100] percentages relative to
    /// the active monitor or target game window without double-offsetting.
    /// </summary>
    public static SubtitleRegion ComputeNormalizedToStoredRegion(
        double leftPercent,
        double topPercent,
        double rightPercent,
        double bottomPercent,
        SubtitleRegion targetBounds,
        bool isWindowTracked)
    {
        double clampedLeft = Math.Clamp(leftPercent, 0.0, 95.0);
        double clampedTop = Math.Clamp(topPercent, 0.0, 95.0);
        double clampedRight = Math.Clamp(rightPercent, clampedLeft + 5.0, 100.0);
        double clampedBottom = Math.Clamp(bottomPercent, clampedTop + 3.0, 100.0);

        int relX = (int)Math.Round(targetBounds.Width * (clampedLeft / 100.0));
        int relY = (int)Math.Round(targetBounds.Height * (clampedTop / 100.0));
        int w = Math.Max(40, (int)Math.Round(targetBounds.Width * ((clampedRight - clampedLeft) / 100.0)));
        int h = Math.Max(24, (int)Math.Round(targetBounds.Height * ((clampedBottom - clampedTop) / 100.0)));

        int storedX = isWindowTracked ? relX : targetBounds.X + relX;
        int storedY = isWindowTracked ? relY : targetBounds.Y + relY;

        return new SubtitleRegion(storedX, storedY, w, h, targetBounds.ScaleFactor);
    }

    /// <summary>
    /// Computes physical pixel bounds for Fixed placement mode on the active target monitor/window
    /// (supports negative left-monitor and positive right-monitor coordinates).
    /// </summary>
    public static SubtitleRegion ComputeFixedPlacementPhysicalBounds(
        SubtitleRegion targetScreenBounds,
        double bottomOffsetPercent,
        int barWidthPercent,
        int preferredWidthPx,
        int preferredHeightPx)
    {
        int screenW = Math.Max(320, targetScreenBounds.Width);
        int screenH = Math.Max(240, targetScreenBounds.Height);

        int boxW = barWidthPercent >= 20
            ? Math.Clamp((int)Math.Round(screenW * (barWidthPercent / 100.0)), 160, screenW)
            : Math.Clamp(preferredWidthPx > 0 ? preferredWidthPx : (int)Math.Round(screenW * 0.8), 160, screenW);

        int boxH = Math.Clamp(preferredHeightPx > 0 ? preferredHeightPx : 140, 80, screenH);
        int bottomMargin = (int)Math.Round(screenH * (Math.Clamp(bottomOffsetPercent, 0.0, 80.0) / 100.0));

        int x = targetScreenBounds.X + Math.Max(0, (screenW - boxW) / 2);
        int y = Math.Clamp(
            targetScreenBounds.Y + screenH - bottomMargin - boxH,
            targetScreenBounds.Y,
            targetScreenBounds.Y + Math.Max(0, screenH - boxH)
        );

        return new SubtitleRegion(x, y, boxW, boxH);
    }
}
