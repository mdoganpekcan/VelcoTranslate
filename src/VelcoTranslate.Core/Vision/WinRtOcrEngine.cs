using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Globalization;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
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

            foreach (var line in result.Lines)
            {
                string lineText = line.Text?.Trim() ?? string.Empty;
                // Filter HUD/button prompts line-by-line so they never contaminate dialogue or stretch OcrBounds
                if (OcrNoiseFilter.IsHudNoise(lineText))
                {
                    continue;
                }

                keptLines.Add(lineText);

                foreach (var word in line.Words)
                {
                    var r = word.BoundingRect;
                    if (r.Width <= 0 || r.Height <= 0) continue;

                    if (r.X < minX) minX = r.X;
                    if (r.Y < minY) minY = r.Y;
                    if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                    if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
                    hasWord = true;
                }
            }

            if (keptLines.Count == 0)
            {
                return new OcrRecognitionResult(string.Empty, null);
            }

            OcrBounds? bounds = hasWord && maxX > minX && maxY > minY
                ? new OcrBounds(minX, minY, maxX - minX, maxY - minY)
                : null;

            string text = string.Join(" ", keptLines).Trim();
            return new OcrRecognitionResult(text, bounds);
        }
        catch
        {
            return new OcrRecognitionResult(string.Empty, null);
        }
    }
}
