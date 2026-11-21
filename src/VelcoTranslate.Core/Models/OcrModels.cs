namespace VelcoTranslate.Core.Models;

/// <summary>
/// Bounding rectangle in ROI pixel coordinates (from OCR) or ROI-relative WPF DIPs (from SubtitleMaskSizer).
/// </summary>
public record OcrBounds(double X, double Y, double Width, double Height)
{
    public bool IsValid => Width > 0 && Height > 0;
}

/// <summary>
/// Recognized OCR text paired with the union bounding box of all detected words inside the ROI.
/// </summary>
public record OcrRecognitionResult(string Text, OcrBounds? Bounds);
