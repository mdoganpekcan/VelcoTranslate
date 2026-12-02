using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Globalization;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.Core.Vision;

public interface IOcrEngine
{
    Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default);

    async Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        string text = await RecognizeFromBgra32Async(bgraPixels, width, height, ct);
        return new OcrRecognitionResult(text, null);
    }

    bool IsLanguageSupported(string languageTag);
}

public class WinRtOcrEngine : IOcrEngine
{
    private OcrEngine? _engine;
    private string _currentLanguage = "en-US";
    private readonly object _lock = new();

    public OcrPreprocessPreset PreprocessPreset { get; set; } = OcrPreprocessPreset.Auto;

    public WinRtOcrEngine(string languageTag = "en-US")
    {
        SetLanguage(languageTag);
    }

    public void SetLanguage(string languageTag)
    {
        lock (_lock)
        {
            _currentLanguage = languageTag;
            var lang = new Language(languageTag);
            if (OcrEngine.IsLanguageSupported(lang))
            {
                _engine = OcrEngine.TryCreateFromLanguage(lang);
            }
            else
            {
                // Fallback to user profile languages or first available
                _engine = OcrEngine.TryCreateFromUserProfileLanguages() 
                          ?? (OcrEngine.AvailableRecognizerLanguages.Count > 0 
                              ? OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]) 
                              : null);
            }
        }
    }

    public bool IsLanguageSupported(string languageTag)
    {
        return OcrEngine.IsLanguageSupported(new Language(languageTag));
    }

    public async Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        var result = await RecognizeWithBoundsFromBgra32Async(bgraPixels, width, height, ct);
        return result.Text;
    }

    public async Task<OcrRecognitionResult> RecognizeWithBoundsFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default)
    {
        if (_engine == null || width <= 0 || height <= 0 || bgraPixels.Length == 0)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        try
        {
            int p1W, p1H, p1Pad;
            double p1ScaleX, p1ScaleY;
            byte[] pass1Pixels;

            if (PreprocessPreset != OcrPreprocessPreset.Auto)
            {
                // Preset-scoped anisotropic / HSV / adaptive preprocessing path
                pass1Pixels = OcrImagePreprocessor.PrepareForOcr(
                    bgraPixels, width, height, PreprocessPreset,
                    out p1W, out p1H, out p1ScaleX, out p1ScaleY, out p1Pad);
            }
            else
            {
                // Pass 1: 2x bilinear upscale with 16px clean border padding & mild contrast boost
                pass1Pixels = OcrImagePreprocessor.Upscale2xWithPadding(
                    bgraPixels, width, height,
                    out p1W, out p1H, out double p1Scale, out p1Pad);
                p1ScaleX = p1Scale;
                p1ScaleY = p1Scale;
            }

            var pass1 = await RecognizeSinglePassAsync(pass1Pixels, p1W, p1H, p1ScaleX, p1ScaleY, p1Pad, width, height, ct);
            double pass1Score = OcrQualityScorer.ScoreReadability(pass1.Text);

            if (!string.IsNullOrWhiteSpace(pass1.Text) && pass1Score >= OcrQualityScorer.HighConfidenceThreshold)
            {
                return pass1;
            }

            // Pass 2: Outlined-subtitle isolation (dark ink on white 2x) for bright gravel/sand/snow backgrounds
            byte[] pass2Pixels = OcrImagePreprocessor.CreateOutlinedTextDarkOnWhite2x(
                bgraPixels, width, height,
                out int p2W, out int p2H, out double p2Scale, out int p2Pad);

            var pass2 = await RecognizeSinglePassAsync(pass2Pixels, p2W, p2H, p2Scale, p2Scale, p2Pad, width, height, ct);
            double pass2Score = OcrQualityScorer.ScoreReadability(pass2.Text);

            return pass2Score > pass1Score ? pass2 : pass1;
        }
        catch (Exception ex)
        {
            Log.Error("OCR", ex.Message);
            return new OcrRecognitionResult(string.Empty, null);
        }
    }

    private async Task<OcrRecognitionResult> RecognizeSinglePassAsync(
        byte[] bgraPixels,
        int width,
        int height,
        double scaleX,
        double scaleY,
        int padPx,
        int origW,
        int origH,
        CancellationToken ct)
    {
        if (_engine == null || width <= 0 || height <= 0 || bgraPixels.Length == 0)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        IBuffer buffer = bgraPixels.AsBuffer();
        using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
            buffer,
            BitmapPixelFormat.Bgra8,
            width,
            height,
            BitmapAlphaMode.Premultiplied
        );

        OcrResult result = await _engine.RecognizeAsync(softwareBitmap).AsTask(ct);
        if (result == null || result.Lines.Count == 0)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        double minX = double.MaxValue;
        double minY = double.MaxValue;
        double maxX = double.MinValue;
        double maxY = double.MinValue;
        bool hasWord = false;
        var keptLines = new List<string>(result.Lines.Count);
        var lineBounds = new List<OcrBounds>(result.Lines.Count);

        foreach (var line in result.Lines)
        {
            string lineText = line.Text?.Trim() ?? string.Empty;
            // Filter HUD/button prompts line-by-line so they never contaminate dialogue or stretch OcrBounds
            if (OcrNoiseFilter.IsHudNoise(lineText))
            {
                continue;
            }

            keptLines.Add(lineText);

            double lMinX = double.MaxValue;
            double lMinY = double.MaxValue;
            double lMaxX = double.MinValue;
            double lMaxY = double.MinValue;
            bool lineHasWord = false;

            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                if (r.Width <= 0 || r.Height <= 0) continue;

                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
                hasWord = true;

                if (r.X < lMinX) lMinX = r.X;
                if (r.Y < lMinY) lMinY = r.Y;
                if (r.X + r.Width > lMaxX) lMaxX = r.X + r.Width;
                if (r.Y + r.Height > lMaxY) lMaxY = r.Y + r.Height;
                lineHasWord = true;
            }

            if (lineHasWord && lMaxX > lMinX && lMaxY > lMinY)
            {
                var rawLineBounds = new OcrBounds(lMinX, lMinY, lMaxX - lMinX, lMaxY - lMinY);
                var mappedLine = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(rawLineBounds, scaleX, scaleY, padPx, origW, origH);
                if (mappedLine != null && mappedLine.IsValid)
                {
                    lineBounds.Add(mappedLine);
                }
            }
        }

        if (keptLines.Count == 0)
        {
            return new OcrRecognitionResult(string.Empty, null);
        }

        OcrBounds? rawBounds = hasWord && maxX > minX && maxY > minY
            ? new OcrBounds(minX, minY, maxX - minX, maxY - minY)
            : null;

        OcrBounds? mappedBounds = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(rawBounds, scaleX, scaleY, padPx, origW, origH);
        string text = string.Join(" ", keptLines).Trim();
        return new OcrRecognitionResult(text, mappedBounds, lineBounds.Count > 0 ? lineBounds : null);
    }
}
