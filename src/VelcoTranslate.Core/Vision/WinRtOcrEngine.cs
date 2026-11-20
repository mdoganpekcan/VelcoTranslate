using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Globalization;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;

namespace VelcoTranslate.Core.Vision;

public interface IOcrEngine
{
    Task<string> RecognizeFromBgra32Async(byte[] bgraPixels, int width, int height, CancellationToken ct = default);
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
        if (_engine == null || width <= 0 || height <= 0 || bgraPixels.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            IBuffer buffer = bgraPixels.AsBuffer();
            var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                width,
                height,
                BitmapAlphaMode.Premultiplied
            );

            OcrResult result = await _engine.RecognizeAsync(softwareBitmap).AsTask(ct);
            if (result == null || result.Lines.Count == 0)
            {
                return string.Empty;
            }

            var lines = result.Lines.Select(l => l.Text);
            return string.Join(" ", lines).Trim();
        }
        catch
        {
            return string.Empty;
        }
    }
}
