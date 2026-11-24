using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Abstraction for screen and window capture backends (e.g., Windows.Graphics.Capture and GDI).
/// Implementations must reuse pixel buffers to avoid per-frame heap allocations in the capture hot loop.
/// </summary>
public interface IScreenCaptureProvider : IDisposable
{
    /// <summary>
    /// Human-readable provider identifier used for diagnostics and logging (e.g., "WGC", "GDI").
    /// </summary>
    string ProviderName { get; }

    /// <summary>
    /// Indicates whether this capture backend is supported on the current OS/environment.
    /// </summary>
    bool IsSupported { get; }

    /// <summary>
    /// Captures a desktop region in virtual-screen coordinates into a 32-bit BGRA buffer.
    /// </summary>
    byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight);

    /// <summary>
    /// Captures the target window into a 32-bit BGRA buffer.
    /// </summary>
    byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight);

    /// <summary>
    /// Captures the target window and crops strictly to the screen-space ROI mapped to client coordinates.
    /// </summary>
    byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int actualWidth, out int actualHeight);
}
